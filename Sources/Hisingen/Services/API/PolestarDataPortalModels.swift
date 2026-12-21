import Foundation
@testable import HisingenDomain

func portalValue(_ value: Double?, range: ClosedRange<Double>) -> Double? {
    guard let value, value.isFinite, range.contains(value) else { return nil }
    return value
}

func portalRoundedInt(_ value: Double, range: ClosedRange<Double> = -1_000_000_000...1_000_000_000) -> Int? {
    guard value.isFinite, range.contains(value) else { return nil }
    return Int(exactly: value.rounded())
}

// MARK: - Envelopes and Common Types

struct PolestarDataPortalTimestamp: Codable, Sendable, Equatable {
    let seconds: String?
    let nanos: Int?

    var date: Date? {
        guard let seconds, let sec = Double(seconds), sec.isFinite, (-62_135_596_800...253_402_300_799).contains(sec), (0...999_999_999).contains(nanos ?? 0) else { return nil }
        let nanoOffset = Double(nanos ?? 0) / 1_000_000_000.0
        return Date(timeIntervalSince1970: sec + nanoOffset)
    }
}

struct PolestarDataPortalMeta: Codable, Sendable, Equatable {
    let vin: String
    let domain: String
}

struct PolestarDataPortalEnvelope<T: Decodable & Sendable>: Decodable, Sendable {
    let data: T?
    let meta: PolestarDataPortalMeta?
}

typealias PolestarDataPortalBatteryDTO = PolestarBatteryDTO
typealias PolestarDataPortalExteriorDTO = PolestarExteriorDTO
typealias PolestarDataPortalHealthDTO = PolestarHealthDTO
typealias PolestarDataPortalAvailabilityDTO = PolestarAvailabilityDTO
typealias PolestarDataPortalOdometerDTO = PolestarOdometerDTO
typealias PolestarDataPortalLocationDTO = PolestarLocationDTO

struct PolestarDataPortalTokenResponse: Codable, Sendable {
    let accessToken: String
    let expiresIn: Int
    let tokenType: String

    private enum CodingKeys: String, CodingKey {
        case accessToken
        case expiresIn
        case tokenType
    }
}

struct PolestarDataPortalAPIError: Codable, Sendable {
    struct ErrorBody: Codable, Sendable {
        let code: String
        let message: String
        let httpStatus: Int?
        let requestId: String?
        let timestamp: String?
    }
    let error: ErrorBody
}

// MARK: - Vehicle Discovery

struct PolestarDataPortalVehiclesDTO: Codable, Sendable {
    let vins: [String]

    init(vins: [String]) {
        self.vins = vins
    }

    init(from decoder: Decoder) throws {
        if let container = try? decoder.singleValueContainer(),
           let stringList = try? container.decode([String].self) {
            self.vins = stringList
            return
        }
        if let keyed = try? decoder.container(keyedBy: DynamicCodingKeys.self) {
            if let dataKey = DynamicCodingKeys(stringValue: "data") {
                if let list = try? keyed.decode([String].self, forKey: dataKey) {
                    self.vins = list
                    return
                }
                if let objList = try? keyed.decode([VINObject].self, forKey: dataKey) {
                    self.vins = objList.map(\.vin)
                    return
                }
                // An explicit `"data": null` is an account with no linked vehicles, not a new shape.
                if (try? keyed.decodeNil(forKey: dataKey)) == true {
                    self.vins = []
                    return
                }
            }
        }
        throw DecodingError.dataCorrupted(DecodingError.Context(
            codingPath: decoder.codingPath,
            debugDescription: "Expected a VIN array, or an envelope whose data is a VIN array or VIN objects"))
    }

    private struct VINObject: Decodable {
        let vin: String
    }

    private struct DynamicCodingKeys: CodingKey {
        var stringValue: String
        init?(stringValue: String) { self.stringValue = stringValue }
        var intValue: Int? { nil }
        init?(intValue: Int) { nil }
    }
}

// MARK: - Telemetry DTOs

struct PolestarAvailabilityDTO: Codable, Sendable, Equatable {
    let vin: String
    let timestamp: PolestarDataPortalTimestamp?
    let availabilityStatus: String?
    let unavailableReason: String?
    let usageMode: String?
    let metaReceivedAt: String?
    let metaEventId: String?
}

struct PolestarDischargeInfoDTO: Codable, Sendable, Equatable {
    let energyAvailable: Double?
    let energyAvailableIncrease: Double?
    let powerLimit: Double?
}

struct PolestarEnergyBreakdownDTO: Codable, Sendable, Equatable {
    let driving: Double?
    let climate: Double?
    let battery: Double?
    let other: Double?
}

struct PolestarPreconditioningDTO: Codable, Sendable, Equatable {
    let preconditioningStatus: String?
    let unavailableReason: String?
    let startedAt: PolestarDataPortalTimestamp?
    let endingAt: PolestarDataPortalTimestamp?
}

struct PolestarBatteryDTO: Codable, Sendable, Equatable {
    let vin: String
    let timestamp: PolestarDataPortalTimestamp?
    let averageEnergyConsumptionKwhPer100Km: Double?
    let averageEnergyConsumptionKwhPer100KmAutomatic: Double?
    let averageEnergyConsumptionKwhPer100KmSinceCharge: Double?
    let batteryChargeLevelPercentage: Double?
    let chargerConnectionStatus: String?
    let chargerPowerStatus: String?
    let chargingCurrentAmps: Double?
    let chargingPowerWatts: Double?
    let chargingStatus: String?
    let chargingStatusV2: String?
    let chargingType: String?
    let chargingVoltageVolts: Double?
    let dischargeInfo: PolestarDischargeInfoDTO?
    let energyConsumptionPercentageManual: PolestarEnergyBreakdownDTO?
    let energyConsumptionPercentageAutomatic: PolestarEnergyBreakdownDTO?
    let energyConsumptionPercentageSinceCharge: PolestarEnergyBreakdownDTO?
    let energyConsumptionWhManual: PolestarEnergyBreakdownDTO?
    let energyConsumptionWhAutomatic: PolestarEnergyBreakdownDTO?
    let energyConsumptionWhSinceCharge: PolestarEnergyBreakdownDTO?
    let estimatedChargingTimeToFullMinutes: Double?
    let estimatedChargingTimeMinutesToTargetDistance: Double?
    let estimatedChargingTimeMinutesToMinimumSoc: Double?
    let estimatedDistanceToEmptyKm: Double?
    let manualPreconditioning: PolestarPreconditioningDTO?
    let totalEnergyConsumptionWh: Double?
    let totalEnergyConsumptionWhAutomatic: Double?
    let totalEnergyConsumptionWhSinceCharge: Double?
    let metaReceivedAt: String?
    let metaEventId: String?
}

struct PolestarExteriorDTO: Codable, Sendable, Equatable {
    let vin: String
    let timestamp: PolestarDataPortalTimestamp?
    let centralLock: String?
    let frontLeftDoor: String?
    let frontRightDoor: String?
    let rearLeftDoor: String?
    let rearRightDoor: String?
    let frontLeftWindow: String?
    let frontRightWindow: String?
    let rearLeftWindow: String?
    let rearRightWindow: String?
    let hood: String?
    let tailgate: String?
    let tankLid: String?
    let sunroof: String?
    let alarm: String?
    let tailgateLock: String?
    let metaReceivedAt: String?
    let metaEventId: String?
}

