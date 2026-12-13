import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

struct GrpcHealthReport: Equatable, Sendable {
    let details: VehicleHealthDetails
    let daysToService: Int?
    let distanceToServiceKm: Int?
    let serviceWarning: Bool
    let engineHoursToService: Int?
    let reportedAt: Date?
}

struct GrpcOdometerReport: Equatable, Sendable {
    let odometerKm: Int?
    let odometerKmPrecise: Double?
    let manualTripKm: Double?
    let automaticTripKm: Double?
    let manualAverageSpeedKmH: Int?
    let automaticAverageSpeedKmH: Int?
    let sinceChargeTripKm: Double?
    let sinceChargeAverageSpeedKmH: Int?
    let reportedAt: Date?
    var unknownWireFields: [VehicleRawWireField]? = nil
}

extension PolestarGRPC {
    static func unknownFields(_ fields: [Protobuf.Field],
                                      excluding known: Set<Int>) -> [VehicleRawWireField]? {
        let raw = fields.filter { !known.contains($0.number) }.map(rawField)
        return raw.isEmpty ? nil : raw
    }

    static let exteriorPath = "/services.vehiclestates.exterior.ExteriorService/GetLatestExterior"
    static let healthPath = "/services.vehiclestates.health.HealthService/GetHealth"
    static let odometerPath = "/services.vehiclestates.odometer.OdometerService/GetOdometer"
    static let dashboardPath = "/services.vehiclestates.dashboard.DashboardService/GetLatestDashboard"
    static let softwarePath = "/ota_mobcache.OtaDiscoveryService/GetSoftwareInfo"
    static let softwareSchedulePath = "/ota_mobcache.SchedulerService/GetSchedule"
    static let globalChargeTimerPath = "/pccs.chronos.services.v2.GlobalChargeTimerService/GetGlobalChargeTimerStream"
    static let chargeLocationsPath = "/pccs.chronos.services.v1.ChargeLocationService/GetChargeLocations"
    static let climatePath = "/services.vehiclestates.parkingclimatization.ParkingClimatizationService/GetLatestParkingClimatization"
    static let climateTimersPath = "/pccs.chronos.services.v1.ParkingClimateTimerService/GetTimers"
    static let locationPath = "/dtlinternet.DtlInternetService/GetLastKnownLocation"
    static let weatherPath = "/weather.WeatherService/GetWeatherReport"
    static let myCarsPath = "/car_information.CarInformation/GetMyCars"

    static func validateKnownMessages(_ data: Data, paths: [[Int]]) throws {
        let fields = try Protobuf.decode(data)
        for field in fields where field.wire == 2 {
            let tails = paths.filter { $0.first == field.number }.map { Array($0.dropFirst()) }
            if !tails.isEmpty {
                try validateKnownMessages(field.data, paths: tails.filter { !$0.isEmpty })
            }
        }
    }

    static func validateResponse(_ data: Data, path: String) throws {
        let paths: [[Int]]
        if path == myCarsPath {
            paths = [[1], [1, 1]] + [34, 35, 36, 37, 39, 40, 42, 51, 74].map { [1, 1, $0] }
                + [[1, 1, 35, 8], [1, 1, 35, 9], [1, 1, 37, 6], [1, 1, 37, 13]]
        } else if path == softwarePath {
            paths = [[1], [1, 2], [1, 5], [1, 8], [1, 8, 2], [1, 10]]
        } else if path == softwareSchedulePath {
            paths = [[1], [1, 3]]
        } else if path == exteriorPath {
            paths = [[3], [3, 1], [3, 2], [3, 3], [3, 4], [3, 5]]
                + (1...8).flatMap { [[3, 2, $0], [3, 3, $0], [3, 4, $0], [3, 5, $0]] }
        } else if path == healthPath {
            paths = [[3], [3, 1], [3, 46]]
        } else if path == odometerPath {
            paths = [[3], [3, 1]]
        } else if path == climatePath {
            paths = [[3], [3, 1], [3, 14], [3, 16]]
        } else if path == globalChargeTimerPath {
            paths = [[1], [1, 1], [1, 2]]
        } else if path == chargeLocationsPath {
            paths = [[3], [3, 4], [3, 10], [3, 10, 3], [3, 10, 4], [3, 10, 5],
                     [3, 11], [3, 11, 3], [3, 11, 4]]
        } else if path == climateTimersPath {
            // Timer field 6 is the packed weekday list, not a message: a weekday byte such as
            // 0x01 reads as field number 0 and rejected every GetTimers reply.
            paths = [[3], [3, 3], [4], [4, 3], [5]]
        } else {
            paths = []
        }
        try validateKnownMessages(data, paths: paths)
    }

