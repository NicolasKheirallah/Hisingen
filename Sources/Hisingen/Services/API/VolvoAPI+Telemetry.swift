import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension VolvoAPI {
    func fetchVehicleStateImplementation(
        vin: String,
        features: FeatureSelection,
        cachePolicy: VehicleFetchCachePolicy = .respectTTL
    ) async throws -> VehicleState {
        try await refreshTokenIfNeeded()
        guard accessToken != nil else { throw VolvoError.authenticationRequired(.expiredSession) }
        let bypassCache = cachePolicy == .bypassDisplayCaches

        let details: VolvoVehicleDetailsDTO
        var vehicleNotServed = false
        var marketRefused = false
        do {
            details = try await vehicleDetails(vin: vin)
        } catch {
            // Auth, rate-limit and outage errors must reach the caller. Only a provider-specific
            // gap falls back, and with nil fields so the powertrain stays unknown instead of
            // assuming an electric car.
            if Self.isRequestLevelFailure(error) { throw error }
            if case .client(let status) = error as? VolvoError { vehicleNotServed = status == 404 || status == 410 }
            if case .regionRestricted = error as? VolvoError { marketRefused = true }
            details = VolvoVehicleDetailsDTO(
                vin: vin, modelYear: nil, descriptions: nil,
                fuelType: nil, externalColour: nil, gearbox: nil, batteryCapacityKWH: nil, numberOfDoors: nil,
                images: nil, specifications: nil
            )
        }
        let powertrain = VolvoPowertrain.classify(fuelType: details.fuelType)
        let needsEnergy = powertrain.hasElectricRange
            && (features.contains(.chargingDetails) || features.contains(.remoteCharging)
                || features.contains(.batteryDiagnostics))

        let needsStatistics = features.contains(.tripMeters)
            || (powertrain.hasFuelRange && features.contains(.batteryDiagnostics))

        let needsFuel = Self.needsFuelRead(powertrain: powertrain, fuelType: details.fuelType)
        // A session recorded without `location:read` gets a hard 403 from /location/, and
        // the optional() wrapper would stand the endpoint down for an hour on every answer.
        // Skipping the read entirely leaves the map card to its existing "no location"
        // handling and keeps the request off the wire. Nil (nothing recorded) still reads.
        let locationScopeGranted = await hasGranted("location:read")
        let needsWeather = features.contains(.vehicleWeather)
        let needsLocation = features.contains(.vehicleLocation) || needsWeather
        async let fuelTask: VolvoFuelDTO? = optional(enabled: needsFuel, key: "fuel", vin: vin, bypassCache: bypassCache) {
            try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/fuel", scope: .vehicle(vin))
        }

        async let energyTask: VolvoEnergyStateDTO? = optional(enabled: needsEnergy, key: "energy-state", vin: vin, bypassCache: bypassCache) {
            try await self.get("/energy/v2/vehicles/\(Self.encodePathComponent(vin))/state", scope: .vehicle(vin))
        }
        async let doorsTask: VolvoDoorsDTO? = optional(
            enabled: features.contains(.exteriorStatus) || features.contains(.remoteLocks), key: "doors", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/doors", scope: .vehicle(vin)) }
        async let windowsTask: VolvoWindowsDTO? = optional(
            enabled: features.contains(.exteriorStatus) || features.contains(.remoteWindows), key: "windows", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/windows", scope: .vehicle(vin)) }
        async let tyresTask: VolvoTyresDTO? = optional(
            enabled: features.contains(.tyreAndWarnings), key: "tyres", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/tyres", scope: .vehicle(vin)) }
        async let diagnosticsTask: VolvoDiagnosticsDTO? = optional(
            enabled: features.contains(.vehicleHealth) || features.contains(.tyreAndWarnings), key: "diagnostics", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/diagnostics", scope: .vehicle(vin)) }
        async let engineDiagnosticsTask: VolvoDiagnosticsDTO? = optional(
            enabled: features.contains(.vehicleHealth) || features.contains(.tyreAndWarnings), key: "engine-diagnostics", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/engine", scope: .vehicle(vin)) }
        async let odometerTask: VolvoOdometerDTO? = optional(
            enabled: features.contains(.vehicleHealth), key: "odometer", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/odometer", scope: .vehicle(vin)) }
        async let statisticsTask: VolvoStatisticsDTO? = optional(
            enabled: needsStatistics, key: "statistics", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/statistics", scope: .vehicle(vin)) }
        async let locationAndWeatherTask: (VolvoLocationDTO?, VehicleWeather?) = {
            let loc: VolvoLocationDTO? = try await optional(
                enabled: needsLocation && locationScopeGranted != false, key: "location", vin: vin, bypassCache: bypassCache
            ) { try await self.get("/location/v1/vehicles/\(Self.encodePathComponent(vin))/location", scope: .vehicle(vin)) }
            let fetchedWeather: VehicleWeather?
            if needsWeather, let coords = loc?.geometry?.coordinates, coords.count >= 2 {
                fetchedWeather = await self.weather(latitude: coords[1], longitude: coords[0], vin: vin, bypassCache: bypassCache)
            } else {
                fetchedWeather = nil
            }
            return (loc, fetchedWeather)
        }()
        async let brakesTask: VolvoBrakesDTO? = optional(
            enabled: features.contains(.vehicleHealth) || features.contains(.tyreAndWarnings), key: "brakes", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/brakes", scope: .vehicle(vin)) }
        async let warningsTask: VolvoWarningsDTO? = optional(
            enabled: features.contains(.vehicleHealth) || features.contains(.tyreAndWarnings), key: "warnings", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/warnings", scope: .vehicle(vin)) }
        // engine-status only feeds `fuelSystem.isEngineRunning`, so fetch it when the
        // fuel/powertrain information is actually part of the requested features instead of
        // paying two round trips on every narrow fetch (garage scans, trip-meters-only).
        // A battery car has no engine to report, so the charging and battery features do not
        // pull engine-status in for it.
        let needsEngineStatus = needsFuel
            || ((features.contains(.chargingDetails) || features.contains(.batteryDiagnostics))
                && powertrain != .bev)
        async let engineStatusTask: VolvoEngineStatusDTO? = optional(
            enabled: needsEngineStatus, key: "engine-status", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/engine-status", scope: .vehicle(vin)) }
        // command-accessibility backs the availability badge and the remote-control cards;
        // its results are TTL-throttled, so fetch it only when one of those is requested.
        let needsCommandAccessibility = features.contains(.vehicleAvailability)
            || !features.enabled.isDisjoint(with: AppFeature.remoteFeatures)
        async let commandAccessibilityTask: VolvoCommandAccessibilityDTO? = optional(
            enabled: needsCommandAccessibility, key: "command-accessibility", vin: vin, bypassCache: bypassCache
        ) { try await self.get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/command-accessibility", scope: .vehicle(vin)) }
        // The command list gates the remote controls, so it has its own age rule rather than the
        // display TTL the other optional endpoints use: refreshed once it is older than the
        // freshness window, and kept (marked stale) when that refresh fails.
        let needsCommandCapabilities = !features.enabled.isDisjoint(with: AppFeature.remoteFeatures)
        async let commandsTask: AdvertisedCommandList? = advertisedCommandList(
            vin: vin, enabled: needsCommandCapabilities)

        // Premium VOC subscription, which Volvo documents as applying only to PHEV Classic. On a
        // BEV the flag has no meaning, so this skips the request rather than asking a question
        // that cannot apply to the car.
        async let subscriptionTask: Bool? = fetchVOCSubscriptionIfRelevant(
            vin: vin, powertrain: powertrain
        )
        async let energyCapsTask: VolvoEnergyCapabilitiesDTO? = needsEnergy
            ? try? await fetchEnergyCapabilities(vin: vin)
            : nil
        async let carImageTask: Void = {
            guard features.contains(.vehicleImage) else { return }
            await self.fetchCarImage(vin: vin, imageUrlString: details.images?.exteriorImageUrl)
        }()
        async let interiorImageTask: Void = {
            guard features.contains(.vehicleImage) else { return }
            await self.fetchInteriorImage(vin: vin, imageUrlString: details.images?.interiorImageUrl)
        }()

        let fuel = try await fuelTask
        let energy = try await energyTask
        let doors = try await doorsTask
        let windows = try await windowsTask
        let tyres = try await tyresTask
        let diagnostics = try await diagnosticsTask
        let engineDiagnostics = try await engineDiagnosticsTask
        let odometer = try await odometerTask
        let statistics = try await statisticsTask
        let (location, weather) = try await locationAndWeatherTask
        let brakes = try await brakesTask
        let warnings = try await warningsTask
        let engineStatus = try await engineStatusTask
        let commandAccessibility = try await commandAccessibilityTask
        let commands = try await commandsTask
        let hasPremiumSubscription = await subscriptionTask
        let energyCaps = await energyCapsTask
        _ = await (carImageTask, interiorImageTask)
        // Volvo lists cars it does not serve: the vehicle itself and every resource under it answer
        // 404. An empty snapshot would look like a car with no data. A 404 does not say why, so
        // only an answer that names the market is reported as a market limit.
        let answers: [Any?] = [fuel, energy, doors, windows, tyres, diagnostics, engineDiagnostics, odometer,
                               statistics, location, brakes, warnings, engineStatus, commandAccessibility, commands]
        if answers.allSatisfy({ $0 == nil }) {
            if marketRefused { throw VolvoError.marketNotSupported }
            if vehicleNotServed { throw VolvoError.vehicleNotServed }
        }
        // The provider names why a wrapped field has no value. Collect those answers once per
        // sweep; the capability inspector shows them, and a domain whose every reading failed
        // is marked unavailable with the provider's own reason rather than a generic one.
        let supplemental = VolvoScopeCatalog.supplementalReadings(
            fuel: fuel, tyres: tyres, brakes: brakes, warnings: warnings)
        let degradedReadings = VolvoScopeCatalog.degradedReadings(
            energy: energy, availability: commandAccessibility,
            doors: doors, windows: windows, odometer: odometer)

        let vehicleLocation: VehicleLocation? = location.flatMap { (loc: VolvoLocationDTO) -> VehicleLocation? in
            guard let coords = loc.geometry?.coordinates, coords.count >= 2 else { return nil }
            return VehicleLocation(
                latitude: coords[1],
                longitude: coords[0],
                heading: loc.properties?.heading.flatMap(Double.init),
                speed: loc.speedKmH,
                timestamp: loc.properties?.timestamp,
                altitudeMeters: loc.altitudeMeters,
                parkingBrakeEngaged: Self.volvoParkingBrake(brakes?.parkingBrakeStatus?.value)
            )
        }

        try Task.checkCancellation()

        let reportedAt: Date? = [
            supplemental.reportedAt,
            energy?.batteryChargeLevel?.updatedAt,
            energy?.electricRange?.updatedAt,
            energy?.chargingSystemStatus?.updatedAt,
            energy?.chargingStatus?.updatedAt,
            energy?.chargerConnectionStatus?.updatedAt,
            energy?.chargingPower?.updatedAt,
            diagnostics?.serviceWarning?.updatedAt,
            engineDiagnostics?.engineCoolantLevelWarning?.updatedAt,
            engineDiagnostics?.oilLevelWarning?.updatedAt,
            doors?.centralLock?.updatedAt,
            windows?.frontLeftWindow?.updatedAt,
            odometer?.odometer?.updatedAt,
            statistics?.tripMeterAutomatic?.updatedAt,
            location?.properties?.timestamp,
            commandAccessibility?.availabilityStatus?.updatedAt
        ]
            .compactMap { $0 }.max()

        // Volvo exposes no climate-status resource. Climatization is command-only
        // (POST .../commands/climatization-start|stop); every GET spelling under
        // connected-vehicle/v2, energy/v2 and location/v1 404s at the gateway's routing
        // layer, before authentication, exactly like a path that was never registered.
        // Climate is command-only in Connected Vehicle API v2. Do not synthesize a current
        // activity or setpoint from the availability of start/stop commands.
        let climate: VehicleClimateStatus? = nil

        // Volvo publishes no software/OTA resource. The Connected Vehicle API v2 surface is
        // details, doors, windows, tyres, warnings, diagnostics, engine, engine-status, brakes,
        // fuel, odometer, statistics, commands, command-accessibility – and the Energy and
        // Location APIs alongside it. None of them reports a firmware level or update state,
        // so there is nothing to show and nothing to invent.
        let software: VehicleSoftwareInfo? = nil

        var unavailable = SnapshotAssembly.UnavailableFeatures()
        unavailable.mark(.softwareUpdates, when: features.contains(.softwareUpdates))
        unavailable.mark(.exteriorStatus, when: features.contains(.exteriorStatus) && doors == nil && windows == nil)
        unavailable.mark(.tyreAndWarnings, when: features.contains(.tyreAndWarnings) && tyres == nil)
        unavailable.mark(.vehicleHealth,
                         when: features.contains(.vehicleHealth) && diagnostics == nil && engineDiagnostics == nil && odometer == nil)
        unavailable.mark(.tripMeters, when: features.contains(.tripMeters) && statistics == nil)
        unavailable.mark(.vehicleLocation, when: features.contains(.vehicleLocation) && vehicleLocation == nil)
        unavailable.mark(.vehicleWeather, when: needsWeather && weather == nil)
        unavailable.mark(.chargingSchedule, when: features.contains(.chargingSchedule))
        let energyAnsweredNothing = energy != nil
            && energy?.batteryChargeLevel?.value == nil
            && energy?.rangeKm == nil
            && energy?.chargingStateValue == nil
        unavailable.mark(.chargingDetails, when: features.contains(.chargingDetails)
                         && energyAnsweredNothing && !degradedReadings.isEmpty)

        var openings: [OpeningReading] = []
        let doorFields: [(VehicleOpening, String?)] = [
            (.frontLeftDoor, doors?.frontLeftDoor?.value), (.frontRightDoor, doors?.frontRightDoor?.value),
            (.rearLeftDoor, doors?.rearLeftDoor?.value), (.rearRightDoor, doors?.rearRightDoor?.value),
            (.hood, doors?.hood?.value), (.tailgate, doors?.tailgate?.value), (.chargeLid, doors?.tankLid?.value)
        ]
        let windowFields: [(VehicleOpening, String?)] = [
            (.frontLeftWindow, windows?.frontLeftWindow?.value), (.frontRightWindow, windows?.frontRightWindow?.value),
            (.rearLeftWindow, windows?.rearLeftWindow?.value), (.rearRightWindow, windows?.rearRightWindow?.value),
            (.sunroof, windows?.sunroof?.value)
        ]
        for (opening, raw) in doorFields + windowFields {
            if let state = OpeningState(volvoStatus: raw) { openings.append(OpeningReading(opening: opening, state: state)) }
        }
        let exterior: ExteriorSnapshot? = (doors != nil || windows != nil)
            ? ExteriorSnapshot(openings: openings, isLocked: doors?.isLocked, alarmTriggered: nil)
            : nil

        // Exterior timestamp: the newest reading across every door, lid and window field.
        let exteriorFields: [VolvoField<String>?] = [
            doors?.centralLock, doors?.frontLeftDoor, doors?.frontRightDoor, doors?.rearLeftDoor,
            doors?.rearRightDoor, doors?.hood, doors?.tailgate, doors?.tankLid,
            windows?.frontLeftWindow, windows?.frontRightWindow, windows?.rearLeftWindow,
            windows?.rearRightWindow, windows?.sunroof
        ]
        let exteriorReportedAt: Date? = exteriorFields.compactMap { $0?.updatedAt }.max()

        /// Volvo refreshes each resource on its own schedule: on one live account the doors
        /// carried today's timestamp while the odometer, tyres and diagnostics sat a day behind,
        /// and the energy state was three hours old. Folding every field into one `reportedAt`
        /// stamped all of them with the newest timestamp in the sweep, so a day-old odometer read
        /// as a fresh one. Carrying each endpoint's own `updatedAt` per reading lets every card
        /// report the age of the value it actually shows.
        var readingDates: [VehicleReading: Date] = [:]
        if let date = (energy?.batteryChargeLevel ?? fuel?.batteryChargeLevel)?.updatedAt {
            readingDates[.battery] = date
        }
        if let date = (energy?.electricRange?.updatedAt ?? statistics?.distanceToEmptyBattery?.updatedAt) {
            readingDates[.range] = date
        }
        if let date = (energy?.chargingStatus ?? energy?.chargingSystemStatus
                        ?? energy?.chargerConnectionStatus)?.updatedAt {
            readingDates[.charging] = date
        }
        if let date = doors?.centralLock?.updatedAt { readingDates[.locks] = date }
        if let date = exteriorReportedAt { readingDates[.openings] = date }
        if let date = odometer?.odometer?.updatedAt { readingDates[.odometer] = date }
        if let date = [diagnostics?.serviceWarning?.updatedAt, tyres?.frontLeft?.updatedAt,
                       tyres?.frontRight?.updatedAt, tyres?.rearLeft?.updatedAt, tyres?.rearRight?.updatedAt,
                       brakes?.frontBrakePadStatus?.updatedAt,
                       engineDiagnostics?.oilLevelWarning?.updatedAt]
            .compactMap({ $0 }).max() {
            readingDates[.health] = date
        }
        if let date = (fuel?.fuelLevelPercent ?? fuel?.fuelAmount)?.updatedAt { readingDates[.fuel] = date }
        if features.contains(.vehicleLocation), let date = location?.properties?.timestamp {
            readingDates[.location] = date
        }
        if let date = commandAccessibility?.availabilityStatus?.updatedAt {
            readingDates[.availability] = date
        }

        var probes = VehicleProbedCapabilities()
        if doors != nil || windows != nil { probes.record(.exteriorStatus, as: .supported) }
        if diagnostics != nil { probes.record(.serviceWarnings, as: .supported) }
        if tyres?.readings.contains(where: { $0.kilopascals != nil }) == true {
            probes.record(.tyrePressureValues, as: .supported)
        }
        if let commands {
            // A stale list still answers. Dropping it here would leave every command probe
            // unrecorded, and the model table would then decide whether a control the car does
            // support is offered. The probe carries the caveat instead.
            let names = commands.names
            probes.reportedCommandNames = names.sorted()
            probes.commandListIsStale = commands.isStale
            func advertised(_ kinds: [VolvoCommandCatalog.Kind]) -> Bool {
                kinds.contains { VolvoCommandCatalog.isAdvertised($0, in: names) }
            }
            probes.record(.climateStartStop, as: advertised([.climateStart, .climateStop]) ? .supported : .unavailable)
            probes.record(.locks, as: advertised([.lock, .unlock]) ? .supported : .unavailable)
            probes.record(.reducedGuardLock, as: advertised([.lockReducedGuard]) ? .supported : .unavailable)
            probes.record(.honkAndFlash, as: advertised([.honkAndFlash, .flash, .honk]) ? .supported : .unavailable)
            probes.record(.engineStart, as: advertised([.engineStart, .engineStop]) ? .supported : .unavailable)
        }
        if statistics?.tripMeterManual != nil || statistics?.tripMeterAutomatic != nil {
            probes.record(.tripMeters, as: .supported)
        }

        // Volvo's energy-capabilities response is the one place a backend states, per VIN,
        // which energy fields the car can report. Probe every decoded flag so a field the
        // car cannot report reads as "not available" (and its charging-card row hides)
        // instead of as a blank that might just have failed to decode.
        let energyFlagProbes: [(capability: VehicleCapability, supported: Bool?)] = [
            (.batteryChargeLevel, energyCaps?.batteryChargeLevel?.isSupported),
            (.electricRange, energyCaps?.electricRange?.isSupported),
            (.chargerConnectionStatus, energyCaps?.chargerConnectionStatus?.isSupported),
            (.chargingSystemStatus, energyCaps?.chargingSystemStatus?.isSupported),
            (.chargingType, energyCaps?.chargingType?.isSupported),
            (.chargerPowerStatus, energyCaps?.chargerPowerStatus?.isSupported),
            (.chargingPower, energyCaps?.chargingPower?.isSupported),
            (.estimatedChargingTimeToTarget, energyCaps?.estimatedChargingTimeToTargetBatteryChargeLevel?.isSupported),
            (.chargingCurrentLimit, energyCaps?.chargingCurrentLimit?.isSupported),
            (.chargeTarget, energyCaps?.targetBatteryChargeLevel?.isSupported)
        ]
        for (capability, supported) in energyFlagProbes {
            guard let supported else { continue }
            probes.record(capability, as: supported ? .supported : .unavailable)
        }

        let batteryPct: Double? = energy?.batteryChargeLevel?.value ?? fuel?.batteryChargeLevel?.value
        let rangeKm: Int? = energy?.rangeKm ?? statistics?.distanceToEmptyBatteryKm
        // `/energy/v2/state` reports `estimatedChargingTimeToTargetBatteryChargeLevel: 0` while
        // parked/unplugged (verified live) – treat a non-positive estimate as "no estimate".
        let estMinutes: Int? = energy?.estTimeToTargetMinutes.flatMap { $0 > 0 ? $0 : nil }
        let targetPct: Int? = energy?.targetPercent
        let chargingWatts: Int? = energy?.chargingPowerWatts
        let currentDrawAmps: Int? = energy?.chargingCurrent?.value.map { Int($0.rounded()) }
        let currentLimitAmps: Int? = energy?.chargingCurrentLimit?.value.map { Int($0.rounded()) }
        let chargingVolts: Int? = energy?.chargingVoltage?.value.map { Int($0.rounded()) }
        let chargingState: ChargingState = ChargingState(volvoChargingStatus: energy?.chargingStateValue)
        let chargerConn: ChargerConnection = ChargerConnection(volvoConnectionStatus: energy?.chargerConnectionStatus?.value)
        let chargingType = ChargingType(volvoChargingType: energy?.chargingType?.value)
        let chargerPowerState = ChargerPowerState(volvoPowerStatus: energy?.chargerPowerStatus?.value)
        // Not every Volvo VIN starts with a Volvo prefix, and an unnamed car with any other prefix
        // resolves to the Polestar family.
        let modelName: String? = details.descriptions?.model
            ?? (VehicleModelFamily(modelName: nil, vin: vin).brand == .volvo ? nil : VehicleBrand.volvo.displayName)
        let modelYear: String? = details.modelYear.map(String.init)
        let odometerKm: Int? = odometer?.odometerKm
        let daysToService: Int? = diagnostics?.daysToServiceApprox
        let distToService: Int? = diagnostics?.distanceToServiceKm
        let serviceWarn: Bool = diagnostics?.hasServiceWarning ?? false
        var fluidWarns: [String] = diagnostics?.fluidWarnings ?? []
        for warning in engineDiagnostics?.fluidWarnings ?? [] where !fluidWarns.contains(warning) {
            fluidWarns.append(warning)
        }
        if volvoWarningIsPresent(brakes?.brakeFluidLevelWarning?.value),
           !fluidWarns.contains(L10n.text("Brake fluid")) {
            fluidWarns.append(L10n.text("Brake fluid"))
        }

        var vehicleWarnings: [VehicleWarning] = diagnostics?.vehicleWarnings ?? []
        for warning in engineDiagnostics?.vehicleWarnings ?? [] where !vehicleWarnings.contains(warning) {
            vehicleWarnings.append(warning)
        }
        var reportedWarnings: [VehicleWarning] = []
        let diagnosticWarningFields: [(String?, VehicleWarning)] = [
            (diagnostics?.brakeFluidLevelWarning?.value, .brakeFluid),
            (engineDiagnostics?.engineCoolantLevelWarning?.value, .engineCoolant),
            (engineDiagnostics?.oilLevelWarning?.value, .oil),
            (diagnostics?.washerFluidLevelWarning?.value, .washerFluid),
            (diagnostics?.batteryChargeLevelWarning?.value, .lowVoltageBattery),
            (brakes?.brakeFluidLevelWarning?.value, .brakeFluid)
        ]
        for (raw, warning) in diagnosticWarningFields {
            guard let raw = raw?.uppercased(), !raw.isEmpty, raw != "UNSPECIFIED" else { continue }
            if !reportedWarnings.contains(warning) { reportedWarnings.append(warning) }
        }
        let activeBulbWarnings = warnings?.activeWarnings ?? []
        if !activeBulbWarnings.isEmpty && !vehicleWarnings.contains(.exteriorLight) {
            vehicleWarnings.append(.exteriorLight)
        }
        if warnings?.hasReportedLightStatus == true {
            reportedWarnings.append(.exteriorLight)
        }

        // Tyre pressure warnings live on `tyres[].warning`, not their own diagnostics field, so
        // they must be folded into `vehicleWarnings`/`reportedWarnings` explicitly – otherwise
        // `Notifier.warningLabels` (which only reads `healthDetails.warnings`) never sees a
        // flagged tyre and no notification fires even though the UI already shows it.
        let tyreReadings = tyres?.readings ?? []
        if tyreReadings.contains(where: { $0.warning != .unknown }) {
            if !reportedWarnings.contains(.tyrePressure) { reportedWarnings.append(.tyrePressure) }
            if tyreReadings.contains(where: { $0.warning.needsAttention }), !vehicleWarnings.contains(.tyrePressure) {
                vehicleWarnings.append(.tyrePressure)
            }
        }

        let health: VehicleHealthDetails? = (tyres != nil || diagnostics != nil || engineDiagnostics != nil || warnings != nil || brakes != nil)
            ? VehicleHealthDetails(
                tyres: tyres?.readings ?? [],
                warnings: vehicleWarnings,
                reportedWarnings: reportedWarnings,
                lightFailures: activeBulbWarnings
            )
            : nil
        let batteryDiag: BatteryDiagnostics? = features.contains(.batteryDiagnostics)
            ? BatteryDiagnostics(
                timeToTargetMinutes: estMinutes,
                timeToMinimumSOCMinutes: nil,
                chargerPowerState: chargerPowerState,
                averageConsumption: statistics?.averageEnergyConsumptionKwhPer100Km,
                averageConsumptionSinceCharge: statistics?.averageEnergyConsumptionSinceChargeKwhPer100Km,
                averageConsumptionAutomatic: statistics?.averageEnergyConsumptionAutomaticKwhPer100Km,
                energyUsedSinceChargeWh: nil
            )
            : nil
        let tripManual: Double? = statistics?.tripMeterManualKm
        let tripAuto: Double? = statistics?.tripMeterAutomaticKm
        let probesResult: VehicleProbedCapabilities? = probes.count > 0 ? probes : nil
        let fuelPct: Double? = fuel?.percentage
        let fuelRange: Int? = fuel?.rangeKm ?? statistics?.distanceToEmptyTankKm
        let fuelLiters: Double? = fuel?.liters
        // Prefer the lifetime figure; fall back to the automatic-trip one Volvo also exposes.
        let avgFuelConsumption: Double? = statistics?.averageFuelConsumption?.value
            ?? statistics?.averageFuelConsumptionAutomatic?.value
        let isEngineRunning: Bool? = engineStatus?.isRunning
        // vehicle-details batteryCapacityKWH is a vehicle specification, not BMS SoH telemetry.
        let batteryCap: Double? = details.batteryCapacityKWH
        let carImg: Data? = features.contains(.vehicleImage) ? (carImageData[vin] ?? imageCache.image(for: vin)) : nil
        let interiorImg: Data? = features.contains(.vehicleImage)
            ? (interiorImageData[vin] ?? imageCache.interiorImage(for: vin)) : nil
        let availability: VehicleAvailability = {
            guard let commandAccessibility else { return .unknown }
            return commandAccessibility.isAvailable
                ? .available
                : .unavailable(reason: commandAccessibility.reason)
        }()

        var state = VehicleState(
            energy: EnergyAndChargingSnapshot(
                batteryPercentage: batteryPct,
                rangeKm: rangeKm,
                chargingState: chargingState,
                estimatedTimeToFullMinutes: energy?.estTimeToFullMinutes.flatMap { $0 > 0 ? $0 : nil },
                targetPercentage: targetPct,
                powerWatts: chargingWatts,
                currentAmps: currentDrawAmps,
                voltageVolts: chargingVolts,
                type: chargingType,
                connection: chargerConn,
                reportedBatteryCapacityKwh: batteryCap,
                diagnostics: batteryDiag
            ),
            identity: VehicleIdentitySnapshot(
                availability: availability,
                modelName: modelName,
                modelYear: modelYear,
                vin: vin,
                imageData: carImg
            ),
            maintenance: MaintenanceAndHealthSnapshot(
                odometerKm: odometerKm,
                details: health,
                service: ServiceSnapshot(
                    daysToService: daysToService,
                    distanceToServiceKm: distToService,
                    serviceWarning: serviceWarn,
                    fluidWarnings: fluidWarns
                )
            ),
            freshness: SnapshotFreshness(
                fetchedAt: Date(),
                vehicleReportedAt: reportedAt,
                readingDates: readingDates,
                dataWarnings: activeBulbWarnings,
                unavailableFeatures: unavailable.features
            ).recordedSource(.volvo),
            exteriorStatus: exterior,
            softwareInfo: software,
            climateStatus: climate,
            tripComputer: TripComputerSnapshot(
                manualTripKm: tripManual,
                automaticTripKm: tripAuto
            ),
            weather: weather,
            location: features.contains(.vehicleLocation) ? vehicleLocation : nil,
            probedCapabilities: probesResult,
            powertrain: powertrain,
            fuelSystem: FuelSystemSnapshot(levelPercent: fuelPct, rangeKm: fuelRange)
        )
        // Volvo serialises some absent descriptors as the literal string "null" (seen live on
        // `descriptions.upholstery`), which would otherwise render verbatim in the UI.
        state.identity.externalColour = details.externalColour.volvoMeaningful
        state.identity.gearbox = details.gearbox.volvoMeaningful
        state.maintenance.service.engineHoursToService = diagnostics?.engineHoursToService?.value
        state.tripComputer.averageSpeedKmH = statistics?.averageSpeedKmH
        state.tripComputer.manualAverageSpeedKmH = statistics?.averageSpeedManualKmH.map { Int($0.rounded()) }
        state.tripComputer.automaticAverageSpeedKmH = statistics?.averageSpeedAutomaticKmH.map { Int($0.rounded()) }
        state.fuelSystem.amountLiters = fuelLiters
        state.fuelSystem.averageConsumptionLPer100Km = avgFuelConsumption
        state.fuelSystem.isEngineRunning = isEngineRunning
        state.fuelSystem.type = details.fuelType.volvoMeaningful
        state.identity.upholstery = details.descriptions?.upholstery.volvoMeaningful
        state.identity.steeringOrientation = details.descriptions?.steering.volvoMeaningful
        state.identity.driveType = details.specifications?.driveType.volvoMeaningful
        state.identity.enginePowerKw = details.specifications?.enginePowerKw
        state.identity.grossWeightKg = details.specifications?.grossWeightKg
        state.identity.numberOfSeats = details.specifications?.numberOfSeats
        state.identity.numberOfDoors = details.numberOfDoors
        state.identity.availabilityReportedAt = commandAccessibility?.availabilityStatus?.updatedAt
        state.identity.hasPremiumSubscription = hasPremiumSubscription
        state.maintenance.service.trigger = diagnostics?.serviceTrigger?.value.volvoMeaningful
        state.tripComputer.electricRangeKm = statistics?.distanceToEmptyBatteryKm
        state.energy.currentLimitAmps = currentLimitAmps
        state.energy.currentLimitReportedAt = energy?.chargingCurrentLimit?.updatedAt
        state.energy.targetPercentageReportedAt = energy?.targetBatteryChargeLevel?.updatedAt
        state.exteriorStatus?.reportedAt = exteriorReportedAt
        state.identity.interiorImageData = interiorImg
        state.tripComputer.electricDistanceKm = statistics?.electricDistanceKm
        state.tripComputer.fuelDistanceKm = statistics?.fuelDistanceKm
        state.tripComputer.regeneratedEnergyKwh = statistics?.regeneratedEnergyKwh
        state.maintenance.frontBrakePadStatus = brakes?.frontBrakePadStatus?.value
        state.maintenance.rearBrakePadStatus = brakes?.rearBrakePadStatus?.value
        state.maintenance.service.preferredWorkshopID = diagnostics?.workshopId?.value.volvoMeaningful
        state.maintenance.service.preferredWorkshopName = diagnostics?.workshopName?.value.volvoMeaningful
        state.energy.estimatedTimeToTargetMinutes = estMinutes
        // Scope evidence is persisted with the grant; the refresh only reads it back. Attaching
        // it here keeps the inspector's answer travelling with the snapshot the reader is
        // looking at, including one restored from the offline copy.
        let scopeRecord = await MainActor.run {
            (requested: preferences.volvoRequestedScopes,
             granted: preferences.volvoGrantedScopes.isEmpty ? nil : preferences.volvoGrantedScopes,
             tier: preferences.volvoGrantTier.flatMap(VolvoAPI.ScopeTier.init(rawValue:)),
             recordedAt: preferences.volvoScopeGrantRecordedAt)
        }
        state.providerReport = VolvoScopeCatalog.report(
            requestedScopes: scopeRecord.requested,
            grantedScopes: scopeRecord.granted,
            tier: scopeRecord.tier,
            recordedAt: scopeRecord.recordedAt,
            degradedReadings: degradedReadings + supplemental.degraded)
        state.providerReport?.serviceFailures = serviceFailures(
            vin: vin, locationNotGranted: needsLocation && locationScopeGranted == false)
        return state
    }

    /// Fuel is read for combustion-capable powertrains, and for a fuel string this classifier
    /// does not recognise. `NONE` and the electric strings classify as `.bev`, so they skip it.
    static func needsFuelRead(powertrain: PowertrainType, fuelType: String?) -> Bool {
        powertrain.hasFuelRange || (powertrain == .unknown && fuelType != nil)
    }

    private static func volvoParkingBrake(_ raw: String?) -> Bool? {
        switch raw?.uppercased() {
        case "ENGAGED", "APPLIED", "ON": return true
        case "DISENGAGED", "RELEASED", "OFF": return false
        default: return nil
        }
    }

    private func weather(latitude: Double, longitude: Double, vin: String, bypassCache: Bool = false) async -> VehicleWeather? {
        guard (-90...90).contains(latitude), (-180...180).contains(longitude) else { return nil }
        let roundedLatitude = OpenMeteoCoordinate.rounded(latitude)
        let roundedLongitude = OpenMeteoCoordinate.rounded(longitude)
        let epoch = sessionEpoch
        if !bypassCache,
           let cached = weatherCache[vin], cached.epoch == epoch,
           cached.latitude == roundedLatitude, cached.longitude == roundedLongitude,
           let timestamp = cached.weather.timestamp, Date().timeIntervalSince(timestamp) < 300 {
            return cached.weather
        }
        let client = OpenMeteoWeatherClient(session: session, diagnosticLog: .shared, provider: .volvo)
        let weather = await client.weatherWithForecast(latitude: latitude, longitude: longitude, scope: .vehicle(vin), bypassCache: bypassCache)
        guard !Task.isCancelled, sessionEpoch == epoch, let weather else { return nil }
        weatherCache[vin] = (roundedLatitude, roundedLongitude, epoch, weather)
        return weather
    }

    /// Car imagery arrives as a server-named URL. It is fetched without credentials, but
    /// only from Polestar/Volvo hosts over https: anything else is ignored, not fetched.
    private static func allowedImageURL(_ text: String) -> URL? {
        guard let url = URL(string: text), url.scheme == "https", let host = url.host?.lowercased(),
              host == "volvocars.com" || host.hasSuffix(".volvocars.com")
              || host == "polestar.com" || host.hasSuffix(".polestar.com") else { return nil }
        return url
    }

    private func fetchCarImage(vin: String, imageUrlString: String?) async {
        if carImageData[vin] != nil || imageCache.image(for: vin) != nil { return }
        guard let imageUrlString, let url = Self.allowedImageURL(imageUrlString) else { return }
        guard let (bytes, response) = try? await perform(URLRequest(url: url), limit: 5_000_000,
                                                        operation: "vehicle image",
                                                        scope: .vehicle(vin)),
              response.statusCode == 200,
              bytes.count <= 5_000_000 else { return }
        carImageData[vin] = bytes
        imageCache.save(bytes, for: vin)
    }

    private func fetchInteriorImage(vin: String, imageUrlString: String?) async {
        if interiorImageData[vin] != nil || imageCache.interiorImage(for: vin) != nil { return }
        guard let imageUrlString, let url = Self.allowedImageURL(imageUrlString) else { return }
        guard let (bytes, response) = try? await perform(URLRequest(url: url), limit: 5_000_000,
                                                        operation: "vehicle interior image",
                                                        scope: .vehicle(vin)),
              response.statusCode == 200,
              bytes.count <= 5_000_000 else { return }
        interiorImageData[vin] = bytes
        imageCache.saveInterior(bytes, for: vin)
    }



    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState {
        try await fetchVehicleStateImplementation(vin: vin, features: features, cachePolicy: .respectTTL)
    }

    func fetchVehicleState(
        vin: String,
        features: FeatureSelection,
        cachePolicy: VehicleFetchCachePolicy
    ) async throws -> VehicleState {
        try await fetchVehicleStateImplementation(vin: vin, features: features, cachePolicy: cachePolicy)
    }
}