struct PolestarHealthDTO: Codable, Sendable, Equatable {
    let vin: String
    let timestamp: PolestarDataPortalTimestamp?
    let engineHoursToService: Double?
    let daysToService: Double?
    let distanceToServiceKm: Double?
    let serviceWarning: String?
    let brakeFluidLevelWarning: String?
    let engineCoolantLevelWarning: String?
    let oilLevelWarning: String?
    let washerFluidLevelWarning: String?
    let frontLeftTyrePressureWarning: String?
    let frontRightTyrePressureWarning: String?
    let rearLeftTyrePressureWarning: String?
    let rearRightTyrePressureWarning: String?
    let frontLeftTyrePressureKpa: Double?
    let frontRightTyrePressureKpa: Double?
    let rearLeftTyrePressureKpa: Double?
    let rearRightTyrePressureKpa: Double?
    let frontTyresReferencePressureKpa: Double?
    let rearTyresReferencePressureKpa: Double?
    let lowVoltageBatteryWarning: String?
    let lightWarnings: [String: String]?
    let metaReceivedAt: String?
    let metaEventId: String?
}

// MARK: - Domain Mappers

extension PolestarBatteryDTO {
    func toEnergySnapshot() -> EnergyAndChargingSnapshot {
        let chargeState = ChargingState(apiValue: chargingStatusV2 ?? chargingStatus)
        let conn: ChargerConnection = {
            guard let status = chargerConnectionStatus?.uppercased() else { return .unknown }
            if status.contains("DISCONNECTED") { return .disconnected }
            if status.contains("CONNECTED") { return .connected }
            if status.contains("FAULT") || status.contains("ERROR") { return .fault }
            return .unknown
        }()

        let chgType: ChargingType = {
            guard let t = chargingType?.uppercased() else { return .unknown }
            if t.contains("AC") { return .ac }
            if t.contains("DC") { return .dc }
            if t.contains("WIRELESS") { return .wireless }
            if t.contains("NONE") { return .none }
            return .unknown
        }()

        let powerState: ChargerPowerState = {
            guard let p = chargerPowerStatus?.uppercased() else { return .unknown }
            if p.contains("PROVIDING") { return .providingPower }
            if p.contains("NO_POWER") { return .noPower }
            if p.contains("INITIALIZ") { return .initializing }
            if p.contains("AVAILABLE") { return .available }
            if p.contains("FAULT") { return .fault }
            return .unknown
        }()

        func period(_ whSource: PolestarEnergyBreakdownDTO?, _ pctSource: PolestarEnergyBreakdownDTO?) -> EnergyBreakdownSnapshot? {
            guard whSource != nil || pctSource != nil else { return nil }
            return EnergyBreakdownSnapshot(
                driving: EnergyBreakdownItem(wattHours: whSource?.driving, percentage: pctSource?.driving),
                climate: EnergyBreakdownItem(wattHours: whSource?.climate, percentage: pctSource?.climate),
                battery: EnergyBreakdownItem(wattHours: whSource?.battery, percentage: pctSource?.battery),
                other: EnergyBreakdownItem(wattHours: whSource?.other, percentage: pctSource?.other)
            )
        }
        let periods = EnergyBreakdownByPeriod(
            manualTrip: period(energyConsumptionWhManual, energyConsumptionPercentageManual),
            automaticTrip: period(energyConsumptionWhAutomatic, energyConsumptionPercentageAutomatic),
            sinceCharge: period(energyConsumptionWhSinceCharge, energyConsumptionPercentageSinceCharge)
        )

        let diag = BatteryDiagnostics(
            timeToTargetMinutes: nil,
            timeToMinimumSOCMinutes: estimatedChargingTimeMinutesToMinimumSoc.flatMap { portalRoundedInt($0, range: 0...525_600) },
            // `estimatedChargingTimeMinutesToTargetDistance` is time to the distance goal
            // configured in the car, not to the charge target, so it must not feed the
            // SoC-target fields above.
            timeToTargetDistanceMinutes: estimatedChargingTimeMinutesToTargetDistance.flatMap { portalRoundedInt($0, range: 0...525_600) },
            chargerPowerState: powerState,
            averageConsumption: averageEnergyConsumptionKwhPer100Km,
            averageConsumptionSinceCharge: averageEnergyConsumptionKwhPer100KmSinceCharge,
            averageConsumptionAutomatic: averageEnergyConsumptionKwhPer100KmAutomatic,
            energyUsedSinceChargeWh: totalEnergyConsumptionWhSinceCharge,
            energyUsedManualTripWh: totalEnergyConsumptionWh,
            energyUsedAutomaticTripWh: totalEnergyConsumptionWhAutomatic,
            energyBreakdown: periods.sinceCharge ?? periods.automaticTrip ?? periods.manualTrip,
            energyBreakdownByPeriod: periods.hasData ? periods : nil,
            powerLimitKw: dischargeInfo?.powerLimit,
            energyAvailableKwh: dischargeInfo?.energyAvailable
        )

        return EnergyAndChargingSnapshot(
            batteryPercentage: batteryChargeLevelPercentage.flatMap { (0...100).contains($0) ? $0 : nil },
            rangeKm: estimatedDistanceToEmptyKm.flatMap { portalRoundedInt($0, range: 0...100_000) },
            chargingState: chargeState,
            scheduleOutcome: ChargingScheduleOutcome(apiValue: chargingStatusV2 ?? chargingStatus),
            estimatedTimeToFullMinutes: estimatedChargingTimeToFullMinutes.flatMap { portalRoundedInt($0, range: 0...525_600) },
            powerWatts: chargingPowerWatts.flatMap { portalRoundedInt($0, range: 0...10_000_000) },
            currentAmps: chargingCurrentAmps.flatMap { portalRoundedInt($0, range: 0...10_000) },
            voltageVolts: chargingVoltageVolts.flatMap { portalRoundedInt($0, range: 0...10_000) },
            type: chgType,
            connection: conn,
            diagnostics: diag
        )
    }
}

extension PolestarExteriorDTO {
    func toExteriorSnapshot() -> ExteriorSnapshot {
        var readings: [OpeningReading] = []

        func parseOpening(_ raw: String?) -> OpeningState {
            guard let raw = raw?.uppercased() else { return .unknown }
            // Spec tokens are `OPEN_STATUS_*`, so CLOSED/AJAR must be matched before any
            // "OPEN" check — every value begins with the literal "OPEN_STATUS_".
            if raw.hasSuffix("_CLOSED") || raw == "CLOSED" { return .closed }
            if raw.hasSuffix("_AJAR") || raw == "AJAR" { return .ajar }
            if raw.hasSuffix("_OPEN") || raw == "OPEN" { return .open }
            return .unknown
        }

        func append(_ opening: VehicleOpening, value: String?) {
            let state = parseOpening(value)
            if state != .unknown {
                readings.append(OpeningReading(opening: opening, state: state))
            }
        }

        append(.frontLeftDoor, value: frontLeftDoor)
        append(.frontRightDoor, value: frontRightDoor)
        append(.rearLeftDoor, value: rearLeftDoor)
        append(.rearRightDoor, value: rearRightDoor)
        append(.frontLeftWindow, value: frontLeftWindow)
        append(.frontRightWindow, value: frontRightWindow)
        append(.rearLeftWindow, value: rearLeftWindow)
        append(.rearRightWindow, value: rearRightWindow)
        append(.hood, value: hood)
        append(.tailgate, value: tailgate)
        append(.chargeLid, value: tankLid)
        append(.sunroof, value: sunroof)

        let locked: Bool? = {
            guard let c = centralLock?.uppercased() else { return nil }
            if c.contains("UNLOCKED") { return false }
            if c.contains("LOCKED") { return true }
            return nil
        }()

        let alarm: Bool? = {
            guard let a = self.alarm?.uppercased() else { return nil }
            if a.contains("TRIGGERED") { return true }
            if a.contains("IDLE") || a.contains("UNSPECIFIED") { return false }
            return a.contains("ALARM")
        }()

        let tailgateLocked: Bool? = {
            guard let t = tailgateLock?.uppercased() else { return nil }
            if t.contains("UNLOCKED") { return false }
            if t.contains("LOCKED") { return true }
            return nil
        }()

        return ExteriorSnapshot(
            openings: readings,
            isLocked: locked,
            alarmTriggered: alarm,
            isTailgateLocked: tailgateLocked,
            reportedAt: timestamp?.date
        )
    }
}

