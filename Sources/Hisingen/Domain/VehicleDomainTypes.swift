import Foundation


enum VehicleWeekday: Int, Codable, CaseIterable, Sendable {
    case monday = 1
    case tuesday = 2
    case wednesday = 3
    case thursday = 4
    case friday = 5
    case saturday = 6
    case sunday = 7

    var shortName: String {
        switch self {
        case .monday: return L10n.text("Mon")
        case .tuesday: return L10n.text("Tue")
        case .wednesday: return L10n.text("Wed")
        case .thursday: return L10n.text("Thu")
        case .friday: return L10n.text("Fri")
        case .saturday: return L10n.text("Sat")
        case .sunday: return L10n.text("Sun")
        }
    }
}

enum ScheduleKind: String, Codable, Sendable {
    case globalCharging
    case locationCharging
    case departure
    case climate

    var title: String {
        switch self {
        case .globalCharging: return L10n.text("Charging Window")
        case .locationCharging: return L10n.text("Location Charge")
        case .departure: return L10n.text("Departure")
        case .climate: return L10n.text("Cabin Climate")
        }
    }
}

/// Vehicle acknowledgement of a timer or schedule setting (`syncStatus`).
enum ScheduleSyncStatus: Equatable, Sendable {
    case synced
    case pending
    /// The backend sent no acknowledgement info. This is not a sync failure.
    case unspecified

    /// Wire token to status. A token containing `UNSPECIFIED` is `.unspecified`, and an
    /// unrecognised token gives nil.
    init?(wireToken: String?) {
        guard let token = wireToken?.uppercased(), !token.isEmpty else { return nil }
        if token.contains("UNSPECIFIED") {
            self = .unspecified
            return
        }
        switch token {
        case "SYNCED": self = .synced
        case "PENDING": self = .pending
        default: return nil
        }
    }

    /// Only a real pending acknowledgement deserves the user's attention.
    var needsAttention: Bool { self == .pending }
}

struct VehicleSchedule: Codable, Equatable, Sendable {
    /// Stable identity for a list row.
    ///
    /// A backend row is identified by its `backendID`; a locally added one has none until the
    /// backend answers, so its position and kind stand in. The schedule editor keyed its rows on
    /// the array index while animating on `backendID`, so deleting a row animated content into the
    /// wrong slot.
    var rowIdentity: String {
        if let backendID { return "backend-\(backendID)" }
        return "local-\(kind.rawValue)-\(startHour ?? -1):\(startMinute ?? -1)-\(weekdays.map(\.rawValue).sorted().map(String.init).joined(separator: ","))"
    }

    let backendID: String?
    let index: Int?
    let kind: ScheduleKind
    let startHour: Int?
    let startMinute: Int?
    let endHour: Int?
    let endMinute: Int?
    let weekdays: [VehicleWeekday]
    let isActive: Bool
    var locationName: String?
    /// The concrete date of a one-shot timer. Repeating timers leave this nil and describe
    /// themselves through `weekdays`; a nil here never means "repeats weekly".
    var oneShotDate: Date?
    /// Vehicle-acknowledged sync state of a timer setting (`SYNCED`, `PENDING`, …), nil when
    /// the backend sent no acknowledgement.
    var syncStatus: String?
    /// The per-timer repeats-weekly flag (wire field 5) read back from GetTimers, nil when the
    /// backend sent no field. Hisingen itself writes this field on SetTimers
    /// (`weekdays.isEmpty ? 0 : 1`), so the readback is round-trip data, but the flag's meaning
    /// is inferred from the app's own write behavior, not yet backend-verified. Display still
    /// infers repetition from `weekdays`; a nil never means "does not repeat".
    var repeatsWeekly: Bool?

    var syncStatusKind: ScheduleSyncStatus? { ScheduleSyncStatus(wireToken: syncStatus) }

    /// An unrecognised token counts as needing attention, so a new backend state is never hidden.
    var syncNeedsAttention: Bool {
        guard let syncStatus, !syncStatus.isEmpty else { return false }
        return syncStatusKind?.needsAttention ?? true
    }

    init(
        backendID: String? = nil,
        index: Int? = nil,
        kind: ScheduleKind,
        startHour: Int?,
        startMinute: Int?,
        endHour: Int?,
        endMinute: Int?,
        weekdays: [VehicleWeekday] = [],
        isActive: Bool,
        locationName: String? = nil,
        oneShotDate: Date? = nil,
        syncStatus: String? = nil,
        repeatsWeekly: Bool? = nil
    ) {
        self.backendID = backendID
        self.index = index
        self.kind = kind
        self.startHour = startHour
        self.startMinute = startMinute
        self.endHour = endHour
        self.endMinute = endMinute
        self.weekdays = weekdays
        self.isActive = isActive
        self.locationName = locationName
        self.oneShotDate = oneShotDate
        self.syncStatus = syncStatus
        self.repeatsWeekly = repeatsWeekly
    }

    private enum CodingKeys: String, CodingKey {
        case backendID, index, kind, startHour, startMinute, endHour, endMinute
        case weekdays, isActive, locationName, oneShotDate, syncStatus
        case repeatsWeekly
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        backendID = try c.decodeIfPresent(String.self, forKey: .backendID)
        index = try c.decodeIfPresent(Int.self, forKey: .index)
        kind = try c.decode(ScheduleKind.self, forKey: .kind)
        startHour = try c.decodeIfPresent(Int.self, forKey: .startHour)
        startMinute = try c.decodeIfPresent(Int.self, forKey: .startMinute)
        endHour = try c.decodeIfPresent(Int.self, forKey: .endHour)
        endMinute = try c.decodeIfPresent(Int.self, forKey: .endMinute)
        weekdays = try c.decodeIfPresent([VehicleWeekday].self, forKey: .weekdays) ?? []
        isActive = try c.decodeIfPresent(Bool.self, forKey: .isActive) ?? false
        locationName = try c.decodeIfPresent(String.self, forKey: .locationName)
        oneShotDate = try c.decodeIfPresent(Date.self, forKey: .oneShotDate)
        syncStatus = try c.decodeIfPresent(String.self, forKey: .syncStatus)
        repeatsWeekly = try c.decodeIfPresent(Bool.self, forKey: .repeatsWeekly)
    }
}


enum VehicleOpening: String, Codable, CaseIterable, Sendable {
    case frontLeftDoor
    case frontRightDoor
    case rearLeftDoor
    case rearRightDoor
    case frontLeftWindow
    case frontRightWindow
    case rearLeftWindow
    case rearRightWindow
    case hood
    case tailgate
    case chargeLid
    case fuelFlap
    case sunroof

