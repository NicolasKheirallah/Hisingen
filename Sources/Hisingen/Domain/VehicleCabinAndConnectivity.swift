import Foundation
@testable import HisingenSupport

enum ConnectivityState: String, Codable, Sendable {
    case unknown
    case unavailable
    case disconnected
    case connected

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .unavailable: return L10n.text("Unavailable")
        case .disconnected: return L10n.text("Disconnected")
        case .connected: return L10n.text("Connected")
        }
    }
}

struct VehicleConnectivity: Codable, Equatable, Sendable {
    let state: ConnectivityState
    let networkType: String?
    let signalStrength: String?
    let updatedAt: Date?
    let signalBars: Int?
    let wakeReason: String?
    let unknownWireFields: [VehicleRawWireField]?

    init(
        state: ConnectivityState,
        networkType: String? = nil,
        signalStrength: String? = nil,
        updatedAt: Date? = nil,
        signalBars: Int? = nil,
        wakeReason: String? = nil,
        unknownWireFields: [VehicleRawWireField]? = nil
    ) {
        self.state = state
        self.networkType = networkType
        self.signalStrength = signalStrength
        self.updatedAt = updatedAt
        self.signalBars = signalBars
        self.wakeReason = wakeReason
        self.unknownWireFields = unknownWireFields
    }
}


enum AirCleaningState: String, Codable, Sendable {
    case unknown
    case on
    case off
    case pending

    var known: Self? { self == .unknown ? nil : self }

    /// Nil while the car has not said which.
    var isOn: Bool? {
        switch self {
        case .on: true
        case .off: false
        case .unknown, .pending: nil
        }
    }

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .on: return L10n.text("Running")
        case .off: return L10n.text("Off")
        case .pending: return L10n.text("Pending")
        }
    }
}

/// Who asked for the current/last cycle, shared by pre-cleaning and parking
/// climatization: both wire surfaces declare the same `START_REASON_*` vocabulary
/// (fields 7 and startReason respectively).
enum VehicleStartReason: Int, Codable, Sendable {
    case unspecified = 0
    case remote = 1
    case manuallyFromCar = 2
    case timer = 3
    case keepClimate = 4

    var displayName: String {
        switch self {
        case .unspecified: return L10n.text("Unknown")
        case .remote: return L10n.text("Remote request")
        case .manuallyFromCar: return L10n.text("Started in car")
        case .timer: return L10n.text("Departure timer")
        case .keepClimate: return L10n.text("Keep climate")
        }
    }

    /// `START_REASON_*` wire token to reason. Unspecified, absent, and unknown tokens give
    /// nil so "the car did not say" stays distinguishable from a known reason.
    init?(wireToken: String?) {
        switch wireToken {
        case "START_REASON_REMOTE": self = .remote
        case "START_REASON_MANUALLY_FROM_CAR": self = .manuallyFromCar
        case "START_REASON_TIMER": self = .timer
        case "START_REASON_KEEP_CLIMATE": self = .keepClimate
        default: return nil
        }
    }
}

/// `PreCleaningErrorType` (field 13): the backend distinguishes a generic purifier fault from
/// a cycle that was merely interrupted (door opened, climate overridden), which should not
/// read as a hardware error.
enum AirCleaningError: Int, Codable, Sendable {
    case none = 0
    case generic = 1
    case interrupted = 2
    case lowBattery = 3
    case notConnectedToPower = 4
    case serviceRequired = 5

    var displayName: String {
        switch self {
        case .none: return L10n.text("No error")
        case .generic: return L10n.text("Purifier error")
        case .interrupted: return L10n.text("Cycle interrupted")
        case .lowBattery: return L10n.text("Battery too low")
        case .notConnectedToPower: return L10n.text("Not connected to power")
        case .serviceRequired: return L10n.text("Purifier service required")
        }
    }
}

struct VehicleAirQuality: Codable, Equatable, Sendable {
    let cleaningState: AirCleaningState
    let airQualityIndex: Int?
    let particulateMatter25: Int?
    let particulateMatter10: Int?
    let externalParticulateMatter25: Int?
    let filterRemainingPercent: Int?
    let runtimeRemainingMinutes: Int?
    let hasError: Bool
    /// When the vehicle reported this reading (`PreCleaningInfo.timestamp`, field 1).
    let reportedAt: Date?
    /// When the current or last cleaning cycle started (field 4).
    let startedAt: Date?
    /// When the running cycle is expected to finish (field 5).
    let endingAt: Date?
    /// Who started the cycle (field 7).
    let startReason: VehicleStartReason?
    /// Whether the last completed cycle finished normally (field 8).
    let lastCycleValid: Bool?
    /// Precise backend error classification (field 13). `nil` when the field is absent.
    let errorKind: AirCleaningError?
    /// When the cabin air was last measured (field 2). Updates on vehicle wakes and at the
    /// end of a cleaning cycle – distinct from `reportedAt` (field 1, the frame time).
    var measuredAt: Date? = nil
    /// When the previous cleaning cycle finished (`PreCleaningState.lastCycleCompleted`).
    var lastCycleCompleted: Date? = nil
    /// Air-quality payload fields this build does not decode, kept raw so a new backend
    /// field is visible in diagnostics instead of dropped. `nil` in snapshots persisted
    /// before retention existed and when the backend sent nothing unparsed.
    var unknownWireFields: [VehicleRawWireField]? = nil
    /// JSON keys the Data Portal's pre-cleaning payload carried beyond the fields this
    /// build decodes, kept raw for the same reason as `unknownWireFields`. `nil` on the
    /// gRPC path and in older snapshots.
    var unknownPortalFields: [VehicleRawPortalField]? = nil