extension PolestarHealthDTO {
    func toMaintenanceSnapshot() -> MaintenanceAndHealthSnapshot {
        var warnings: [VehicleWarning] = []
        var reported: [VehicleWarning] = []

        // Every spec warning enum embeds the noun "WARNING" (`SERVICE_WARNING_NO_WARNING`,
        // `LOW_VOLTAGE_BATTERY_WARNING_UNSPECIFIED`…), so "contains WARNING" reads every
        // value as an active warning. Classify on the negative/positive tokens instead;
        // the bare legacy tokens ("NORMAL", "TRUE") are kept for tolerance.
        func isActiveWarningToken(_ raw: String) -> Bool {
            if raw.contains("NO_WARNING") || raw.contains("UNSPECIFIED") || raw == "NORMAL" || raw == "FALSE" {
                return false
            }
            return raw.contains("TOO_LOW") || raw.contains("CRITICALLY_LOW")
                || raw.contains("TIME_FOR_SERVICE") || raw.contains("OVERDUE")
                || raw.contains("FAULT") || raw.contains("FAILURE") || raw.contains("DEFECT")
                || raw == "TRUE" || raw == "LOW_WARNING"
        }

        func checkWarning(_ raw: String?, warning: VehicleWarning) {
            guard let raw = raw?.uppercased() else { return }
            reported.append(warning)
            if isActiveWarningToken(raw) {
                warnings.append(warning)
            }
        }

        checkWarning(serviceWarning, warning: .service)
        checkWarning(brakeFluidLevelWarning, warning: .brakeFluid)
        checkWarning(engineCoolantLevelWarning, warning: .engineCoolant)
        checkWarning(oilLevelWarning, warning: .oil)
        checkWarning(washerFluidLevelWarning, warning: .washerFluid)
        checkWarning(lowVoltageBatteryWarning, warning: .lowVoltageBattery)

        func parseTyrePressure(_ rawWarn: String?, kpa: Double?, refKpa: Double?, pos: TyrePosition) -> TyrePressure {
            let warn: TyrePressureWarning = {
                guard let w = rawWarn?.uppercased() else { return .none }
                if w.contains("VERY_LOW") { return .veryLow }
                if w.contains("LOW") { return .low }
                if w.contains("HIGH") { return .high }
                if w.contains("FAULT") { return .sensorFault }
                return .none
            }()
            return TyrePressure(position: pos, kilopascals: kpa, warning: warn, referenceKilopascals: refKpa)
        }

        let tyres = [
            parseTyrePressure(frontLeftTyrePressureWarning, kpa: frontLeftTyrePressureKpa, refKpa: frontTyresReferencePressureKpa, pos: .frontLeft),
            parseTyrePressure(frontRightTyrePressureWarning, kpa: frontRightTyrePressureKpa, refKpa: frontTyresReferencePressureKpa, pos: .frontRight),
            parseTyrePressure(rearLeftTyrePressureWarning, kpa: rearLeftTyrePressureKpa, refKpa: rearTyresReferencePressureKpa, pos: .rearLeft),
            parseTyrePressure(rearRightTyrePressureWarning, kpa: rearRightTyrePressureKpa, refKpa: rearTyresReferencePressureKpa, pos: .rearRight)
        ]

        if tyres.contains(where: { $0.warning.needsAttention }) {
            warnings.append(.tyrePressure)
        }
        // A health payload without any tyre field says nothing about the tyres; marking them
        // reported would read as an all-clear and close an open tyre-pressure episode.
        let hasTyreWarning = [frontLeftTyrePressureWarning, frontRightTyrePressureWarning,
                              rearLeftTyrePressureWarning, rearRightTyrePressureWarning].contains { $0 != nil }
        let hasTyrePressure = [frontLeftTyrePressureKpa, frontRightTyrePressureKpa,
                               rearLeftTyrePressureKpa, rearRightTyrePressureKpa].contains { $0 != nil }
        if hasTyreWarning || hasTyrePressure {
            reported.append(.tyrePressure)
        }

        var lightFaults: [String] = []
        if let lightWarnings {
            for (lightName, status) in lightWarnings {
                // Spec vocabulary is EXTERIOR_LIGHT_WARNING_{UNSPECIFIED,NO_WARNING,FAILURE};
                // "contains WARNING" would flag every bulb on every payload.
                if isActiveWarningToken(status.uppercased()) {
                    lightFaults.append(lightName)
                }
            }
        }
        if !lightFaults.isEmpty {
            warnings.append(.exteriorLight)
        }
        reported.append(.exteriorLight)

        let details = VehicleHealthDetails(
            tyres: tyres,
            warnings: warnings,
            reportedWarnings: reported,
            lightFailures: lightFaults
        )

        let isServiceWarn = serviceWarning.map { isActiveWarningToken($0.uppercased()) } ?? false

        var fluidWarningNames: [String] = []
        if brakeFluidLevelWarning.map({ isActiveWarningToken($0.uppercased()) }) == true { fluidWarningNames.append("Brake Fluid") }
        if engineCoolantLevelWarning.map({ isActiveWarningToken($0.uppercased()) }) == true { fluidWarningNames.append("Coolant") }
        if oilLevelWarning.map({ isActiveWarningToken($0.uppercased()) }) == true { fluidWarningNames.append("Oil") }
        if washerFluidLevelWarning.map({ isActiveWarningToken($0.uppercased()) }) == true { fluidWarningNames.append("Washer Fluid") }

        let service = ServiceSnapshot(
            daysToService: daysToService.flatMap { portalRoundedInt($0) },
            distanceToServiceKm: distanceToServiceKm.flatMap { portalRoundedInt($0) },
            serviceWarning: isServiceWarn,
            fluidWarnings: fluidWarningNames,
            engineHoursToService: engineHoursToService.flatMap { portalRoundedInt($0) }
        )

        return MaintenanceAndHealthSnapshot(
            details: details,
            service: service
        )
    }
}

// MARK: - Odometer Telemetry

/// `OdometerState`. The portal reports the lifetime odometer in metres plus trip meters
/// in kilometres — there is no separate odometer-in-km field.
struct PolestarOdometerDTO: Codable, Sendable, Equatable {
    let vin: String?
    let timestamp: PolestarDataPortalTimestamp?
    let odometerMeters: Double?
    let tripMeterManualKm: Double?
    let tripMeterAutomaticKm: Double?
    let tripMeterSinceChargeKm: Double?
    let averageSpeedKmPerHour: Double?
    let averageSpeedKmPerHourAutomatic: Double?
    let averageSpeedKmPerHourSinceCharge: Double?
    let metaReceivedAt: String?
    let metaEventId: String?