    var displayName: String {
        switch self {
        case .frontLeftDoor: return L10n.text("Front-left door")
        case .frontRightDoor: return L10n.text("Front-right door")
        case .rearLeftDoor: return L10n.text("Rear-left door")
        case .rearRightDoor: return L10n.text("Rear-right door")
        case .frontLeftWindow: return L10n.text("Front-left window")
        case .frontRightWindow: return L10n.text("Front-right window")
        case .rearLeftWindow: return L10n.text("Rear-left window")
        case .rearRightWindow: return L10n.text("Rear-right window")
        case .hood: return L10n.text("Hood")
        case .tailgate: return L10n.text("Tailgate")
        case .chargeLid: return L10n.text("Charge lid")
        case .fuelFlap: return L10n.text("Fuel flap")
        case .sunroof: return L10n.text("Sunroof")
        }
    }

    /// The side windows, in the order the app lists them. Used to summarise window state beside the
    /// commands that move them.
    static let sideWindows: [VehicleOpening] = [
        .frontLeftWindow, .frontRightWindow, .rearLeftWindow, .rearRightWindow
    ]
}

enum OpeningState: Int, Codable, Sendable {
    case closed = 2
    case open = 1
    case ajar = 3
    case unknown = 0
}

struct OpeningReading: Codable, Equatable, Sendable {
    let opening: VehicleOpening
    let state: OpeningState
}

struct ExteriorSnapshot: Codable, Equatable, Sendable {
    var openings: [OpeningReading]
    var isLocked: Bool?
    var alarmTriggered: Bool?
    /// Independent tailgate-lock status from `Exterior.tailgate_lock` (field 16).
    /// Distinct from `isLocked` (central lock) and from `isTailgateOpen`; `nil` when
    /// the backend did not report it. Defaults to `nil` so snapshots persisted before
    /// this field existed still decode.
    var isTailgateLocked: Bool? = nil
    /// When the vehicle reported this exterior reading (`Exterior.timestamp`, field 1).
    /// Only meaningful on the digital-twin response shape; `nil` otherwise and for
    /// older persisted snapshots.
    var reportedAt: Date? = nil
    var unknownWireFields: [VehicleRawWireField]?

    init(
        openings: [OpeningReading],
        isLocked: Bool?,
        alarmTriggered: Bool?,
        isTailgateLocked: Bool? = nil,
        reportedAt: Date? = nil,
        unknownWireFields: [VehicleRawWireField]? = nil
    ) {
        self.openings = openings
        self.isLocked = isLocked
        self.alarmTriggered = alarmTriggered
        self.isTailgateLocked = isTailgateLocked
        self.reportedAt = reportedAt
        self.unknownWireFields = unknownWireFields
    }

    private enum CodingKeys: String, CodingKey {
        case openings, isLocked, alarmTriggered, isTailgateLocked, reportedAt, unknownWireFields
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        openings = try c.decode([OpeningReading].self, forKey: .openings)
        isLocked = try c.decodeIfPresent(Bool.self, forKey: .isLocked)
        alarmTriggered = try c.decodeIfPresent(Bool.self, forKey: .alarmTriggered)
        isTailgateLocked = try c.decodeIfPresent(Bool.self, forKey: .isTailgateLocked)
        reportedAt = try c.decodeIfPresent(Date.self, forKey: .reportedAt)
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields)
    }

    /// Whether the tailgate is currently open (or ajar).
    var isTailgateOpen: Bool {
        openings.first(where: { $0.opening == .tailgate })?.state == .open
            || openings.first(where: { $0.opening == .tailgate })?.state == .ajar
    }

    var itemsNeedingAttention: [VehicleOpening] {
        openings.filter { $0.state == .open || $0.state == .ajar }.map(\.opening)
    }

    /// The side windows this snapshot carries a reading for, in a fixed order. Empty when the
    /// vehicle reports no window position at all, which is not the same as every window closed.
    /// The opening commands are physical and cannot be verified by looking at the app, so this is
    /// what lets the card that offers them state what it knows.
    var windowStates: [OpeningState] {
        VehicleOpening.sideWindows.compactMap { window in
            openings.first { $0.opening == window }?.state
        }
    }

    var physicalDoorCount: Int {
        openings.reduce(into: 0) { count, reading in
            switch reading.opening {
            case .frontLeftDoor, .frontRightDoor, .rearLeftDoor, .rearRightDoor:
                count += 1
            default:
                break
            }
        }
    }

    func merging(previous: ExteriorSnapshot?) -> ExteriorSnapshot {
        guard let previous else { return self }
        var byOpening: [VehicleOpening: OpeningState] = [:]
        for reading in previous.openings { byOpening[reading.opening] = reading.state }
        for reading in openings { byOpening[reading.opening] = reading.state }
        let merged = byOpening.map { OpeningReading(opening: $0.key, state: $0.value) }
            .sorted { $0.opening.rawValue < $1.opening.rawValue }
        return ExteriorSnapshot(
            openings: merged,
            isLocked: isLocked ?? previous.isLocked,
            alarmTriggered: alarmTriggered ?? previous.alarmTriggered,
            isTailgateLocked: isTailgateLocked ?? previous.isTailgateLocked,
            reportedAt: reportedAt ?? previous.reportedAt,
            unknownWireFields: unknownWireFields ?? previous.unknownWireFields
        )
    }
}


enum TyrePosition: String, Codable, CaseIterable, Sendable {
    case frontLeft
    case frontRight
    case rearLeft
    case rearRight

    var displayName: String {
        switch self {
        case .frontLeft: return L10n.text("Front left")
        case .frontRight: return L10n.text("Front right")
        case .rearLeft: return L10n.text("Rear left")
        case .rearRight: return L10n.text("Rear right")
        }
    }
}

enum TyrePressureWarning: Int, Codable, Sendable {
    case unknown = 0
    case none = 1
    case veryLow = 2
    case low = 3
    case high = 4
    /// The tyre-pressure monitoring system reported a hardware problem (no sensor / system
    /// fault) rather than a pressure reading. Distinct from `.unknown`, which means "nothing
    /// was reported at all".
    case sensorFault = 5

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .none: return L10n.text("OK")
        case .veryLow: return L10n.text("Very low")
        case .low: return L10n.text("Low")
        case .high: return L10n.text("High")
        case .sensorFault: return L10n.text("Sensor fault")
        }
    }

    var needsAttention: Bool { self == .veryLow || self == .low || self == .high }
}

struct TyrePressure: Codable, Equatable, Sendable {
    let position: TyrePosition
    let kilopascals: Double?
    let warning: TyrePressureWarning
    var referenceKilopascals: Double? = nil

    init(
        position: TyrePosition,
        kilopascals: Double?,
        warning: TyrePressureWarning,
        referenceKilopascals: Double? = nil
    ) {
        self.position = position
        self.kilopascals = kilopascals
        self.warning = warning
        self.referenceKilopascals = referenceKilopascals
    }
}

enum VehicleWarning: String, Codable, CaseIterable, Sendable {
    case service
    case brakeFluid
    case engineCoolant
    case oil
    case washerFluid
    case exteriorLight
    case lowVoltageBattery
    case tyrePressure

