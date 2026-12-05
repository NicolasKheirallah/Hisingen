import Foundation
@testable import HisingenSupport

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