    var calculatedOdometerKm: Int? {
        odometerMeters.flatMap { portalRoundedInt($0 / 1000.0, range: 0...10_000_000) }
    }

    func toTripComputerSnapshot() -> TripComputerSnapshot {
        TripComputerSnapshot(
            manualTripKm: tripMeterManualKm,
            automaticTripKm: tripMeterAutomaticKm,
            averageSpeedKmH: averageSpeedKmPerHour,
            manualAverageSpeedKmH: averageSpeedKmPerHour.flatMap { portalRoundedInt($0, range: 0...1_000) },
            automaticAverageSpeedKmH: averageSpeedKmPerHourAutomatic.flatMap { portalRoundedInt($0, range: 0...1_000) },
            sinceChargeTripKm: tripMeterSinceChargeKm,
            sinceChargeAverageSpeedKmH: averageSpeedKmPerHourSinceCharge.flatMap { portalRoundedInt($0, range: 0...1_000) }
        )
    }
}

// MARK: - Location Telemetry

/// `TelemetryCoordinate` — the lat/long pair shared by location and charge locations.
struct PolestarTelemetryCoordinateDTO: Codable, Sendable, Equatable {
    let latitude: Double?
    let longitude: Double?
}

/// `LocationState`. The coordinate is nested; altitude (metres) and speed (km/h) are
/// reported as decimal strings.
struct PolestarLocationDTO: Codable, Sendable, Equatable {
    let vin: String?
    let timestamp: PolestarDataPortalTimestamp?
    let coordinate: PolestarTelemetryCoordinateDTO?
    /// Metres above sea level, wire format is a decimal string.
    let altitude: String?
    /// Kilometres per hour, wire format is a decimal string.
    let speed: String?
    /// Degrees from true north.
    let heading: Double?
    let metaReceivedAt: String?
    let metaEventId: String?

    var latitude: Double? { portalValue(coordinate?.latitude, range: -90...90) }
    var longitude: Double? { portalValue(coordinate?.longitude, range: -180...180) }

    func toVehicleLocation() -> VehicleLocation {
        VehicleLocation(
            latitude: latitude,
            longitude: longitude,
            heading: portalValue(heading, range: 0...360),
            speed: portalValue(speed.flatMap { Double($0) }, range: 0...1_000),
            timestamp: timestamp?.date,
            altitudeMeters: portalValue(altitude.flatMap { Double($0) }, range: -1_000...20_000)
        )
    }
}

// MARK: - Parking Climatization Telemetry

/// `ParkingClimatizationState`. Status, ventilation and seat fields are string enums;
/// seat heating runs UNSPECIFIED/OFF/LOW/MEDIUM/HIGH.
struct PolestarParkingClimatizationDTO: Codable, Sendable, Equatable {
    let vin: String?
    let timestamp: PolestarDataPortalTimestamp?
    let runningStatus: String?
    let mainClimateRunningStatus: String?
    /// Deprecated upstream in favour of the `startedAt`/`endingAt` window.
    let runtimeLeftMinutes: Double?
    let errors: [String]?
    let warnings: [String]?
    let ventilation: String?
    let currentCompartmentTemperatureCelsius: Double?
    let requestedCompartmentTemperatureCelsius: Double?
    let requestedFrontLeftSeat: String?
    let requestedFrontRightSeat: String?
    let requestedRearLeftSeat: String?
    let requestedRearRightSeat: String?
    let requestedSteeringWheelHeating: String?
    let startedAt: PolestarDataPortalTimestamp?
    let endingAt: PolestarDataPortalTimestamp?
    let startReason: String?
    let metaReceivedAt: String?
    let metaEventId: String?
}

// MARK: - Pre-Cleaning Telemetry

/// `PreCleaningState`. Measured air quality and PM2.5 are numbers; every cycle marker is
/// a `TelemetryTimestamp`.
struct PolestarPreCleaningDTO: Codable, Sendable, Equatable {
    let vin: String?
    let timestamp: PolestarDataPortalTimestamp?
    let lastCycleCompleted: PolestarDataPortalTimestamp?
    let measurementDate: PolestarDataPortalTimestamp?
    let startedAt: PolestarDataPortalTimestamp?
    let endingAt: PolestarDataPortalTimestamp?
    let runningStatus: String?
    let startReason: String?
    let lastCycleValid: Bool?
    let measuredAirQualityIndex: Double?
    let measuredParticulateMatter25: Double?
    let runtimeLeftMinutes: Double?
    let error: String?
    let metaReceivedAt: String?
    let metaEventId: String?
    /// JSON keys the payload carried beyond the fields this build decodes, captured raw
    /// (see the `Decodable` extension below) so a new backend field stays visible instead
    /// of being dropped at decode. `nil` when the payload held nothing extra.
    var unknownFields: [VehicleRawPortalField]? = nil
}

extension PolestarPreCleaningDTO {
    private enum CodingKeys: String, CodingKey {
        case vin, timestamp, lastCycleCompleted, measurementDate, startedAt, endingAt
        case runningStatus, startReason, lastCycleValid
        case measuredAirQualityIndex, measuredParticulateMatter25, runtimeLeftMinutes
        case error, metaReceivedAt, metaEventId, unknownFields
    }

    private struct DynamicCodingKeys: CodingKey {
        var stringValue: String
        init?(stringValue: String) { self.stringValue = stringValue }
        var intValue: Int? { nil }
        init?(intValue: Int) { nil }
    }

    /// A JSON value of any shape, decoded only to render an unknown portal key faithfully:
    /// scalars verbatim, objects and arrays as compact JSON text.
    private enum RawJSONValue: Decodable {
        case string(String)
        case bool(Bool)
        case number(Double)
        case object([String: RawJSONValue])
        case array([RawJSONValue])

        init(from decoder: Decoder) throws {
            let c = try decoder.singleValueContainer()
            if let text = try? c.decode(String.self) { self = .string(text); return }
            if let flag = try? c.decode(Bool.self) { self = .bool(flag); return }
            if let value = try? c.decode(Double.self) { self = .number(value); return }
            if let pairs = try? c.decode([String: RawJSONValue].self) { self = .object(pairs); return }
            if let items = try? c.decode([RawJSONValue].self) { self = .array(items); return }
            throw DecodingError.typeMismatch(
                RawJSONValue.self,
                .init(codingPath: decoder.codingPath, debugDescription: "Value is null or of an unsupported shape")
            )
        }