    var displayName: String {
        switch self {
        case .service: return L10n.text("Service warning")
        case .brakeFluid: return L10n.text("Brake fluid")
        case .engineCoolant: return L10n.text("Engine coolant")
        case .oil: return L10n.text("Oil")
        case .washerFluid: return L10n.text("Washer fluid")
        case .exteriorLight: return L10n.text("Exterior light")
        case .lowVoltageBattery: return L10n.text("12 V battery")
        case .tyrePressure: return L10n.text("Tyre pressure")
        }
    }
}

struct VehicleHealthDetails: Codable, Equatable, Sendable {
    let tyres: [TyrePressure]
    let warnings: [VehicleWarning]
    /// Warning categories for which the provider returned an explicit status. A category can
    /// be reported without being present in `warnings` (for example `NO_WARNING`). Keeping
    /// this separate prevents an absent response from being displayed as a healthy reading.
    var reportedWarnings: [VehicleWarning]
    var lightFailures: [String]
    /// Nested health-light wire IDs the car reported as failing but this build has not
    /// named (Polestar can add lights past the named range, IDs above 41). Kept so the
    /// report stays visible, and rendered as a raw ID; it is a reported value, so it
    /// counts toward the reported warning, and never renders through the lamp-name
    /// mapping as if the bulb were named.
    var unnamedLightFailureIds: [Int] = []
    var unknownWireFields: [VehicleRawWireField]?

    init(
        tyres: [TyrePressure],
        warnings: [VehicleWarning],
        reportedWarnings: [VehicleWarning] = [],
        lightFailures: [String] = [],
        unnamedLightFailureIds: [Int] = [],
        unknownWireFields: [VehicleRawWireField]? = nil
    ) {
        self.tyres = tyres
        self.warnings = warnings
        self.reportedWarnings = reportedWarnings
        self.lightFailures = lightFailures
        self.unnamedLightFailureIds = unnamedLightFailureIds
        self.unknownWireFields = unknownWireFields
    }

    private enum CodingKeys: String, CodingKey {
        case tyres, warnings, reportedWarnings, lightFailures, unnamedLightFailureIds, unknownWireFields
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        tyres = try c.decode([TyrePressure].self, forKey: .tyres)
        warnings = try c.decode([VehicleWarning].self, forKey: .warnings)
        reportedWarnings = try c.decodeIfPresent([VehicleWarning].self, forKey: .reportedWarnings) ?? []
        lightFailures = try c.decodeIfPresent([String].self, forKey: .lightFailures) ?? []
        unnamedLightFailureIds = try c.decodeIfPresent([Int].self, forKey: .unnamedLightFailureIds) ?? []
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields)
    }
}


enum SoftwareUpdateState: String, Codable, Sendable {
    case unknown
    case available
    case downloading
    case downloaded
    case installing
    case completed
    case failed
    case deferred
    case scheduled

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .available: return L10n.text("Available")
        case .downloading: return L10n.text("Downloading")
        case .downloaded: return L10n.text("Downloaded")
        case .installing: return L10n.text("Installing")
        case .completed: return L10n.text("Completed")
        case .failed: return L10n.text("Failed")
        case .deferred: return L10n.text("Deferred")
        case .scheduled: return L10n.text("Scheduled")
        }
    }
}
enum SoftwareStateRaw: Int, Codable, Sendable {
    case unknown = 0
    case downloadReady = 1
    case downloadStarted = 2
    case downloadCompleted = 3
    case downloadFailed = 4
    case installationInitiated = 5
    case installationStarted = 6
    case aborted = 7
    case failed = 8
    case installationCompleted = 9
    case installationDeferred = 10
    case failedCritical = 11
    case installationScheduled = 12
    case installationScheduleTriggered = 13
    case installationUnknown = 14
    case updateAvailable = 15

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .downloadReady: return L10n.text("Download authorized")
        case .downloadStarted: return L10n.text("Downloading")
        case .downloadCompleted: return L10n.text("Downloaded")
        case .downloadFailed: return L10n.text("Download failed")
        case .installationInitiated: return L10n.text("Installing")
        case .installationStarted: return L10n.text("Installing")
        case .aborted: return L10n.text("Aborted")
        case .failed: return L10n.text("Failed")
        case .installationCompleted: return L10n.text("Completed")
        case .installationDeferred: return L10n.text("Deferred")
        case .failedCritical: return L10n.text("Failed")
        case .installationScheduled: return L10n.text("Scheduled")
        case .installationScheduleTriggered: return L10n.text("Installing")
        case .installationUnknown: return L10n.text("Unknown")
        case .updateAvailable: return L10n.text("Update announced")
        }
    }

    /// Whether the `SchedulerService` will accept `Schedule`/`InstallNow` in this state.
    /// Verified live: states 3, 10, 12 are accepted; 15 is rejected with
    /// "The software with software id … is not ready to be scheduled!"
    /// Note: `downloadReady` (1) means "ready to download" – the vehicle hasn't downloaded
    /// the payload yet, so installation is NOT possible. Only `downloadCompleted` (3) and
    /// the deferred/scheduled states are installable.
    var isInstallable: Bool {
        switch self {
        case .downloadCompleted, .installationDeferred, .installationScheduled:
            return true
        default:
            return false
        }
    }

    /// Collapse into the coarser `SoftwareUpdateState` used by the UI.
    var coarseState: SoftwareUpdateState {
        switch self {
        case .unknown, .installationUnknown: return .unknown
        case .downloadReady, .updateAvailable: return .available
        case .downloadStarted: return .downloading
        case .downloadCompleted: return .downloaded
        case .downloadFailed: return .failed
        case .installationInitiated, .installationStarted, .installationScheduleTriggered:
            return .installing
        case .aborted, .failed, .failedCritical: return .failed
        case .installationCompleted: return .completed
        case .installationDeferred: return .deferred
        case .installationScheduled: return .scheduled
        }
    }
}

struct VehicleSoftwareInfo: Codable, Equatable, Sendable {
    let version: String?
    let title: String?
    let state: SoftwareUpdateState
    /// The precise backend enum value (0…15), preserving the distinction between
    /// `updateAvailable` (15) and `downloadReady` (1) that `state` collapses.
    var rawState: SoftwareStateRaw?
    /// Estimated installation duration in seconds, from `CarSoftwareInfo` field 5 sub-field 1
    /// (observed: 5400 = 90 min). `nil` when not reported.
    var estimatedInstallDurationSeconds: Int?
    var scheduledAt: Date?
    /// Who set the schedule (APP, HMI, CLOUD) – from `SchedulerService/GetSchedule` field 5.
    var scheduleSetBy: ScheduleSetBy?
    let updatedAt: Date?
    var installedVersion: String?
    var latestAvailableVersion: String?
    /// True only after a successful OTA read reports no pending update.
    var noUpdateAvailable: Bool?
    /// True when the vehicle does not advertise update status at all
    /// (`supports_update_status` false). Distinguishes "nothing to install" from "this car
    /// never reports", so the card cannot claim an all-clear it did not receive.
    var statusNotReported: Bool? = nil
    /// Backend build-identification code (`CarSoftwareInfo` field 3). Observed empty or
    /// redundant; captured so its presence stays visible.
    var qbCode: String? = nil
    /// Originator/author of the software schedule (`CarSoftwareInfo` field 11, observed
    /// `SYSTEM`). Unconfirmed semantics; captured raw.
    var originator: String? = nil
    /// Short description from `CarSoftwareInfo` field 2 sub-field 2, when reported.
    var shortDescription: String? = nil
    /// Long (HTML) release description from `CarSoftwareInfo` field 2 sub-field 3. Observed
    /// wrapped in `<textblock>` tags in live captures; stored verbatim.
    var longDescription: String? = nil
    /// Minutes-until-installation from `SchedulerService/GetSchedule` field 2
    /// (`relative_time`). The backend encodes "idle/no schedule" as -2 on this field.
    var scheduleRelativeMinutes: Int? = nil
    var unknownWireFields: [VehicleRawWireField]? = nil