    init(
        cleaningState: AirCleaningState,
        airQualityIndex: Int? = nil,
        particulateMatter25: Int? = nil,
        particulateMatter10: Int? = nil,
        externalParticulateMatter25: Int? = nil,
        filterRemainingPercent: Int? = nil,
        runtimeRemainingMinutes: Int? = nil,
        hasError: Bool = false,
        reportedAt: Date? = nil,
        startedAt: Date? = nil,
        endingAt: Date? = nil,
        startReason: VehicleStartReason? = nil,
        lastCycleValid: Bool? = nil,
        errorKind: AirCleaningError? = nil,
        measuredAt: Date? = nil,
        lastCycleCompleted: Date? = nil,
        unknownWireFields: [VehicleRawWireField]? = nil,
        unknownPortalFields: [VehicleRawPortalField]? = nil
    ) {
        self.cleaningState = cleaningState
        self.airQualityIndex = airQualityIndex
        self.particulateMatter25 = particulateMatter25
        self.particulateMatter10 = particulateMatter10
        self.externalParticulateMatter25 = externalParticulateMatter25
        self.filterRemainingPercent = filterRemainingPercent
        self.runtimeRemainingMinutes = runtimeRemainingMinutes
        self.hasError = hasError || errorKind == .generic
        self.reportedAt = reportedAt
        self.startedAt = startedAt
        self.endingAt = endingAt
        self.startReason = startReason
        self.lastCycleValid = lastCycleValid
        self.errorKind = errorKind
        self.measuredAt = measuredAt
        self.lastCycleCompleted = lastCycleCompleted
        self.unknownWireFields = unknownWireFields
        self.unknownPortalFields = unknownPortalFields
    }

    private enum CodingKeys: String, CodingKey {
        case cleaningState, airQualityIndex, particulateMatter25, particulateMatter10
        case externalParticulateMatter25, filterRemainingPercent, runtimeRemainingMinutes
        case hasError, reportedAt, startedAt, endingAt, startReason, lastCycleValid, errorKind
        case measuredAt, lastCycleCompleted
        case unknownWireFields, unknownPortalFields
    }

    /// Whether a one-tap pre-clean toggle may be shown for this reading: the backend reported
    /// a running status (6) at all, so the card reflects an actual purifier rather than a
    /// guessed one. Command sending is still gated by capability profile and feature flags.
    var canTogglePreCleaning: Bool { cleaningState != .unknown }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        cleaningState = try c.decode(AirCleaningState.self, forKey: .cleaningState)
        airQualityIndex = try c.decodeIfPresent(Int.self, forKey: .airQualityIndex)
        particulateMatter25 = try c.decodeIfPresent(Int.self, forKey: .particulateMatter25)
        particulateMatter10 = try c.decodeIfPresent(Int.self, forKey: .particulateMatter10)
        externalParticulateMatter25 = try c.decodeIfPresent(Int.self, forKey: .externalParticulateMatter25)
        filterRemainingPercent = try c.decodeIfPresent(Int.self, forKey: .filterRemainingPercent)
        runtimeRemainingMinutes = try c.decodeIfPresent(Int.self, forKey: .runtimeRemainingMinutes)
        hasError = try c.decodeIfPresent(Bool.self, forKey: .hasError) ?? false
        reportedAt = try c.decodeIfPresent(Date.self, forKey: .reportedAt)
        startedAt = try c.decodeIfPresent(Date.self, forKey: .startedAt)
        endingAt = try c.decodeIfPresent(Date.self, forKey: .endingAt)
        startReason = try c.decodeIfPresent(VehicleStartReason.self, forKey: .startReason)
        lastCycleValid = try c.decodeIfPresent(Bool.self, forKey: .lastCycleValid)
        errorKind = try c.decodeIfPresent(AirCleaningError.self, forKey: .errorKind)
        measuredAt = try c.decodeIfPresent(Date.self, forKey: .measuredAt)
        lastCycleCompleted = try c.decodeIfPresent(Date.self, forKey: .lastCycleCompleted)
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields)
        unknownPortalFields = try c.decodeIfPresent([VehicleRawPortalField].self, forKey: .unknownPortalFields)
    }
}

/// One undecoded key from a Data Portal JSON payload, the JSON counterpart of
/// `VehicleRawWireField`. The key is kept verbatim and the value rendered raw so a new
/// backend field stays visible until it is identified and decoded.
struct VehicleRawPortalField: Codable, Equatable, Sendable {
    let key: String
    let value: String
}