        var rawText: String {
            switch self {
            case .string(let text): return text
            case .bool(let flag): return flag ? "true" : "false"
            case .number(let value):
                return value == value.rounded() && abs(value) < 1e15
                    ? String(format: "%.0f", value) : String(value)
            case .object(let pairs):
                return "{" + pairs.keys.sorted().map {
                    "\"\($0)\": \(pairs[$0]?.rawText ?? "null")"
                }.joined(separator: ", ") + "}"
            case .array(let items):
                return "[" + items.map(\.rawText).joined(separator: ", ") + "]"
            }
        }
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        vin = try c.decodeIfPresent(String.self, forKey: .vin)
        timestamp = try c.decodeIfPresent(PolestarDataPortalTimestamp.self, forKey: .timestamp)
        lastCycleCompleted = try c.decodeIfPresent(PolestarDataPortalTimestamp.self, forKey: .lastCycleCompleted)
        measurementDate = try c.decodeIfPresent(PolestarDataPortalTimestamp.self, forKey: .measurementDate)
        startedAt = try c.decodeIfPresent(PolestarDataPortalTimestamp.self, forKey: .startedAt)
        endingAt = try c.decodeIfPresent(PolestarDataPortalTimestamp.self, forKey: .endingAt)
        runningStatus = try c.decodeIfPresent(String.self, forKey: .runningStatus)
        startReason = try c.decodeIfPresent(String.self, forKey: .startReason)
        lastCycleValid = try c.decodeIfPresent(Bool.self, forKey: .lastCycleValid)
        measuredAirQualityIndex = try c.decodeIfPresent(Double.self, forKey: .measuredAirQualityIndex)
        measuredParticulateMatter25 = try c.decodeIfPresent(Double.self, forKey: .measuredParticulateMatter25)
        runtimeLeftMinutes = try c.decodeIfPresent(Double.self, forKey: .runtimeLeftMinutes)
        error = try c.decodeIfPresent(String.self, forKey: .error)
        metaReceivedAt = try c.decodeIfPresent(String.self, forKey: .metaReceivedAt)
        metaEventId = try c.decodeIfPresent(String.self, forKey: .metaEventId)
        // A DTO re-decoded from an encoded DTO keeps its captured fields; a wire payload
        // never carries the synthetic key.
        unknownFields = try c.decodeIfPresent([VehicleRawPortalField].self, forKey: .unknownFields)
        // Wire keys outside the decoded set stay visible as raw data. A null value carries
        // no report, so it is skipped rather than shown as an empty field.
        let dynamic = try decoder.container(keyedBy: DynamicCodingKeys.self)
        let known: Set<String> = [
            "vin", "timestamp", "lastCycleCompleted", "measurementDate", "startedAt",
            "endingAt", "runningStatus", "startReason", "lastCycleValid",
            "measuredAirQualityIndex", "measuredParticulateMatter25", "runtimeLeftMinutes",
            "error", "metaReceivedAt", "metaEventId", "unknownFields"
        ]
        var captured: [VehicleRawPortalField] = []
        for key in dynamic.allKeys where !known.contains(key.stringValue) {
            guard let value = try? dynamic.decode(RawJSONValue.self, forKey: key) else { continue }
            captured.append(VehicleRawPortalField(key: key.stringValue, value: value.rawText))
        }
        if !captured.isEmpty { unknownFields = captured }
    }
}

// MARK: - Charging Control DTOs

/// `TargetSocValue`.
struct PolestarTargetSocValueDTO: Codable, Sendable, Equatable {
    let batteryChargeTargetLevel: Double?
    let timestamp: PolestarDataPortalTimestamp?
    let chargeTargetLevelSettingType: String?
    let updatedAt: String?
    let source: String?
    let id: String?
}

/// `TargetSocState`.
struct PolestarTargetSocDTO: Codable, Sendable, Equatable {
    let vin: String?
    let id: String?
    let updatedAt: String?
    let timestamp: PolestarDataPortalTimestamp?
    let targetSoc: PolestarTargetSocValueDTO?
    let pendingTargetSoc: PolestarTargetSocValueDTO?
    let metaReceivedAt: String?
    let metaEventId: String?

    /// Current charge target percentage, from `targetSoc.batteryChargeTargetLevel`.
    var targetSocPercentage: Int? {
        targetSoc?.batteryChargeTargetLevel.flatMap { portalRoundedInt($0, range: 0...100) }
    }

    /// The car's own mode for that target, from `targetSoc.chargeTargetLevelSettingType`
    /// (DAILY / LONG_TRIP / CUSTOM). Nil when the portal sent nothing or a token outside
    /// that vocabulary; never guessed.
    var chargeTargetLevelSettingMode: ChargeTargetSettingMode? {
        ChargeTargetSettingMode(wireToken: targetSoc?.chargeTargetLevelSettingType)
    }
}

/// `AmpLimitValue`.
struct PolestarAmpLimitValueDTO: Codable, Sendable, Equatable {
    let ampLimit: Double?
    let updatedAt: String?
    let updatedAtTimestamp: PolestarDataPortalTimestamp?
    let source: String?
    let id: String?
}

/// `AmpLimitState`. The spec carries a single amperage value per entry — no
/// minimum/maximum bounds.
struct PolestarAmpLimitDTO: Codable, Sendable, Equatable {
    let vin: String?
    let id: String?
    let updatedAt: String?
    let updatedAtTimestamp: PolestarDataPortalTimestamp?
    /// Nested `AmpLimitState.ampLimit` per the spec.
    let syncedAmpLimit: PolestarAmpLimitValueDTO?
    let pendingAmpLimit: PolestarAmpLimitValueDTO?
    let metaReceivedAt: String?
    let metaEventId: String?

    /// Current amperage limit, from the nested `ampLimit.ampLimit` value.
    var ampLimit: Int? {
        syncedAmpLimit?.ampLimit.flatMap { portalRoundedInt($0, range: 0...1000) }
    }

    private enum CodingKeys: String, CodingKey {
        case vin, id, updatedAt, updatedAtTimestamp
        case syncedAmpLimit = "ampLimit"
        case pendingAmpLimit, metaReceivedAt, metaEventId
    }
}

/// `SyncStatus` — acknowledges whether the vehicle has processed a setting.
struct PolestarSyncStatusDTO: Codable, Sendable, Equatable {
    let value: String?
    let message: String?
}

/// `SettingsMetadata` — common metadata on configurable settings.
struct PolestarSettingsMetadataDTO: Codable, Sendable, Equatable {
    let id: String?
    let updatedAt: String?
    let updatedAtTimestamp: PolestarDataPortalTimestamp?
    let source: String?
    let syncStatus: PolestarSyncStatusDTO?
    let sourceUpdatedAt: String?
    let sourceUpdatedAtTimestamp: PolestarDataPortalTimestamp?

    static let empty = PolestarSettingsMetadataDTO(
        id: nil, updatedAt: nil, updatedAtTimestamp: nil, source: nil, syncStatus: nil,
        sourceUpdatedAt: nil, sourceUpdatedAtTimestamp: nil
    )
}

/// `TimeZone` — offset from UTC for daily times.
struct PolestarTimeZoneDTO: Codable, Sendable, Equatable {
    let offsetMinutes: Double?
}

/// `DailyTime` — a wall-clock hour/minute pair shared by every timer shape.
struct PolestarDailyTimeDTO: Codable, Sendable, Equatable {
    let hour: Double?
    let minute: Double?
    let timeZone: PolestarTimeZoneDTO?

    /// The portal leaves zero-valued fields out, so 07:00 arrives as `{"hour": 7}` and
    /// midnight as a bare time zone. An object with nothing in it carries no time.
    private var carriesTime: Bool { hour != nil || minute != nil || timeZone != nil }

    var hourComponent: Int? {
        guard let hour else { return carriesTime ? 0 : nil }
        return portalRoundedInt(hour, range: 0...23)
    }

    var minuteComponent: Int? {
        guard let minute else { return carriesTime ? 0 : nil }
        return portalRoundedInt(minute, range: 0...59)
    }