    var statusDisplayName: String {
        if statusNotReported == true { return L10n.text("Update status not reported") }
        return noUpdateAvailable == true ? L10n.text("No update available") : (rawState?.displayName ?? state.displayName)
    }

    init(
        version: String? = nil,
        title: String? = nil,
        state: SoftwareUpdateState = .unknown,
        rawState: SoftwareStateRaw? = nil,
        estimatedInstallDurationSeconds: Int? = nil,
        scheduledAt: Date? = nil,
        scheduleSetBy: ScheduleSetBy? = nil,
        updatedAt: Date? = nil,
        installedVersion: String? = nil,
        latestAvailableVersion: String? = nil,
        noUpdateAvailable: Bool? = nil,
        statusNotReported: Bool? = nil,
        qbCode: String? = nil,
        originator: String? = nil,
        shortDescription: String? = nil,
        longDescription: String? = nil,
        scheduleRelativeMinutes: Int? = nil
    ) {
        self.version = version
        self.title = title
        self.state = state
        self.rawState = rawState
        self.estimatedInstallDurationSeconds = estimatedInstallDurationSeconds
        self.scheduledAt = scheduledAt
        self.scheduleSetBy = scheduleSetBy
        self.updatedAt = updatedAt
        self.installedVersion = installedVersion
        self.latestAvailableVersion = latestAvailableVersion
        self.noUpdateAvailable = noUpdateAvailable
        self.statusNotReported = statusNotReported
        self.qbCode = qbCode
        self.originator = originator
        self.shortDescription = shortDescription
        self.longDescription = longDescription
        self.scheduleRelativeMinutes = scheduleRelativeMinutes
    }

    /// Failed OTA states are backend event records, not a durable vehicle fault. Only surface
    /// one as actionable while it identifies a different target version and is still recent.
    func hasActionableFailure(at date: Date = Date(), maximumAge: TimeInterval = 30 * 86_400) -> Bool {
        guard state == .failed,
              let target = latestAvailableVersion?.trimmingCharacters(in: .whitespacesAndNewlines),
              !target.isEmpty,
              target != installedVersion?.trimmingCharacters(in: .whitespacesAndNewlines),
              let updatedAt else { return false }
        let age = date.timeIntervalSince(updatedAt)
        return age >= -300 && age <= maximumAge
    }

    /// Stable local identity for dismissing one backend event without suppressing a later one.
    var eventIdentifier: String {
        let eventTime = updatedAt.map { String(Int($0.timeIntervalSince1970)) } ?? "no-date"
        return [String(rawState?.rawValue ?? -1), latestAvailableVersion ?? version ?? "no-version", eventTime]
            .joined(separator: "|")
    }
}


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
    static func climateWarningName(_ token: String) -> String? {
        switch token {
        case "BATTERY_LOW": return L10n.text("Battery level low")
        case "RUN_TIME_NEARING_LIMIT": return L10n.text("Maximum run time nearly reached")
        default: return nil
        }
    }
}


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


enum ChargerPowerState: String, Codable, Sendable {
    case unknown
    case noPower
    case initializing
    case available
    case powerAvailableNotActivated
    case providingPower
    case fault

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .noPower: return L10n.text("No power")
        case .initializing: return L10n.text("Initializing")
        case .available: return L10n.text("Available")
        case .powerAvailableNotActivated: return L10n.text("Power available, not charging")
        case .providingPower: return L10n.text("Providing power")
        case .fault: return L10n.text("Fault")
        }
    }
}


struct EnergyBreakdownItem: Codable, Equatable, Sendable {
    let wattHours: Double?
    let percentage: Double?

    init(wattHours: Double? = nil, percentage: Double? = nil) {
        self.wattHours = wattHours
        self.percentage = percentage
    }
}

struct EnergyBreakdownSnapshot: Codable, Equatable, Sendable {
    let driving: EnergyBreakdownItem?
    let climate: EnergyBreakdownItem?
    let battery: EnergyBreakdownItem?
    let other: EnergyBreakdownItem?

    init(
        driving: EnergyBreakdownItem? = nil,
        climate: EnergyBreakdownItem? = nil,
        battery: EnergyBreakdownItem? = nil,
        other: EnergyBreakdownItem? = nil
    ) {
        self.driving = driving
        self.climate = climate
        self.battery = battery
        self.other = other
    }

    var hasData: Bool {
        driving != nil || climate != nil || battery != nil || other != nil
    }
}

/// Energy use per trip period from the C3 battery service: the Wh and percentage breakdowns
/// of the manual trip meter, the automatic trip and the period since the last charge.
struct EnergyBreakdownByPeriod: Codable, Equatable, Sendable {
    var manualTrip: EnergyBreakdownSnapshot? = nil
    var automaticTrip: EnergyBreakdownSnapshot? = nil
    var sinceCharge: EnergyBreakdownSnapshot? = nil

    var hasData: Bool {
        [manualTrip, automaticTrip, sinceCharge].contains { $0?.hasData == true }
    }
}

/// Cold-battery state from battery field 30 (`ColdBatteryStatus`). Unspecified is not a case:
/// it means the car did not report a state, so it is stored as nil.
enum ColdBatteryStatus: String, Codable, Equatable, Sendable {
    case normal = "NORMAL"
    case coldPredicted = "COLD_PREDICTED"
    case coldAndLowSOCPredicted = "COLD_AND_LOW_SOC_PREDICTED"
    case cold = "COLD"
    case coldAndLowSOC = "COLD_AND_LOW_SOC"

    var displayName: String {
        switch self {
        case .normal: return L10n.text("Normal")
        case .coldPredicted: return L10n.text("Cold predicted")
        case .coldAndLowSOCPredicted: return L10n.text("Cold and low charge predicted")
        case .cold: return L10n.text("Cold")
        case .coldAndLowSOC: return L10n.text("Cold and low charge")
        }
    }

    /// Cold states that can slow charging. The predicted states are a forecast, not a current
    /// reading, so they do not raise the warning.
    var limitsCharging: Bool { self == .cold || self == .coldAndLowSOC }
}