    func fetchExterior(vin: String, accessToken: String) async throws -> ExteriorSnapshot? {
        let generation = sessionGeneration
        let path = Self.exteriorPath
        let body = try await firstMessage(path: path, message: Self.vehicleRequest(vin),
                                           vin: vin, accessToken: accessToken)
        guard generation == sessionGeneration else { throw CancellationError() }
        guard let payload = try Self.responsePayload(body, expectedVIN: vin) else { return nil }
        let current = Self.parseExterior(payload)
        guard let current else { return exteriorCache[vin] }
        let merged = current.merging(previous: exteriorCache[vin])
        exteriorCache[vin] = merged
        return merged
    }

    func fetchHealth(vin: String, accessToken: String) async throws -> GrpcHealthReport? {
        let body = try await firstMessage(path: Self.healthPath, message: Self.healthRequest(vin),
                                          vin: vin, accessToken: accessToken, completion: .firstSnapshot)
        guard let payload = try Self.responsePayload(body, expectedVIN: vin) else { return nil }
        return Self.parseHealth(payload)
    }

    func fetchOdometer(vin: String, accessToken: String) async throws -> GrpcOdometerReport? {
        do {
            let body = try await firstMessage(path: Self.odometerPath, message: Self.healthRequest(vin),
                                              vin: vin, accessToken: accessToken, completion: .firstSnapshot)
            if let payload = try Self.responsePayload(body, expectedVIN: vin) {
                let result = Self.parseOdometer(payload)
                if result.odometerKm != nil || result.manualTripKm != nil || result.automaticTripKm != nil
                    || result.manualAverageSpeedKmH != nil || result.automaticAverageSpeedKmH != nil
                    || result.sinceChargeTripKm != nil || result.sinceChargeAverageSpeedKmH != nil
                    || result.unknownWireFields != nil {
                    return result
                }
            }
            // A successful but empty Odometer response means this vehicle exposes no trip
            // fields there. Do not turn that into a guaranteed-failing Dashboard probe.
            return nil
        } catch let error as PolestarError {
            guard case .grpcUnimplemented = error else { throw error }
        }
        let body = try await firstMessage(path: Self.dashboardPath, message: Self.vehicleRequest(vin),
                                          vin: vin, accessToken: accessToken)
        guard let dashboard = Self.message(body, field: 2),
              let data = Self.message(dashboard, field: 1) else { return nil }
        return Self.parseDashboardOdometer(data)
    }

    /// Matches the capability layer's stand-down for a service that is not usable on this car.
    static let softwareScheduleStandDown: TimeInterval = 6 * 60 * 60