    /// Minutes to add to the wire wall-clock to read it in `timeZone`. An explicit
    /// `timeZone.offsetMinutes` wins: live timers carry `utc0: true` beside the car's own
    /// offset, and their hours are already in that offset. `utc0` decides only when there is
    /// no offset. With neither, the time is local to the car and is not converted.
    func deviceShiftMinutes(isUtc0: Bool, timeZone: TimeZone = .current, now: Date = Date()) -> Int? {
        let deviceOffset = timeZone.secondsFromGMT(for: now) / 60
        if let wireOffset = self.timeZone?.offsetMinutes.flatMap({ portalRoundedInt($0, range: -840...840) }) {
            return deviceOffset - wireOffset
        }
        return isUtc0 ? deviceOffset : nil
    }

    private func normalizedWallMinutes(_ raw: Int) -> Int {
        var total = raw % 1440
        if total < 0 { total += 1440 }
        return total
    }

    func localHour(isUtc0: Bool, timeZone: TimeZone = .current, now: Date = Date()) -> Int? {
        guard let h = hourComponent else { return nil }
        guard let m = minuteComponent, let shift = deviceShiftMinutes(isUtc0: isUtc0, timeZone: timeZone, now: now) else { return h }
        return normalizedWallMinutes(h * 60 + m + shift) / 60
    }

    func localMinute(isUtc0: Bool, timeZone: TimeZone = .current, now: Date = Date()) -> Int? {
        guard let m = minuteComponent else { return nil }
        guard let h = hourComponent, let shift = deviceShiftMinutes(isUtc0: isUtc0, timeZone: timeZone, now: now) else { return m }
        return normalizedWallMinutes(h * 60 + m + shift) % 60
    }
}

/// `ChargeLocationTimer` — a charging schedule window specific to one charge location.
struct PolestarChargeLocationTimerDTO: Codable, Sendable, Equatable {
    let id: String?
    let activated: Bool?
    let start: PolestarDailyTimeDTO?
    let stop: PolestarDailyTimeDTO?
    let activeDays: [String]?

    func toVehicleSchedule(index: Int = 0, isUtc0: Bool = false, timeZone: TimeZone = .current, now: Date = Date()) -> VehicleSchedule {
        VehicleSchedule(
            backendID: id,
            index: index,
            kind: .locationCharging,
            startHour: start?.localHour(isUtc0: isUtc0, timeZone: timeZone, now: now),
            startMinute: start?.localMinute(isUtc0: isUtc0, timeZone: timeZone, now: now),
            endHour: stop?.localHour(isUtc0: isUtc0, timeZone: timeZone, now: now),
            endMinute: stop?.localMinute(isUtc0: isUtc0, timeZone: timeZone, now: now),
            weekdays: activeDays?.compactMap { parsePortalWeekday($0) } ?? [],
            isActive: activated ?? false
        )
    }
}

/// `DepartureTime` — a departure preconditioning schedule specific to one charge location.
struct PolestarChargeLocationDepartureDTO: Codable, Sendable, Equatable {
    let id: String?
    let activated: Bool?
    let departureTime: PolestarDailyTimeDTO?
    let activeDays: [String]?

    func toVehicleSchedule(index: Int = 0, isUtc0: Bool = false, timeZone: TimeZone = .current, now: Date = Date()) -> VehicleSchedule {
        VehicleSchedule(
            backendID: id,
            index: index,
            kind: .climate,
            startHour: departureTime?.localHour(isUtc0: isUtc0, timeZone: timeZone, now: now),
            startMinute: departureTime?.localMinute(isUtc0: isUtc0, timeZone: timeZone, now: now),
            endHour: nil,
            endMinute: nil,
            weekdays: activeDays?.compactMap { parsePortalWeekday($0) } ?? [],
            isActive: activated ?? false
        )
    }
}

/// `ChargeLocation`.
struct PolestarChargeLocationItemDTO: Codable, Sendable, Equatable {
    let locationId: String?
    let locationAlias: String?
    let coordinate: PolestarTelemetryCoordinateDTO?
    let ampLimit: Double?
    let minimumSoc: Double?
    let isOptimizedChargingEnabled: Bool?
    let isBidirectionalChargingEnabled: Bool?
    let availableOptimizedCharging: String?
    let locationType: String?
    let chargeTimers: [PolestarChargeLocationTimerDTO]?
    let departureTimes: [PolestarChargeLocationDepartureDTO]?
    let metadata: PolestarSettingsMetadataDTO?
}

/// `ChargeLocationsState`.
struct PolestarChargeLocationsDTO: Codable, Sendable, Equatable {
    let vin: String?
    let id: String?
    let chargeLocations: [PolestarChargeLocationItemDTO]?
    let pendingChargeLocations: [PolestarChargeLocationItemDTO]?
    let pendingDeleteChargeLocations: [PolestarChargeLocationItemDTO]?
    /// True when the vehicle reports its timer times in UTC rather than local time.
    let utc0: Bool?
    let metaReceivedAt: String?
    let metaEventId: String?

    func toChargeLocations(timeZone: TimeZone = .current, now: Date = Date()) -> [ChargeLocationSnapshot] {
        let isUtc = utc0 ?? false
        return chargeLocations?.enumerated().map { index, item in item.toChargeLocationSnapshot(isUtc0: isUtc, timeZone: timeZone, now: now, fallbackID: "portal-location-\(index)") } ?? []
    }
}

/// `GlobalChargeTimerValue` — one daily charging window; the spec has no weekday list here.
struct PolestarGlobalChargeTimerValueDTO: Codable, Sendable, Equatable {
    let start: PolestarDailyTimeDTO?
    let stop: PolestarDailyTimeDTO?
    let activated: Bool?
    let metadata: PolestarSettingsMetadataDTO?

    /// With nothing queued the portal still sends the pending timer, holding only empty metadata.
    var isPlaceholder: Bool {
        start == nil && stop == nil && activated == nil
            && (metadata == nil || metadata == PolestarSettingsMetadataDTO.empty)
    }
}

/// `GlobalChargeTimerState` — a single synced window plus its pending counterpart.
struct PolestarGlobalChargeTimerDTO: Codable, Sendable, Equatable {
    let vin: String?
    let id: String?
    let globalChargeTimer: PolestarGlobalChargeTimerValueDTO?
    let pendingGlobalChargeTimer: PolestarGlobalChargeTimerValueDTO?
    /// True when the vehicle reports its timer times in UTC rather than local time.
    let utc0: Bool?
    let metaReceivedAt: String?
    let metaEventId: String?

    func toSchedules(timeZone: TimeZone = .current, now: Date = Date()) -> [VehicleSchedule] {
        guard let timer = globalChargeTimer else { return [] }
        let isUtc = utc0 ?? false
        return [VehicleSchedule(
            backendID: id,
            index: 0,
            kind: .globalCharging,
            startHour: timer.start?.localHour(isUtc0: isUtc, timeZone: timeZone, now: now),
            startMinute: timer.start?.localMinute(isUtc0: isUtc, timeZone: timeZone, now: now),
            endHour: timer.stop?.localHour(isUtc0: isUtc, timeZone: timeZone, now: now),
            endMinute: timer.stop?.localMinute(isUtc0: isUtc, timeZone: timeZone, now: now),
            weekdays: [],
            isActive: timer.activated ?? false,
            syncStatus: timer.metadata?.syncStatus?.value
        )]
    }
}