/// Who last set a charge target or amperage limit (`source` on the wire, kept raw in
/// `BatteryDiagnostics.targetSource` / `limitSource`).
enum ChargeSettingSource: Equatable, Sendable {
    /// Set remotely through the backend (`RCS`).
    case remote
    /// Set from the Polestar app (`APP`).
    case app

    init?(wireToken: String?) {
        switch wireToken?.uppercased() {
        case "RCS": self = .remote
        case "APP": self = .app
        default: return nil
        }
    }
}

struct BatteryDiagnostics: Codable, Equatable, Sendable {
    let timeToTargetMinutes: Int?
    let timeToMinimumSOCMinutes: Int?
    /// Time to reach the distance goal configured in the car (`estimatedChargingTimeMinutesToTargetDistance`).
    /// Deliberately separate from `timeToTargetMinutes`, which means time to the target state
    /// of charge; the two wire estimates describe different goals.
    var timeToTargetDistanceMinutes: Int? = nil
    var chargerPowerState: ChargerPowerState
    let averageConsumption: Double?
    let averageConsumptionSinceCharge: Double?
    /// Average consumption over the automatic (per-drive) trip period. `Double?` so older
    /// persisted snapshots without the key still decode.
    var averageConsumptionAutomatic: Double? = nil
    let energyUsedSinceChargeWh: Double?
    var energyUsedManualTripWh: Double? = nil
    var energyUsedAutomaticTripWh: Double? = nil
    /// Undecoded wire fields the battery service sent, captured raw by the provider layer
    /// and surfaced in the battery-diagnostics card. Empty for Volvo and for snapshots
    /// persisted before capture existed.
    var unknownWireFields: [VehicleRawWireField] = []
    var energyBreakdown: EnergyBreakdownSnapshot? = nil
    /// Per-period energy use from C3 battery fields 20–25. `nil` when the car sent none.
    var energyBreakdownByPeriod: EnergyBreakdownByPeriod? = nil
    var powerLimitKw: Double? = nil
    var energyAvailableKwh: Double? = nil
    var energyAvailableIncreaseKwh: Double? = nil
    var batteryPreconditioningStatus: String? = nil
    var batteryPreconditioningEndsAt: Date? = nil
    /// Cold-battery state (C3 battery field 30). `nil` when the car does not report one.
    var coldBatteryStatus: ColdBatteryStatus? = nil
    var isBidirectionalChargingEnabled: Bool? = nil
    var isOptimizedChargingEnabled: Bool? = nil
    var availableOptimizedCharging: String? = nil
    /// Charge target the backend has queued but the vehicle has not confirmed yet
    /// (`TargetSocState.pendingTargetSoc`). `nil` when nothing is queued.
    var pendingTargetPercentage: Int? = nil
    /// Amperage limit queued but not yet applied by the vehicle (`AmpLimitState.pendingAmpLimit`).
    var pendingLimitAmps: Int? = nil
    /// Who last set the charge target (`TargetSocValue.source`), kept as the raw wire token.
    var targetSource: String? = nil
    /// Who last set the amperage limit (`AmpLimitValue.source`), raw wire token.
    var limitSource: String? = nil

    init(
        timeToTargetMinutes: Int?,
        timeToMinimumSOCMinutes: Int?,
        timeToTargetDistanceMinutes: Int? = nil,
        chargerPowerState: ChargerPowerState,
        averageConsumption: Double?,
        averageConsumptionSinceCharge: Double?,
        averageConsumptionAutomatic: Double? = nil,
        energyUsedSinceChargeWh: Double?,
        energyUsedManualTripWh: Double? = nil,
        energyUsedAutomaticTripWh: Double? = nil,
        unknownWireFields: [VehicleRawWireField] = [],
        energyBreakdown: EnergyBreakdownSnapshot? = nil,
        energyBreakdownByPeriod: EnergyBreakdownByPeriod? = nil,
        powerLimitKw: Double? = nil,
        energyAvailableKwh: Double? = nil,
        energyAvailableIncreaseKwh: Double? = nil,
        batteryPreconditioningStatus: String? = nil,
        batteryPreconditioningEndsAt: Date? = nil,
        coldBatteryStatus: ColdBatteryStatus? = nil,
        isBidirectionalChargingEnabled: Bool? = nil,
        isOptimizedChargingEnabled: Bool? = nil,
        availableOptimizedCharging: String? = nil,
        pendingTargetPercentage: Int? = nil,
        pendingLimitAmps: Int? = nil,
        targetSource: String? = nil,
        limitSource: String? = nil
    ) {
        self.timeToTargetMinutes = timeToTargetMinutes
        self.timeToMinimumSOCMinutes = timeToMinimumSOCMinutes
        self.timeToTargetDistanceMinutes = timeToTargetDistanceMinutes
        self.chargerPowerState = chargerPowerState
        self.averageConsumption = averageConsumption
        self.averageConsumptionSinceCharge = averageConsumptionSinceCharge
        self.averageConsumptionAutomatic = averageConsumptionAutomatic
        self.energyUsedSinceChargeWh = energyUsedSinceChargeWh
        self.energyUsedManualTripWh = energyUsedManualTripWh
        self.energyUsedAutomaticTripWh = energyUsedAutomaticTripWh
        self.unknownWireFields = unknownWireFields
        self.energyBreakdown = energyBreakdown
        self.energyBreakdownByPeriod = energyBreakdownByPeriod
        self.powerLimitKw = powerLimitKw
        self.energyAvailableKwh = energyAvailableKwh
        self.energyAvailableIncreaseKwh = energyAvailableIncreaseKwh
        self.batteryPreconditioningStatus = batteryPreconditioningStatus
        self.batteryPreconditioningEndsAt = batteryPreconditioningEndsAt
        self.coldBatteryStatus = coldBatteryStatus
        self.isBidirectionalChargingEnabled = isBidirectionalChargingEnabled
        self.isOptimizedChargingEnabled = isOptimizedChargingEnabled
        self.availableOptimizedCharging = availableOptimizedCharging
        self.pendingTargetPercentage = pendingTargetPercentage
        self.pendingLimitAmps = pendingLimitAmps
        self.targetSource = targetSource
        self.limitSource = limitSource
    }

