import Foundation
@testable import HisingenSupport

enum ClimateActivity: String, Codable, Sendable {
    case unknown
    case idle
    case active
    case starting
    case heating
    case cooling
    case ventilating

    /// The backend keeps a session in `STARTING` from command acceptance until the HVAC
    /// actually ramps, which can outlast the optimistic-command overlay. Every surface that
    /// decides "a session is running" (button verb, fan animation, menu-bar icon, refresh
    /// cadence) must treat it as running or the UI visibly reverts to idle mid-session.
    var isActiveSession: Bool {
        switch self {
        case .active, .starting, .heating, .cooling, .ventilating: return true
        case .unknown, .idle: return false
        }
    }

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .idle: return L10n.text("Idle")
        case .active: return L10n.text("Active")
        case .starting: return L10n.text("Starting")
        case .heating: return L10n.text("Heating")
        case .cooling: return L10n.text("Cooling")
        case .ventilating: return L10n.text("Ventilating")
        }
    }
}

/// `Ventilation` mode of a climate session (`VENTILATION_*` wire tokens).
enum ClimateVentilation: Equatable, Sendable {
    case cooling
    case heating
    case neutral
    case unspecified

    init?(wireToken: String?) {
        switch wireToken {
        case "VENTILATION_COOLING": self = .cooling
        case "VENTILATION_HEATING": self = .heating
        case "VENTILATION_NEUTRAL": self = .neutral
        case "VENTILATION_UNSPECIFIED": self = .unspecified
        default: return nil
        }
    }

    /// nil for `unspecified`, which hides the row.
    var displayName: String? {
        switch self {
        case .cooling: return L10n.text("Cooling")
        case .heating: return L10n.text("Heating")
        case .neutral: return L10n.text("Neutral")
        case .unspecified: return nil
        }
    }
}

struct VehicleClimateStatus: Codable, Equatable, Sendable {
    let activity: ClimateActivity
    let timeRemainingMinutes: Int?
    let timerTriggered: Bool
    let interiorTemperatureCelsius: Double?
    let requestedTemperatureCelsius: Double?
    let driverSeatHeatingLevel: Int?
    let passengerSeatHeatingLevel: Int?
    let steeringWheelHeatingLevel: Int?
    var rearLeftSeatHeatingLevel: Int? = nil
    var rearRightSeatHeatingLevel: Int? = nil
    var ventilation: String? = nil
    var mainClimateRunningStatus: String? = nil
    /// When the current or last climate session started (wire field 14). `nil` when the
    /// backend omits it or in snapshots persisted before this field existed.
    var sessionStartedAt: Date? = nil
    /// When the running session ends (wire field 16). Verified live to equal the report
    /// time plus the remaining minutes.
    var sessionEndsAt: Date? = nil
    /// Undecoded climate wire fields (4, 5, 6, 9, 13 on the digital-twin shape), captured
    /// raw so their accumulated values can be classified later. `nil` in snapshots
    /// persisted before retention existed.
    var unknownWireFields: [VehicleRawWireField]? = nil
    /// Raw `ERROR_TYPE_*` / warning tokens the climate system reported for the current
    /// session, kept verbatim for display and support exports. `nil` in snapshots persisted
    /// before capture existed, and when the backend sent neither list.
    var errors: [String]? = nil
    /// Warning tokens from the digital-twin `WarningType` list (wire field 5): `BATTERY_LOW`
    /// and `RUN_TIME_NEARING_LIMIT`. `nil` when none were sent and in older snapshots.
    var climateWarnings: [String]? = nil
    /// Who started the session (portal `ParkingClimatizationState.startReason`). `nil`
    /// when absent, unspecified, or in snapshots persisted before this field existed; the
    /// gRPC surface keeps reporting through `timerTriggered`.
    var startReason: VehicleStartReason? = nil

    var ventilationMode: ClimateVentilation? { ClimateVentilation(wireToken: ventilation) }

    /// `Ventilation` mode for the running session from the spec vocabulary. Unspecified and
    /// absent hide; a token outside the known set renders cleaned-up rather than guessed.
    var ventilationName: String? {
        guard let ventilation, !ventilation.isEmpty else { return nil }
        if let mode = ventilationMode { return mode.displayName }
        return ventilation
            .replacingOccurrences(of: "VENTILATION_", with: "")
            .replacingOccurrences(of: "_", with: " ")
            .capitalized
    }

    /// The main climate's own running state (`ParkingClimatizationState.mainClimateRunningStatus`,
    /// distinct from the parking-climate session's `activity`). The OpenAPI spec declares the
    /// `MAIN_CLIMATE_RUNNING_STATUS_*` vocabulary; unspecified and absent hide, and a token
    /// outside the set renders cleaned-up rather than guessed. Live check: the field never
    /// appeared in captured frames or portal rows, so the ON/OFF words rest on the spec.
    var mainClimateRunningName: String? {
        guard let mainClimateRunningStatus, !mainClimateRunningStatus.isEmpty else { return nil }
        switch mainClimateRunningStatus {
        case "MAIN_CLIMATE_RUNNING_STATUS_ON": return L10n.text("On")
        case "MAIN_CLIMATE_RUNNING_STATUS_OFF": return L10n.text("Off")
        case "MAIN_CLIMATE_RUNNING_STATUS_UNSPECIFIED": return nil
        default:
            return mainClimateRunningStatus
                .replacingOccurrences(of: "MAIN_CLIMATE_RUNNING_STATUS_", with: "")
                .replacingOccurrences(of: "_", with: " ")
                .capitalized
        }
    }