/// `OverrideChargeTimerValue` — the charge-now override switch with its sync bookkeeping.
struct PolestarOverrideChargeTimerValueDTO: Codable, Sendable, Equatable {
    /// True while the charge timer is overridden, i.e. charge now is on.
    let override: Bool?
    let updatedAt: String?
    let updatedAtTimestamp: PolestarDataPortalTimestamp?
}

/// `ChargeNowState`. The override-charge-timer resource shares this shape.
struct PolestarChargeNowDTO: Codable, Sendable, Equatable {
    let vin: String?
    let id: String?
    let syncedOverrideChargeTimer: PolestarOverrideChargeTimerValueDTO?
    let pendingOverrideChargeTimer: PolestarOverrideChargeTimerValueDTO?
    let metaReceivedAt: String?
    let metaEventId: String?
}

/// `StartDate` — the first day a one-shot climate timer applies.
struct PolestarTimerStartDateDTO: Codable, Sendable, Equatable {
    let year: Double?
    let month: Double?
    let day: Double?
}

/// `ParkingClimateTimer`. `readyAt` is a `DailyTime`: the cabin must be ready by that
/// wall-clock time, and the vehicle back-computes its own start.
struct PolestarParkingClimateTimerItemDTO: Codable, Sendable, Equatable {
    let timerId: String?
    let index: Double?
    let readyAt: PolestarDailyTimeDTO?
    let activated: Bool?
    /// True when the timer repeats weekly on the listed weekdays.
    let repeats: Bool?
    let weekdays: [String]?
    let startDate: PolestarTimerStartDateDTO?
    let metadata: PolestarSettingsMetadataDTO?

    private enum CodingKeys: String, CodingKey {
        case timerId, index, readyAt, activated
        case repeats = "repeat"
        case weekdays, startDate, metadata
    }

    /// Combines the one-shot `startDate` with the ready-at time into a concrete instant.
    /// UTC timer forms get the same hour shift `localHour(isUtc0:)` applies, including the
    /// day wrap when that shift crosses midnight.
    func oneShotDate(isUtc0: Bool, timeZone: TimeZone = .current, now: Date = Date()) -> Date? {
        guard let start = startDate,
              let year = start.year.flatMap({ portalRoundedInt($0, range: 1...9999) }),
              let month = start.month.flatMap({ portalRoundedInt($0, range: 1...12) }),
              let day = start.day.flatMap({ portalRoundedInt($0, range: 1...31) }) else { return nil }

        var components = DateComponents()
        components.year = year
        components.month = month
        components.day = day

        // The ready-at time decides the calendar date, so the same offset shift the hour
        // display applies decides the day here too — including a wrap across midnight.
        if let h = readyAt?.hourComponent, let m = readyAt?.minuteComponent,
           let shift = readyAt?.deviceShiftMinutes(isUtc0: isUtc0, timeZone: timeZone, now: now) {
            let total = h * 60 + m + shift
            let dayShift = total >= 0 ? total / 1440 : -((-total + 1439) / 1440)
            components.day = day + dayShift
        }

        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        return calendar.date(from: components)
    }

    func toVehicleSchedule(index fallbackIndex: Int = 0, isUtc0: Bool = false, timeZone: TimeZone = .current, now: Date = Date()) -> VehicleSchedule {
        VehicleSchedule(
            backendID: timerId,
            index: index.flatMap { portalRoundedInt($0) } ?? fallbackIndex,
            kind: .climate,
            startHour: readyAt?.localHour(isUtc0: isUtc0, timeZone: timeZone, now: now),
            startMinute: readyAt?.localMinute(isUtc0: isUtc0, timeZone: timeZone, now: now),
            endHour: nil,
            endMinute: nil,
            weekdays: weekdays?.compactMap { parsePortalWeekday($0) } ?? [],
            isActive: activated ?? false,
            // `startDate` only rides along on non-repeating timers; without it the date
            // was silently dropped and a one-shot read as a weekly repeat.
            oneShotDate: repeats != true ? oneShotDate(isUtc0: isUtc0, timeZone: timeZone, now: now) : nil,
            syncStatus: metadata?.syncStatus?.value
        )
    }
}

/// `SeatHeatingIntensity` — preset heating intensity for climate timer preconditioning.
struct PolestarSeatHeatingIntensityDTO: Codable, Sendable, Equatable {
    let frontRowLeftSeat: String?
    let frontRowRightSeat: String?
    let rearRowLeftSeat: String?
    let rearRowRightSeat: String?
}

/// `TimerSettings` — preset comfort settings applied when climate timers trigger.
struct PolestarTimerSettingsDTO: Codable, Sendable, Equatable {
    let seatHeatingIntensity: PolestarSeatHeatingIntensityDTO?
    let steeringWheelHeatingIntensity: String?
    let requestedCompartmentTemperatureCelsius: Double?
    let isCompartmentTemperatureRequested: Bool?
    let batteryPreconditioning: String?

    static let empty = PolestarTimerSettingsDTO(
        seatHeatingIntensity: nil, steeringWheelHeatingIntensity: nil,
        requestedCompartmentTemperatureCelsius: nil, isCompartmentTemperatureRequested: nil,
        batteryPreconditioning: nil
    )
}

/// `ParkingClimateTimerState`.
struct PolestarParkingClimateTimerDTO: Codable, Sendable, Equatable {
    let vin: String?
    let id: String?
    let updatedAt: String?
    let updatedAtTimestamp: PolestarDataPortalTimestamp?
    let parkingClimateTimers: [PolestarParkingClimateTimerItemDTO]?
    let pendingParkingClimateTimers: [PolestarParkingClimateTimerItemDTO]?
    let pendingDeleteParkingClimateTimers: [PolestarParkingClimateTimerItemDTO]?
    let timerSettings: PolestarTimerSettingsDTO?
    let pendingTimerSettings: PolestarTimerSettingsDTO?
    /// True when the vehicle reports its timer times in UTC rather than local time.
    let utc0: Bool?
    let metaReceivedAt: String?
    let metaEventId: String?

    func toClimateSchedules(timeZone: TimeZone = .current, now: Date = Date()) -> [VehicleSchedule] {
        let isUtc = utc0 ?? false
        return parkingClimateTimers?.enumerated().map { idx, timer in
            timer.toVehicleSchedule(index: idx, isUtc0: isUtc, timeZone: timeZone, now: now)
        } ?? []
    }
}

// MARK: - Climatization, Pre-Cleaning & Charging Domain Mappers

extension PolestarParkingClimatizationDTO {
    /// HEATING_INTENSITY_OFF → 0 … HEATING_INTENSITY_HIGH → 3. Also supports I_LEVEL* from TimerSettings.
    /// UNSPECIFIED and absent both map to nil so "the car did not say" stays distinguishable from "off".
    private func seatHeatLevel(_ raw: String?) -> Int? {
        switch raw?.uppercased() {
        case "HEATING_INTENSITY_OFF", "I_OFF", "OFF": return 0
        case "HEATING_INTENSITY_LOW", "I_LEVEL1", "LEVEL_1", "LOW": return 1
        case "HEATING_INTENSITY_MEDIUM", "I_LEVEL2", "LEVEL_2", "MEDIUM": return 2
        case "HEATING_INTENSITY_HIGH", "I_LEVEL3", "LEVEL_3", "HIGH": return 3
        default: return nil
        }
    }