    private enum CodingKeys: String, CodingKey {
        case timeToTargetMinutes, timeToMinimumSOCMinutes, timeToTargetDistanceMinutes, chargerPowerState
        case averageConsumption, averageConsumptionSinceCharge, averageConsumptionAutomatic
        case energyUsedSinceChargeWh, unknownWireFields
        case energyUsedManualTripWh, energyUsedAutomaticTripWh
        case energyBreakdown, energyBreakdownByPeriod, powerLimitKw, energyAvailableKwh
        case energyAvailableIncreaseKwh, batteryPreconditioningStatus, batteryPreconditioningEndsAt
        case coldBatteryStatus
        case isBidirectionalChargingEnabled, isOptimizedChargingEnabled, availableOptimizedCharging
        case pendingTargetPercentage, pendingLimitAmps, targetSource, limitSource
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        timeToTargetMinutes = try c.decodeIfPresent(Int.self, forKey: .timeToTargetMinutes)
        timeToMinimumSOCMinutes = try c.decodeIfPresent(Int.self, forKey: .timeToMinimumSOCMinutes)
        timeToTargetDistanceMinutes = try c.decodeIfPresent(Int.self, forKey: .timeToTargetDistanceMinutes)
        chargerPowerState = try c.decode(ChargerPowerState.self, forKey: .chargerPowerState)
        averageConsumption = try c.decodeIfPresent(Double.self, forKey: .averageConsumption)
        averageConsumptionSinceCharge = try c.decodeIfPresent(Double.self, forKey: .averageConsumptionSinceCharge)
        averageConsumptionAutomatic = try c.decodeIfPresent(Double.self, forKey: .averageConsumptionAutomatic)
        energyUsedSinceChargeWh = try c.decodeIfPresent(Double.self, forKey: .energyUsedSinceChargeWh)
        energyUsedManualTripWh = try c.decodeIfPresent(Double.self, forKey: .energyUsedManualTripWh)
        energyUsedAutomaticTripWh = try c.decodeIfPresent(Double.self, forKey: .energyUsedAutomaticTripWh)
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields) ?? []
        energyBreakdown = try c.decodeIfPresent(EnergyBreakdownSnapshot.self, forKey: .energyBreakdown)
        energyBreakdownByPeriod = try c.decodeIfPresent(EnergyBreakdownByPeriod.self, forKey: .energyBreakdownByPeriod)
        coldBatteryStatus = try c.decodeIfPresent(ColdBatteryStatus.self, forKey: .coldBatteryStatus)
        powerLimitKw = try c.decodeIfPresent(Double.self, forKey: .powerLimitKw)
        energyAvailableKwh = try c.decodeIfPresent(Double.self, forKey: .energyAvailableKwh)
        energyAvailableIncreaseKwh = try c.decodeIfPresent(Double.self, forKey: .energyAvailableIncreaseKwh)
        batteryPreconditioningStatus = try c.decodeIfPresent(String.self, forKey: .batteryPreconditioningStatus)
        batteryPreconditioningEndsAt = try c.decodeIfPresent(Date.self, forKey: .batteryPreconditioningEndsAt)
        isBidirectionalChargingEnabled = try c.decodeIfPresent(Bool.self, forKey: .isBidirectionalChargingEnabled)
        isOptimizedChargingEnabled = try c.decodeIfPresent(Bool.self, forKey: .isOptimizedChargingEnabled)
        availableOptimizedCharging = try c.decodeIfPresent(String.self, forKey: .availableOptimizedCharging)
        pendingTargetPercentage = try c.decodeIfPresent(Int.self, forKey: .pendingTargetPercentage)
        pendingLimitAmps = try c.decodeIfPresent(Int.self, forKey: .pendingLimitAmps)
        targetSource = try c.decodeIfPresent(String.self, forKey: .targetSource)
        limitSource = try c.decodeIfPresent(String.self, forKey: .limitSource)
    }

    /// Queued values that still differ from what the vehicle reports as current. The wire
    /// keeps a pending copy even after the car applies it (observed live: amp and pending
    /// amp both 20), so equality means "applied", not "queued".
    func unappliedTargetPercentage(current: Int?) -> Int? {
        guard let pendingTargetPercentage else { return nil }
        return pendingTargetPercentage == current ? nil : pendingTargetPercentage
    }

    func unappliedLimitAmps(current: Int?) -> Int? {
        guard let pendingLimitAmps else { return nil }
        return pendingLimitAmps == current ? nil : pendingLimitAmps
    }
}

struct VehicleWarrantyInfo: Codable, Equatable, Sendable {
    let planName: String?
    let status: String?
    let factoryWarrantyValidUntil: Date?
    let batteryWarrantyValidUntil: Date?
    let batteryWarrantyKm: Int?
    let roadsideAssistanceValidUntil: Date?
    let includedMaintenance: Bool?
    let corrosionWarrantyValidUntil: Date?
    let digitalServicesValidUntil: Date?
    let assistanceContact: String?

}


struct VehicleLocation: Codable, Equatable, Sendable {
    let latitude: Double?
    let longitude: Double?
    let heading: Double?
    let speed: Double?
    let timestamp: Date?
    let altitudeMeters: Double?
    let accuracyMeters: Double?
    let parkingBrakeEngaged: Bool?
    let gear: String?

    init(
        latitude: Double?,
        longitude: Double?,
        heading: Double? = nil,
        speed: Double? = nil,
        timestamp: Date? = nil,
        altitudeMeters: Double? = nil,
        accuracyMeters: Double? = nil,
        parkingBrakeEngaged: Bool? = nil,
        gear: String? = nil
    ) {
        self.latitude = latitude
        self.longitude = longitude
        self.heading = heading
        self.speed = speed
        self.timestamp = timestamp
        self.altitudeMeters = altitudeMeters
        self.accuracyMeters = accuracyMeters
        self.parkingBrakeEngaged = parkingBrakeEngaged
        self.gear = gear
    }
}


struct VehicleWeather: Codable, Equatable, Sendable {
    let temperatureCelsius: Double?
    let condition: String?
    let apparentTemperatureCelsius: Double?
    let relativeHumidity: Int?
    /// Mean wind at the car, in km/h, when the request asked Open-Meteo for it.
    let windSpeedKmh: Double?
    /// Gusts at the car, in km/h. Open-Meteo reports them alongside the mean wind.
    let windGustsKmh: Double?
    /// Precipitation in the current hour, in mm of water (rain, showers or snow).
    let precipitationMm: Double?
    let timestamp: Date?
    /// Forecast hours by wall-clock time, nil when the hourly request was not made or failed.
    var hourlyTemperatures: [HourlyTemperature]?
    /// The next hour or so of rain in 15-minute steps, nil when the request was not made or failed.
    var upcomingPrecipitation: [PrecipitationInterval]?

    var hasCurrentConditions: Bool {
        temperatureCelsius != nil || apparentTemperatureCelsius != nil
            || condition?.isEmpty == false || relativeHumidity != nil
    }

    init(
        temperatureCelsius: Double?,
        condition: String? = nil,
        apparentTemperatureCelsius: Double? = nil,
        relativeHumidity: Int? = nil,
        windSpeedKmh: Double? = nil,
        windGustsKmh: Double? = nil,
        precipitationMm: Double? = nil,
        timestamp: Date? = nil,
        hourlyTemperatures: [HourlyTemperature]? = nil,
        upcomingPrecipitation: [PrecipitationInterval]? = nil
    ) {
        self.temperatureCelsius = temperatureCelsius
        self.condition = condition
        self.apparentTemperatureCelsius = apparentTemperatureCelsius
        self.relativeHumidity = relativeHumidity
        self.windSpeedKmh = windSpeedKmh
        self.windGustsKmh = windGustsKmh
        self.precipitationMm = precipitationMm
        self.timestamp = timestamp
        self.hourlyTemperatures = hourlyTemperatures
        self.upcomingPrecipitation = upcomingPrecipitation
    }
}