    func fetchSoftware(vin: String, accessToken: String, locale: String, requireComplete: Bool = false, requireSoftwareIdentity: Bool = false) async throws -> VehicleSoftwareInfo? {
        // Optional OTA status must not hold core telemetry behind the default minute-long
        // deadline. Command verification keeps its existing deadline and completeness rules.
        let timeoutInterval: TimeInterval? = requireComplete || requireSoftwareIdentity ? nil : 6
        let generation = sessionGeneration
        let readGeneration = (softwareReadGeneration[vin] ?? 0) &+ 1
        softwareReadGeneration[vin] = readGeneration
        otaSoftwareIDs[vin] = nil
        otaSoftwareStates[vin] = nil
        otaRawSoftwareStates[vin] = nil
        var request = Data()
        request.append(Protobuf.stringField(1, vin))
        request.append(Protobuf.stringField(2, locale))
        var info: VehicleSoftwareInfo?
        var firstError: Error?
        do {
            // GetSoftwareInfo answers and then holds the stream open, so waiting for a closing
            // status discarded every reply at the deadline. Command verification still waits.
            let body = try await firstMessage(path: Self.softwarePath, message: request,
                                              vin: vin, accessToken: accessToken,
                                              completion: timeoutInterval == nil ? .terminalStatus : .firstSnapshot,
                                              timeoutInterval: timeoutInterval)
            guard generation == sessionGeneration && softwareReadGeneration[vin] == readGeneration else { throw CancellationError() }
            _ = try Protobuf.decode(body)
            if let payload = Self.message(body, field: 1), !payload.isEmpty {
                _ = try Protobuf.decode(payload)
                rememberSoftwareID(Self.string(Protobuf.fields(payload), 1), vin: vin)
                let parsed = Self.parseSoftware(payload)
                otaSoftwareStates[vin] = parsed.state
                otaRawSoftwareStates[vin] = parsed.rawState
                info = parsed
            }
        } catch {
            try Task.checkCancellation()
            guard Self.canTryAlternativeEndpoint(after: error) else { throw error }
            firstError = error
        }

        if requireSoftwareIdentity && otaSoftwareIDs[vin] == nil {
            throw RemoteCommandError.missingContext
        }

        // `Scheduler`: 1 status, 2 relative_time, 3 scheduled_time, 4 software_id, 5 set_by.
        // This is a second source of the software id – it stays populated for a scheduled
        // install even when GetSoftwareInfo has nothing to report, which is what makes
        // "cancel a scheduled installation" reachable.
        var scheduledAt: Date?
        var scheduleSetBy: ScheduleSetBy?
        // `relative_time` is minutes-until-install (the same bound `Schedule` enforces,
        // 2…10080). The backend answers -2 when nothing is scheduled, which must not be
        // surfaced as a countdown.
        var relativeMinutes: Int?
        // A failing GetSchedule is retried hourly at best, and each try costs the full timeout.
        // Skipped only while GetSoftwareInfo has answered; command verification always asks.
        let skipsSchedule = timeoutInterval != nil && info != nil
            && (softwareScheduleRetryAfter[vin].map { $0 > now() } ?? false)
        if !skipsSchedule {
            do {
                let body = try await firstMessage(path: Self.softwareSchedulePath,
                                                  message: Protobuf.stringField(1, vin),
                                                  vin: vin, accessToken: accessToken,
                                                  timeoutInterval: timeoutInterval)
                guard generation == sessionGeneration && softwareReadGeneration[vin] == readGeneration else { throw CancellationError() }
                _ = try Protobuf.decode(body)
                softwareScheduleRetryAfter[vin] = nil
                if let scheduler = Self.message(body, field: 1) {
                    _ = try Protobuf.decode(scheduler)
                    let fields = Protobuf.fields(scheduler)
                    scheduledAt = Self.timestamp(Self.message(fields, field: 3))
                    if otaSoftwareIDs[vin] == nil { rememberSoftwareID(Self.string(fields, 4), vin: vin) }
                    if let rawRelative = Self.varint(fields, 2) {
                        let signed = Int(bitPattern: UInt(truncatingIfNeeded: rawRelative))
                        if signed > 0 { relativeMinutes = signed }
                    }
                    if let setByValue = Self.varint(fields, 5), let intValue = Int(exactly: setByValue), let setBy = ScheduleSetBy(rawValue: intValue) {
                        scheduleSetBy = setBy
                    }
                    if scheduledAt != nil, otaSoftwareStates[vin] == nil {
                        otaSoftwareStates[vin] = .scheduled
                    }
                }
            } catch {
                try Task.checkCancellation()
                if PolestarAPI.isGlobalFailure(error) { throw error }
                if case PolestarError.invalidResponse = error, timeoutInterval != nil {
                    softwareScheduleRetryAfter[vin] = now().addingTimeInterval(Self.softwareScheduleStandDown)
                }
                if firstError == nil { firstError = error }
            }
        }

        guard generation == sessionGeneration && softwareReadGeneration[vin] == readGeneration else { throw CancellationError() }
        if requireComplete, let firstError { throw firstError }
        if let info {
            var merged = info
            merged.scheduledAt = info.scheduledAt ?? scheduledAt
            merged.scheduleSetBy = scheduleSetBy
            merged.scheduleRelativeMinutes = relativeMinutes ?? info.scheduleRelativeMinutes
            return merged
        }
        if let scheduledAt {
            // A schedule exists but GetSoftwareInfo returned nothing, so the target version is
            // genuinely unknown here. Report the schedule and leave every version field nil
            // rather than inventing one.
            return VehicleSoftwareInfo(state: .scheduled, scheduledAt: scheduledAt,
                                       scheduleSetBy: scheduleSetBy,
                                       scheduleRelativeMinutes: relativeMinutes)
        }
        if let firstError { throw firstError }
        return VehicleSoftwareInfo(noUpdateAvailable: true)
    }

    private func rememberSoftwareID(_ id: String, vin: String) {
        guard !id.isEmpty else { return }
        otaSoftwareIDs[vin] = id
    }

}