    func toVehicleClimateStatus(now: Date = Date()) -> VehicleClimateStatus {
        // PENDING is the car's own word for a start it accepted before the HVAC ramps. The
        // Polestar ID path reports that moment as `starting`; reading it as idle made the
        // climate card drop back to Idle between the press and the first warm air.
        let activity: ClimateActivity
        switch runningStatus {
        case "RUNNING_STATUS_ON": activity = .active
        case "RUNNING_STATUS_PENDING": activity = .starting
        default: activity = .idle
        }
        // runtimeLeftMinutes is deprecated upstream; when absent, derive the remainder
        // from the session window instead.
        let remaining: Int? = {
            if let minutes = runtimeLeftMinutes { return portalRoundedInt(minutes, range: 0...525_600) }
            guard let ends = endingAt?.date else { return nil }
            let diff = ends.timeIntervalSince(now)
            return diff > 0 ? max(1, portalRoundedInt(diff / 60, range: 0...525_600) ?? 1) : 0
        }()
        // `errors` and `warnings` are two severity lists over the same token vocabulary;
        // both belong on screen, so they merge into one deduped list.
        var climateErrors: [String] = []
        for token in (errors ?? []) + (warnings ?? []) where !climateErrors.contains(token) {
            climateErrors.append(token)
        }
        return VehicleClimateStatus(
            activity: activity,
            timeRemainingMinutes: remaining,
            timerTriggered: startReason == "START_REASON_TIMER",
            interiorTemperatureCelsius: portalValue(currentCompartmentTemperatureCelsius, range: -80...100),
            requestedTemperatureCelsius: portalValue(requestedCompartmentTemperatureCelsius, range: -40...60),
            driverSeatHeatingLevel: seatHeatLevel(requestedFrontLeftSeat),
            passengerSeatHeatingLevel: seatHeatLevel(requestedFrontRightSeat),
            steeringWheelHeatingLevel: seatHeatLevel(requestedSteeringWheelHeating),
            rearLeftSeatHeatingLevel: seatHeatLevel(requestedRearLeftSeat),
            rearRightSeatHeatingLevel: seatHeatLevel(requestedRearRightSeat),
            ventilation: ventilation,
            mainClimateRunningStatus: mainClimateRunningStatus,
            // Only the car's own climate window. Battery preconditioning has a window of its
            // own and reaches the charging card through the battery diagnostics instead.
            sessionStartedAt: startedAt?.date,
            sessionEndsAt: endingAt?.date,
            errors: climateErrors.isEmpty ? nil : climateErrors,
            startReason: VehicleStartReason(wireToken: startReason)
        )
    }
}

extension PolestarPreCleaningDTO {
    func toVehicleAirQuality() -> VehicleAirQuality {
        let state: AirCleaningState = {
            switch runningStatus {
            case "RUNNING_STATUS_ON": return .on
            case "RUNNING_STATUS_OFF": return .off
            case "RUNNING_STATUS_PENDING": return .pending
            default: return .unknown
            }
        }()
        // A failed cycle reports zero for what it never measured, which would read as perfect air.
        func measured(_ value: Double?) -> Int? {
            if lastCycleValid == false, value == 0 { return nil }
            return value.flatMap { portalRoundedInt($0) }
        }
        return VehicleAirQuality(
            cleaningState: state,
            airQualityIndex: measured(measuredAirQualityIndex),
            particulateMatter25: measured(measuredParticulateMatter25),
            runtimeRemainingMinutes: runtimeLeftMinutes.flatMap { portalRoundedInt($0, range: 0...525_600) },
            reportedAt: timestamp?.date,
            startedAt: startedAt?.date,
            endingAt: endingAt?.date,
            startReason: cleaningStartReason,
            lastCycleValid: lastCycleValid,
            errorKind: cleaningErrorKind,
            measuredAt: measurementDate?.date,
            lastCycleCompleted: lastCycleCompleted?.date,
            unknownPortalFields: unknownFields
        )
    }

    private var cleaningStartReason: VehicleStartReason? {
        VehicleStartReason(wireToken: startReason)
    }

    private var cleaningErrorKind: AirCleaningError? {
        switch error {
        case nil, "ERROR_TYPE_UNSPECIFIED": return nil
        case "ERROR_TYPE_NO_START_NEEDED": return AirCleaningError.none
        case "ERROR_TYPE_INTERRUPTED": return .interrupted
        case "ERROR_TYPE_BATTERY_LOW": return .lowBattery
        case "ERROR_TYPE_NOT_CONNECTED_TO_POWER": return .notConnectedToPower
        case "ERROR_TYPE_SERVICE_REQUIRED": return .serviceRequired
        default: return .generic
        }
    }
}

extension PolestarChargeLocationItemDTO {
    /// `availableOptimizedCharging` as the snapshot's mode code: 0 unavailable,
    /// 1 intelligent timer, 2 price-optimised.
    private var optimisedChargingMode: Int {
        switch availableOptimizedCharging {
        case "INTELLIGENT_TIMER": return 1
        case "PRICED_OPTIMIZED_CHARGING": return 2
        default: return 0
        }
    }

    /// `LOCATION_TYPE_*` as the snapshot kind: 1 recent, 2 saved, 3 saved third-party.
    /// Unspecified rows default to saved so they stay in the saved-locations bucket.
    private var locationKind: Int {
        switch locationType {
        case "LOCATION_TYPE_RECENT": return 1
        case "LOCATION_TYPE_SAVED_3RD_PARTY": return 3
        case "LOCATION_TYPE_SAVED": return 2
        default: return 2
        }
    }

    func toChargeLocationSnapshot(isUtc0: Bool = false, timeZone: TimeZone = .current, now: Date = Date(), fallbackID: String = "portal-location") -> ChargeLocationSnapshot {
        ChargeLocationSnapshot(
            id: locationId ?? fallbackID,
            alias: locationAlias ?? "Charge Location",
            latitude: coordinate?.latitude,
            longitude: coordinate?.longitude,
            ampLimit: ampLimit.flatMap { portalRoundedInt($0) } ?? 0,
            minimumSoc: minimumSoc.flatMap { portalRoundedInt($0) } ?? 0,
            optimisedChargingEnabled: isOptimizedChargingEnabled ?? false,
            optimisedChargingMode: optimisedChargingMode,
            kind: locationKind,
            isBidirectionalChargingEnabled: isBidirectionalChargingEnabled,
            availableOptimizedCharging: availableOptimizedCharging,
            departureTimes: departureTimes?.enumerated().map { idx, d in d.toVehicleSchedule(index: idx, isUtc0: isUtc0, timeZone: timeZone, now: now) } ?? [],
            chargeTimers: chargeTimers?.enumerated().map { idx, t in t.toVehicleSchedule(index: idx, isUtc0: isUtc0, timeZone: timeZone, now: now) } ?? []
        )
    }
}

private func parsePortalWeekday(_ raw: String) -> VehicleWeekday? {
    switch raw.uppercased() {
    case "MONDAY", "MON": return .monday
    case "TUESDAY", "TUE": return .tuesday
    case "WEDNESDAY", "WED": return .wednesday
    case "THURSDAY", "THU": return .thursday
    case "FRIDAY", "FRI": return .friday
    case "SATURDAY", "SAT": return .saturday
    case "SUNDAY", "SUN": return .sunday
    default: return nil
    }
}