/// Precipitation over one 15-minute stretch, in mm of water (rain, showers or snow).
struct PrecipitationInterval: Codable, Equatable, Sendable {
    static let length: TimeInterval = 15 * 60

    /// The start of the stretch the amount covers.
    let start: Date
    let millimetres: Double

    var end: Date { start.addingTimeInterval(Self.length) }
}

/// One forecast hour. Wind and precipitation are nil in hours the request did not ask for.
struct HourlyTemperature: Codable, Equatable, Sendable {
    let time: Date
    let temperatureCelsius: Double
    /// Mean wind in the hour, in km/h, when the request asked for it.
    var windSpeedKmh: Double? = nil
    /// Gusts in the hour, in km/h, when the request asked for them.
    var windGustsKmh: Double? = nil
    /// Precipitation in the hour, in mm of water (rain, showers or snow).
    var precipitationMm: Double? = nil
    /// Snow that falls in the hour, in cm of fresh snow.
    var snowfallCm: Double? = nil
    /// The WMO weather code for the hour. Freezing rain and drizzle are only knowable from it.
    var weatherCode: Int? = nil
}


struct ChargingSession: Codable, Equatable, Sendable {
    let id: UUID
    let vin: String
    let startDate: Date
    let endDate: Date
    let startBatteryPercentage: Double
    let endBatteryPercentage: Double
    let kwhDelivered: Double
    let peakPowerWatts: Int?
    let cost: Double?
    let targetPercentage: Int?
    let samples: [ChargingSample]
    let energySource: ChargingSessionEnergySource
    let confidence: ChargingSessionConfidence
    let sampleCoverage: Double?
    let tariffPricePerKwh: Double?
    let currencySymbol: String?
    let completionReason: ChargingSessionCompletionReason?
    let summaryVersion: Int
    /// Market-price cost from recorded samples against hourly spot prices, when coverage
    /// allows. Distinct from `cost`, which uses the user's flat day/night tariff.
    var spotCost: Double? = nil
    /// What the home charger metered, when a paired charger recorded this session. Kept apart
    /// from `kwhDelivered`, which is the battery-side estimate.
    var wallbox: WallboxMeasurement? = nil
    var place: ChargingSessionPlace = .home
    var costManuallyEdited: Bool = false

    init(
        id: UUID, vin: String, startDate: Date, endDate: Date,
        startBatteryPercentage: Double, endBatteryPercentage: Double,
        kwhDelivered: Double, peakPowerWatts: Int?, cost: Double?,
        targetPercentage: Int? = nil, samples: [ChargingSample] = [],
        energySource: ChargingSessionEnergySource = .legacyEstimate,
        confidence: ChargingSessionConfidence = .low,
        sampleCoverage: Double? = nil, tariffPricePerKwh: Double? = nil,
        currencySymbol: String? = nil,
        completionReason: ChargingSessionCompletionReason? = nil,
        summaryVersion: Int = 1, spotCost: Double? = nil,
        wallbox: WallboxMeasurement? = nil,
        place: ChargingSessionPlace = .home,
        costManuallyEdited: Bool = false
    ) {
        self.id = id
        self.vin = vin
        self.startDate = startDate
        self.endDate = endDate
        self.startBatteryPercentage = startBatteryPercentage
        self.endBatteryPercentage = endBatteryPercentage
        self.kwhDelivered = kwhDelivered
        self.peakPowerWatts = peakPowerWatts
        self.cost = cost
        self.targetPercentage = targetPercentage
        self.samples = samples
        self.energySource = energySource
        self.confidence = confidence
        self.sampleCoverage = sampleCoverage
        self.tariffPricePerKwh = tariffPricePerKwh
        self.currencySymbol = currencySymbol
        self.completionReason = completionReason
        self.summaryVersion = summaryVersion
        self.spotCost = spotCost
        self.wallbox = wallbox
        self.place = place
        self.costManuallyEdited = costManuallyEdited
    }

    private enum CodingKeys: String, CodingKey {
        case id, vin, startDate, endDate, startBatteryPercentage, endBatteryPercentage
        case kwhDelivered, peakPowerWatts, cost, targetPercentage, samples
        case energySource, confidence, sampleCoverage, tariffPricePerKwh, currencySymbol
        case completionReason, summaryVersion, spotCost, wallbox, place, costManuallyEdited
    }


    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.init(
            id: try c.decode(UUID.self, forKey: .id),
            vin: try c.decode(String.self, forKey: .vin),
            startDate: try c.decode(Date.self, forKey: .startDate),
            endDate: try c.decode(Date.self, forKey: .endDate),
            startBatteryPercentage: try c.decode(Double.self, forKey: .startBatteryPercentage),
            endBatteryPercentage: try c.decode(Double.self, forKey: .endBatteryPercentage),
            kwhDelivered: try c.decode(Double.self, forKey: .kwhDelivered),
            peakPowerWatts: try c.decodeIfPresent(Int.self, forKey: .peakPowerWatts),
            cost: try c.decodeIfPresent(Double.self, forKey: .cost),
            targetPercentage: try c.decodeIfPresent(Int.self, forKey: .targetPercentage),
            samples: try c.decodeIfPresent([ChargingSample].self, forKey: .samples) ?? [],
            energySource: try c.decodeIfPresent(ChargingSessionEnergySource.self, forKey: .energySource) ?? .legacyEstimate,
            confidence: try c.decodeIfPresent(ChargingSessionConfidence.self, forKey: .confidence) ?? .low,
            sampleCoverage: try c.decodeIfPresent(Double.self, forKey: .sampleCoverage),
            tariffPricePerKwh: try c.decodeIfPresent(Double.self, forKey: .tariffPricePerKwh),
            currencySymbol: try c.decodeIfPresent(String.self, forKey: .currencySymbol),
            completionReason: try c.decodeIfPresent(ChargingSessionCompletionReason.self, forKey: .completionReason),
            summaryVersion: try c.decodeIfPresent(Int.self, forKey: .summaryVersion) ?? 1,
            spotCost: try c.decodeIfPresent(Double.self, forKey: .spotCost),
            wallbox: try c.decodeIfPresent(WallboxMeasurement.self, forKey: .wallbox),
            place: try c.decodeIfPresent(ChargingSessionPlace.self, forKey: .place) ?? .home,
            costManuallyEdited: try c.decodeIfPresent(Bool.self, forKey: .costManuallyEdited) ?? false
        )
    }

    /// False for a session the charger recorded while no battery reading was available; the
    /// battery percentages then carry a placeholder and must not be shown.
    var hasBatteryReading: Bool { startBatteryPercentage >= 0 }

    var durationMinutes: Int {
        Int(max(0, endDate.timeIntervalSince(startDate)) / 60)
    }

    var percentageAdded: Double {
        max(0, endBatteryPercentage - startBatteryPercentage)
    }

    func estimatedCost(tariff: Double? = nil) -> Double? {
        cost ?? (tariffPricePerKwh ?? tariff).map { $0 * kwhDelivered }
    }

    static func completed(
        previous: VehicleState?,
        current: VehicleState,
        pricePerKwh: Double,
        usableCapacityKwh: Double? = nil
    ) -> ChargingSession? {
        guard let previous, previous.identity.vin == current.identity.vin,
              previous.isCharging, !current.isCharging,
              let first = previous.energy.samples.first,
              let endBattery = current.energy.batteryPercentage,
              endBattery > first.batteryPercentage else { return nil }
        let percentageAdded = endBattery - first.batteryPercentage
        // Prefer an explicitly supplied (user-calibrated) usable capacity; the model-table
        // fallback is only a nominal estimate. The caller resolved the user's override, so no
        // specification is re-read here.
        let capacity = usableCapacityKwh ?? current.configuredCapacityReference(specification: nil).kwh
        let estimatedKwh = percentageAdded / 100 * capacity
        guard estimatedKwh > 0 else { return nil }
        return ChargingSession(
            id: UUID(),
            vin: current.identity.vin,
            startDate: first.timestamp,
            endDate: current.freshness.fetchedAt,
            startBatteryPercentage: first.batteryPercentage,
            endBatteryPercentage: endBattery,
            kwhDelivered: estimatedKwh,
            peakPowerWatts: previous.energy.samples.compactMap(\.powerWatts).max(),
            cost: pricePerKwh > 0 ? estimatedKwh * pricePerKwh : nil,
            targetPercentage: previous.energy.targetPercentage ?? current.energy.targetPercentage,
            samples: previous.energy.samples
        )
    }
}