    init(
        activity: ClimateActivity,
        timeRemainingMinutes: Int?,
        timerTriggered: Bool,
        interiorTemperatureCelsius: Double? = nil,
        requestedTemperatureCelsius: Double? = nil,
        driverSeatHeatingLevel: Int? = nil,
        passengerSeatHeatingLevel: Int? = nil,
        steeringWheelHeatingLevel: Int? = nil,
        rearLeftSeatHeatingLevel: Int? = nil,
        rearRightSeatHeatingLevel: Int? = nil,
        ventilation: String? = nil,
        mainClimateRunningStatus: String? = nil,
        sessionStartedAt: Date? = nil,
        sessionEndsAt: Date? = nil,
        unknownWireFields: [VehicleRawWireField]? = nil,
        errors: [String]? = nil,
        climateWarnings: [String]? = nil,
        startReason: VehicleStartReason? = nil
    ) {
        self.activity = activity
        self.timeRemainingMinutes = timeRemainingMinutes
        self.timerTriggered = timerTriggered
        self.interiorTemperatureCelsius = interiorTemperatureCelsius
        self.requestedTemperatureCelsius = requestedTemperatureCelsius
        self.driverSeatHeatingLevel = driverSeatHeatingLevel
        self.passengerSeatHeatingLevel = passengerSeatHeatingLevel
        self.steeringWheelHeatingLevel = steeringWheelHeatingLevel
        self.rearLeftSeatHeatingLevel = rearLeftSeatHeatingLevel
        self.rearRightSeatHeatingLevel = rearRightSeatHeatingLevel
        self.ventilation = ventilation
        self.mainClimateRunningStatus = mainClimateRunningStatus
        self.sessionStartedAt = sessionStartedAt
        self.sessionEndsAt = sessionEndsAt
        self.unknownWireFields = unknownWireFields
        self.errors = errors
        self.climateWarnings = climateWarnings
        self.startReason = startReason
    }

    private enum CodingKeys: String, CodingKey {
        case activity, timeRemainingMinutes, timerTriggered
        case interiorTemperatureCelsius, requestedTemperatureCelsius
        case driverSeatHeatingLevel, passengerSeatHeatingLevel, steeringWheelHeatingLevel
        case rearLeftSeatHeatingLevel, rearRightSeatHeatingLevel, ventilation, mainClimateRunningStatus
        case sessionStartedAt, sessionEndsAt, unknownWireFields, errors, climateWarnings, startReason
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        activity = try c.decode(ClimateActivity.self, forKey: .activity)
        timeRemainingMinutes = try c.decodeIfPresent(Int.self, forKey: .timeRemainingMinutes)
        timerTriggered = try c.decodeIfPresent(Bool.self, forKey: .timerTriggered) ?? false
        interiorTemperatureCelsius = try c.decodeIfPresent(Double.self, forKey: .interiorTemperatureCelsius)
        requestedTemperatureCelsius = try c.decodeIfPresent(Double.self, forKey: .requestedTemperatureCelsius)
        driverSeatHeatingLevel = try c.decodeIfPresent(Int.self, forKey: .driverSeatHeatingLevel)
        passengerSeatHeatingLevel = try c.decodeIfPresent(Int.self, forKey: .passengerSeatHeatingLevel)
        steeringWheelHeatingLevel = try c.decodeIfPresent(Int.self, forKey: .steeringWheelHeatingLevel)
        rearLeftSeatHeatingLevel = try c.decodeIfPresent(Int.self, forKey: .rearLeftSeatHeatingLevel)
        rearRightSeatHeatingLevel = try c.decodeIfPresent(Int.self, forKey: .rearRightSeatHeatingLevel)
        ventilation = try c.decodeIfPresent(String.self, forKey: .ventilation)
        mainClimateRunningStatus = try c.decodeIfPresent(String.self, forKey: .mainClimateRunningStatus)
        sessionStartedAt = try c.decodeIfPresent(Date.self, forKey: .sessionStartedAt)
        sessionEndsAt = try c.decodeIfPresent(Date.self, forKey: .sessionEndsAt)
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields)
        errors = try c.decodeIfPresent([String].self, forKey: .errors)
        climateWarnings = try c.decodeIfPresent([String].self, forKey: .climateWarnings)
        startReason = try c.decodeIfPresent(VehicleStartReason.self, forKey: .startReason)
    }

    /// Reader label for a `WarningType` token. A token outside the decoded set returns nil so
    /// it stays out of the card rather than being shown as a guessed name.
    /// Nil for a token that is not a fault. A fault this version does not know keeps its token, so it
    /// is never drawn as a healthy cabin.
    static func climateErrorName(_ token: String) -> String? {
        switch token.replacingOccurrences(of: "ERROR_TYPE_", with: "") {
        case "", "UNSPECIFIED", "NO_START_NEEDED": return nil
        case "INTERRUPTED": return L10n.text("Climate Interrupted")
        case "BATTERY_LOW": return L10n.text("Battery too low")
        case "NOT_CONNECTED_TO_POWER": return L10n.text("Not connected to power")
        case "SERVICE_REQUIRED": return L10n.text("Service required")
        default: return L10n.format("Unknown fault (%@)", token)
        }
    }

    static func climateWarningName(_ token: String) -> String? {
        switch token {
        case "BATTERY_LOW": return L10n.text("Battery level low")
        case "RUN_TIME_NEARING_LIMIT": return L10n.text("Maximum run time nearly reached")
        default: return nil
        }
    }
}
