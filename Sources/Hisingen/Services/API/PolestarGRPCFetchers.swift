import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension PolestarGRPC {
    /// Reads saved charging locations from Chronos `ChargeLocationService`.
    /// `ChargeLocation` wire: `2 location_id`, `3 alias`, `4 coordinate{1 lon, 2 lat}`,
    /// `5 amp_limit`, `6 minimum_soc`, `7 optimised_charging`, `12 location_type`
    /// (1 recent / 2 saved / 3 saved third-party). Field semantics cross-checked against
    /// the independently built kildahldev/unofficial-polestar-api client.
    func fetchChargeLocations(vin: String, accessToken: String) async throws -> [ChargeLocationSnapshot] {
        Self.parseChargeLocations(try await chargeLocationsBody(vin: vin, accessToken: accessToken))
    }

    /// The token is part of the key so a waiter never receives a response fetched under another
    /// token, for example one that was refreshed or belonged to a signed-out account.
    private static func flightKey(vin: String, accessToken: String) -> String {
        "\(vin)\n\(accessToken)"
    }

    private func chargeLocationsBody(vin: String, accessToken: String) async throws -> Data {
        let key = Self.flightKey(vin: vin, accessToken: accessToken)
        let flight = SingleFlight.join(key, in: &chargeLocationsInFlight) {
            Task {
                try await self.firstMessage(path: Self.chargeLocationsPath,
                                            message: Self.chronosRequest(vin),
                                            vin: vin, accessToken: accessToken, host: .pccs)
            }
        }
        defer { SingleFlight.finish(key, flight, in: &chargeLocationsInFlight) }
        return try await flight.task.value
    }

    static func parseChargeLocations(_ data: Data) -> [ChargeLocationSnapshot] {
        Protobuf.fields(data).filter { $0.number == 3 && $0.wire == 2 }.compactMap { field in
            let f = Protobuf.fields(field.data)
            let id = string(f, 2)
            guard !id.isEmpty else { return nil }
            var latitude: Double?
            var longitude: Double?
            if let coordinate = message(f, field: 4) {
                let coords = Protobuf.fields(coordinate)
                longitude = numeric(coords, 1)
                latitude = numeric(coords, 2)
            }
            let schedules = locationSchedules(f)
            return ChargeLocationSnapshot(
                id: id,
                alias: string(f, 3),
                latitude: latitude,
                longitude: longitude,
                ampLimit: varint(f, 5).flatMap(Int.init(exactly:)) ?? 0,
                minimumSoc: varint(f, 6).flatMap(Int.init(exactly:)) ?? 0,
                optimisedChargingEnabled: (varint(f, 7) ?? 0) == 1,
                optimisedChargingMode: varint(f, 9).flatMap(Int.init(exactly:)) ?? 0,
                kind: varint(f, 12).flatMap(Int.init(exactly:)) ?? 0,
                departureTimes: schedules.departures,
                chargeTimers: schedules.timers
            )
        }
    }

    func fetchChargingSchedules(vin: String, accessToken: String,
                                includesChargeLocations: Bool) async throws -> [VehicleSchedule] {
        var schedules: [VehicleSchedule] = []
        var errors: [Error] = []
        // Started before the timer read so this leg and the charge-locations capability share one
        // request. Reaching it afterwards missed that flight about half the time.
        async let locations: Data? = includesChargeLocations
            ? chargeLocationsBody(vin: vin, accessToken: accessToken) : nil
        do {
            let body = try await firstMessage(path: Self.globalChargeTimerPath,
                                              message: Self.chronosRequest(vin),
                                              vin: vin, accessToken: accessToken, host: .pccs,
                                              completion: .firstSnapshot)
            if let timer = Self.message(body, field: 1), let parsed = Self.parseGlobalChargeTimer(timer) {
                schedules.append(parsed)
            }
        } catch {
            try Task.checkCancellation()
            if PolestarAPI.isGlobalFailure(error) { throw error }
            errors.append(error)
        }
        do {
            if let body = try await locations {
                schedules.append(contentsOf: Self.parseChargeLocationSchedules(body))
            }
        } catch {
            try Task.checkCancellation()
            if PolestarAPI.isGlobalFailure(error) { throw error }
            errors.append(error)
        }

        if schedules.isEmpty, errors.count == (includesChargeLocations ? 2 : 1) {
            let hasInfrastructureError = errors.contains { error in
                if let polestarError = error as? PolestarError {
                    switch polestarError {
                    case .authenticationRequired, .network, .server, .rateLimited:
                        return true
                    default:
                        return false
                    }
                }
                return error is URLError
            }
            if hasInfrastructureError { throw errors[0] }
        }
        return schedules
    }

    /// Fetches vehicle information from `car_information.CarInformation/GetMyCars` (C3 gRPC).
    /// Returns backend-authoritative capability flags and the **actually installed** software
    /// version (`consumerSoftwareVersion`) – which `GetSoftwareInfo` does not provide during
    /// a rollout.
    func fetchMyCars(vin: String, accessToken: String) async throws -> VehicleOTACapabilities? {
        let generation = sessionGeneration
        let body = try await myCarsBody(vin: vin, accessToken: accessToken)
        guard generation == sessionGeneration else { throw CancellationError() }
        let capabilities = Self.parseMyCars(body, vin: vin)
        // Cache the backend-reported charging bounds so command validation can use the same
        // limits the vehicle itself advertises instead of hardcoded fallbacks.
        capabilityLimits[vin] = capabilities
        return capabilities
    }

    /// Single-flight for the capability document. One sweep resolves it from more than one
    /// consumer, and each miss was a separate `GetMyCars` round trip – two recorded failures
    /// per launch in the diagnostic log where one explained the other.
    func myCarsBody(vin: String, accessToken: String) async throws -> Data {
        let key = Self.flightKey(vin: vin, accessToken: accessToken)
        let flight = SingleFlight.join(key, in: &myCarsInFlight) {
            Task {
                try await self.firstMessage(path: Self.myCarsPath,
                                            message: Self.myCarsRequest(vin: vin),
                                            vin: vin, accessToken: accessToken)
            }
        }
        defer { SingleFlight.finish(key, flight, in: &myCarsInFlight) }
        return try await flight.task.value
    }

    func fetchClimate(vin: String, accessToken: String) async throws -> VehicleClimateStatus? {
        let body = try await firstMessage(path: Self.climatePath, message: Self.vehicleRequest(vin),
                                          vin: vin, accessToken: accessToken)
        guard let payload = try Self.responsePayload(body, expectedVIN: vin) else { return nil }
        return Self.parseClimate(payload)
    }

    func fetchClimateTimers(vin: String, accessToken: String) async throws -> [VehicleSchedule] {
        // The whole timer list rides in one message; Chronos reads may hold the stream open after it.
        let body = try await firstMessage(path: Self.climateTimersPath,
                                          message: Self.chronosRequest(vin),
                                          vin: vin, accessToken: accessToken, host: .pccs,
                                          completion: .firstSnapshot)
        return Self.parseClimateTimers(body)
    }


    func fetchConnectivity(vin: String, accessToken: String) async throws -> VehicleConnectivity? {
        let body = try await firstMessage(path: Self.dashboardPath, message: Self.vehicleRequest(vin),
                                          vin: vin, accessToken: accessToken)
        guard let payload = try Self.responsePayload(body, expectedVIN: vin) else { return nil }
        return Self.parseConnectivity(payload)
    }

    static func parseConnectivity(_ data: Data) -> VehicleConnectivity {
        let fields = Protobuf.fields(data)
        let status: ConnectivityState
        switch Self.varint(fields, 1) {
        case 1: status = .unavailable
        case 2: status = .disconnected
        case 3: status = .connected
        default: status = .unknown
        }
        let network = [1: "Unknown", 2: "CDMA 1X", 3: "CDMA EVDO", 4: "WCDMA", 5: "GSM", 6: "LTE", 7: "5G"]
        // The words reach the connectivity card beside the bar count, so they localize.
        let signal = [1: L10n.text("Unknown"), 2: L10n.text("Poor"), 3: L10n.text("Good"), 4: L10n.text("Strong")]
        let signalRaw = Self.varint(fields, 4)
        let bars: Int? = signalRaw.flatMap {
            switch $0 {
            case 2: return 1
            case 3: return 3
            case 4: return 4
            default: return nil
            }
        }
        let wake = Self.varint(fields, 6).flatMap { val -> String? in
            switch val {
            case 1: return L10n.text("Scheduled Climate")
            case 2: return L10n.text("Charging Active")
            case 3: return L10n.text("Telemetry Poll")
            default: return nil
            }
        }
        return VehicleConnectivity(
            state: status,
            networkType: Self.positiveInt(Self.varint(fields, 3)).flatMap { network[$0] },
            signalStrength: Self.positiveInt(signalRaw).flatMap { signal[$0] },
            updatedAt: Self.timestamp(Self.message(fields, field: 2)),
            signalBars: bars,
            wakeReason: wake,
            unknownWireFields: unknownFields(fields, excluding: [1, 2, 3, 4, 6, 17, 18, 19])
        )
    }

    /// Read paths probed in order. `GetPreCleaning` is the verified production spelling; the
    /// alternates follow the same `services.vehiclestates.<domain>` naming pattern every other
    /// C3 state service uses (`GetLatest*` one-shot + streaming `Get*`), so if Polestar renames
    /// or promotes the service the app degrades gracefully instead of losing the card.
    static let airQualityPaths: [(String, GRPCHost)] = [
        ("/services.vehiclestates.precleaning.PreCleaningService/GetPreCleaning", .c3),
        ("/services.vehiclestates.precleaning.PreCleaningService/GetLatestPreCleaning", .c3),
        ("/services.vehiclestates.airquality.AirQualityService/GetLatestAirQuality", .c3),
        ("/services.vehiclestates.airquality.AirQualityService/GetAirQuality", .c3)
    ]

    func fetchAirQuality(vin: String, accessToken: String) async throws -> VehicleAirQuality? {
        var firstError: Error?
        var rawFallback: VehicleAirQuality?
        for (path, host) in Self.airQualityPaths {
            do {
                let body = try await firstMessage(path: path, message: Self.healthRequest(vin),
                                                  vin: vin, accessToken: accessToken, host: host,
                                                  completion: path == Self.airQualityPaths[0].0 ? .firstSnapshot : .terminalStatus)
                // The payload sits at field 3 on the verified response shape; probe the usual
                // wrapper fields too so an alternate spelling still decodes.
                let candidates = [
                    Self.message(body, field: 3),
                    Self.message(body, field: 1),
                    body
                ].compactMap { $0 }
                for candidate in candidates {
                    if let parsed = Self.parseAirQuality(candidate, includesRawOnly: false) { return parsed }
                }
                if path == Self.airQualityPaths[0].0, let payload = Self.message(body, field: 3) {
                    rawFallback = Self.parseAirQuality(payload)
                }
            } catch {
                try Task.checkCancellation()
                guard Self.canTryAlternativeEndpoint(after: error) else { throw error }
                if firstError == nil { firstError = error }
            }
        }
        if let rawFallback { return rawFallback }
        if let firstError { throw firstError }
        return nil
    }

    /// Parses a C3 `PreCleaningInfo` payload:
    /// `1 timestamp`, `4 started_at`, `5 ending_at`, `6 running_status`,
    /// `7 start_reason`, `8 last_cycle_valid`, `9 measured_air_quality_index`,
    /// `10 measured_particulate_matter_2_5`, `11 runtime_left_minutes`,
    /// `13 error` (0 none / 1 generic / 2 interrupted), plus live-observed
    /// `14 particulate_matter_10`, `15 external_particulate_matter_2_5`,
    /// `16 filter_remaining_percent`.
    ///
    /// Field semantics for 1/4/5/6/7/8/13 cross-checked against the independently built
    /// `kildahldev/unofficial-polestar-api` proto schema; 14–16 were observed live by Hisingen.
    static func parseAirQuality(_ data: Data, includesRawOnly: Bool = true) -> VehicleAirQuality? {
        let fields = Protobuf.fields(data)
        let state: AirCleaningState
        switch varint(fields, 6) {
        case 1: state = .on
        case 2: state = .off
        case 3: state = .pending
        default: state = .unknown
        }
        let errorRaw = varint(fields, 13).flatMap(Int.init(exactly:)) ?? 0
        let errorKind = AirCleaningError(rawValue: errorRaw) ?? (errorRaw > 0 ? .generic : nil)
        let hasAnyValue = [9, 10, 11, 14, 15, 16].contains { varint(fields, $0) != nil }
            || varint(fields, 6) != nil
        // Same posture as the climate parser: a field the decode did not consume stays
        // visible as raw wire data instead of disappearing. Field 3 is classified (it
        // duplicates field 1), so it is not unknown; a running status outside 1…3 or an
        // error ordinal outside the decoded 0…5 is.
        let decodedAirQualityFields: Set<Int> = [1, 2, 3, 4, 5, 7, 8, 9, 10, 11, 14, 15, 16]
        let unknownWireFields = fields.filter { field in
            if field.number == 6 {
                return field.wire != 0 || !(1...3).contains(field.varint)
            }
            if field.number == 13 {
                switch field.wire {
                case 0: return !(0...5).contains(field.varint)
                case 2:
                    let values = Protobuf.packedVarints(field.data) ?? []
                    return values.isEmpty || !values.allSatisfy { (0...5).contains($0) }
                default: return true
                }
            }
            return !decodedAirQualityFields.contains(field.number)
        }.map(PolestarGRPC.rawField)
        guard hasAnyValue || (includesRawOnly && !unknownWireFields.isEmpty) else { return nil }
        return VehicleAirQuality(
            cleaningState: state,
            airQualityIndex: positiveInt(varint(fields, 9)),
            particulateMatter25: positiveInt(varint(fields, 10)),
            particulateMatter10: positiveInt(varint(fields, 14)),
            externalParticulateMatter25: positiveInt(varint(fields, 15)),
            filterRemainingPercent: positiveInt(varint(fields, 16)),
            runtimeRemainingMinutes: positiveInt(varint(fields, 11)),
            hasError: errorKind == .generic || errorKind == .interrupted,
            reportedAt: timestamp(message(fields, field: 1)),
            startedAt: timestamp(message(fields, field: 4)),
            endingAt: timestamp(message(fields, field: 5)),
            startReason: varint(fields, 7).flatMap(Int.init(exactly:)).flatMap(VehicleStartReason.init(rawValue:)),
            lastCycleValid: varint(fields, 8).map { $0 != 0 },
            errorKind: errorKind,
            // Field 2 verified live: it advances on vehicle wakes and at cycle end, i.e. the
            // last time the cabin air was actually measured (distinct from field 1, the
            // frame report time). Field 3 duplicates field 1 and stays ignored.
            measuredAt: timestamp(message(fields, field: 2)),
            unknownWireFields: unknownWireFields.isEmpty ? nil : unknownWireFields
        )
    }


    func fetchLocation(vin: String, accessToken: String) async throws -> VehicleLocation? {
        let key = Self.flightKey(vin: vin, accessToken: accessToken)
        let flight = SingleFlight.join(key, in: &locationInFlight) {
            Task { try await self.fetchLocationUncached(vin: vin, accessToken: accessToken) }
        }
        defer { SingleFlight.finish(key, flight, in: &locationInFlight) }
        return try await flight.task.value
    }

    private func fetchLocationUncached(vin: String, accessToken: String) async throws -> VehicleLocation? {
        let paths: [(String, GRPCHost)] = [
            (Self.locationPath, .c3),
            ("/services.vehiclestates.location.LocationService/GetLatestLocation", .c3),
            ("/dtlinternet.DtlInternetService/GetLocation", .c3),
            ("/pccs.chronos.services.v1.LocationService/GetLocation", .pccs),
            ("/services.vehiclestates.location.LocationService/GetLocation", .c3)
        ]

        let message = Protobuf.stringField(1, vin)
        for (path, host) in paths {
            do {
                let body = try await firstMessage(path: path,
                                                  message: message,
                                                  vin: vin, accessToken: accessToken, host: host)

                if let location = Self.parseLocation(body) { return location }
            } catch {
                try Task.checkCancellation()
                guard Self.canTryAlternativeEndpoint(after: error) else { throw error }
            }
        }
        return nil
    }


    func fetchWeather(vin: String, accessToken: String) async throws -> VehicleWeather? {
        if let location = try await fetchLocation(vin: vin, accessToken: accessToken),
           let lat = location.latitude, let lon = location.longitude,
           lat.isFinite, lon.isFinite, (-90...90).contains(lat), (-180...180).contains(lon) {
            if let weather = await OpenMeteoWeatherClient(session: session, diagnosticLog: diagnosticLog)
                .weatherWithForecast(latitude: lat, longitude: lon, scope: .vehicle(vin)) {
                return weather
            }
        }

        let weatherPaths: [(String, GRPCHost)] = [
            (Self.weatherPath, .c3),
            ("/services.vehiclestates.weather.WeatherService/GetLatestWeather", .c3),
            ("/weather.WeatherService/GetWeatherReport", .pccs)
        ]

        let message = Protobuf.stringField(1, vin)
        for (path, host) in weatherPaths {
            do {
                let body = try await firstMessage(path: path,
                                                  message: message,
                                                  vin: vin, accessToken: accessToken, host: host)
                if let weather = Self.parseWeather(body) { return weather }
            } catch {
                try Task.checkCancellation()
                guard Self.canTryAlternativeEndpoint(after: error) else { throw error }
            }
        }
        return nil
    }

}