struct ChargingSample: Codable, Equatable, Sendable {
    let timestamp: Date
    let batteryPercentage: Double
    let powerWatts: Int?
    /// AC/DC/wireless, when the provider reported it for this reading. Defaults to `.unknown`
    /// for samples recorded before this field existed or when the provider omitted the type.
    let chargingType: ChargingType
    /// True when Hisingen derived this point from a single snapshot rather than observing it.
    /// The charging chart drew such a point like any other sample, so an inferred reading looked
    /// like a measurement.
    let isSynthesised: Bool

    init(timestamp: Date = Date(), batteryPercentage: Double, powerWatts: Int? = nil,
         chargingType: ChargingType = .unknown, isSynthesised: Bool = false) {
        self.timestamp = timestamp
        self.batteryPercentage = batteryPercentage
        self.powerWatts = powerWatts
        self.chargingType = chargingType
        self.isSynthesised = isSynthesised
    }

    private enum CodingKeys: String, CodingKey {
        case timestamp, batteryPercentage, powerWatts, chargingType, isSynthesised
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        timestamp = try c.decode(Date.self, forKey: .timestamp)
        batteryPercentage = try c.decode(Double.self, forKey: .batteryPercentage)
        powerWatts = try c.decodeIfPresent(Int.self, forKey: .powerWatts)
        // Absent key = sample recorded before this field existed.
        chargingType = try c.decodeIfPresent(ChargingType.self, forKey: .chargingType) ?? .unknown
        // Absent in anything recorded before the flag existed, and an older sample was observed
        // rather than derived, so the default is the safe direction.
        isSynthesised = try c.decodeIfPresent(Bool.self, forKey: .isSynthesised) ?? false
    }
}

/// A saved charging location from Polestar's Chronos `ChargeLocationService`.
/// Wire shape cross-checked against the independently built
/// `kildahldev/unofficial-polestar-api` proto schema (`GetChargeLocations`).
/// Backend mode for optimised charging at a location (`optimisedChargingMode`).
enum OptimisedChargingMode: Int, Equatable, Sendable {
    case unavailable = 0
    case intelligentTimer = 1
    case priceOptimised = 2

    /// nil when unavailable, which hides the mode row.
    var displayName: String? {
        switch self {
        case .unavailable: return nil
        case .intelligentTimer: return L10n.text("Intelligent timer")
        case .priceOptimised: return L10n.text("Price-optimised")
        }
    }
}

/// Where a charge location came from (`kind`).
enum ChargeLocationKind: Int, Equatable, Sendable {
    case recent = 1
    case saved = 2
    case savedThirdParty = 3

    var isSaved: Bool { self == .saved || self == .savedThirdParty }
}

struct ChargeLocationSnapshot: Codable, Equatable, Identifiable, Sendable {
    /// Backend identifier used by every per-location write RPC.
    let id: String
    let alias: String
    let latitude: Double?
    let longitude: Double?
    /// Per-location amperage limit (0 = not set / vehicle default).
    let ampLimit: Int
    /// Minimum state of charge the car maintains at this location (0 = unset).
    let minimumSoc: Int
    /// Smart/price-optimised charging enabled for this location.
    let optimisedChargingEnabled: Bool
    /// Backend mode for optimised charging: 0 unavailable, 1 intelligent timer, 2 price-optimised.
    let optimisedChargingMode: Int
    /// 1 = recent, 2 = saved, 3 = saved third-party.
    let kind: Int
    var isBidirectionalChargingEnabled: Bool? = nil
    var availableOptimizedCharging: String? = nil
    var departureTimes: [VehicleSchedule] = []
    var chargeTimers: [VehicleSchedule] = []

    var optimisedChargingKind: OptimisedChargingMode? { OptimisedChargingMode(rawValue: optimisedChargingMode) }
    var locationKind: ChargeLocationKind? { ChargeLocationKind(rawValue: kind) }

    var isSavedLocation: Bool { locationKind?.isSaved == true }

    var optimisedChargingModeName: String? { optimisedChargingKind?.displayName }
}

struct VehicleBackendIdentity: Codable, Equatable, Sendable {
    let modelName: String?
    let modelYear: String?
    let market: String?
}

enum VehicleHonkFlashMode: Int, Codable, Sendable {
    case unspecified = 0
    case none = 1
    case combined = 2
    case independent = 3
    case flashOnly = 4
    case hornOnly = 5

    func permits(_ command: RemoteCommand) -> Bool? {
        guard self != .unspecified else { return nil }
        switch command {
        case .honkAndFlash: return self == .combined || self == .independent
        case .flashLights: return self == .independent || self == .flashOnly
        case .honkHorn: return self == .independent || self == .hornOnly
        default: return nil
        }
    }
}

/// Who set the OTA schedule, from the `SetBy` enum in `SchedulerService`.
enum ScheduleSetBy: Int, Codable, Sendable {
    case unknown = 0
    case app = 1
    case hmi = 2
    case cloud = 3

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .app: return L10n.text("App")
        case .hmi: return L10n.text("Car display")
        case .cloud: return L10n.text("Cloud")
        }
    }
}
