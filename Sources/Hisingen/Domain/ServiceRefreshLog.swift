import Foundation
@testable import HisingenSupport

/// Why one provider service returned nothing. Only what the provider stated: a missing resource
/// does not say whether the cause is the market, the model or an outage.
enum ServiceFailureCause: String, Codable, Sendable {
    case region
    case missingPermission
    case notFound
    case temporary
    case unknown

    var title: String {
        switch self {
        case .region: return L10n.text("Not offered in this car’s market")
        case .missingPermission: return L10n.text("Permission missing")
        case .notFound: return L10n.text("No data for this car")
        case .temporary: return L10n.text("Temporarily unavailable")
        case .unknown: return L10n.text("No answer")
        }
    }

    var explanation: String {
        switch self {
        case .region: return L10n.text("The provider says this service is not offered where the car is registered.")
        case .missingPermission: return L10n.text("The sign-in does not include this data. Sign in again in Settings and allow it.")
        case .notFound: return L10n.text("The provider has no data for this car here and gives no reason. Other services keep working.")
        case .temporary: return L10n.text("The service failed. Hisingen tries again automatically.")
        case .unknown: return L10n.text("The last refresh returned nothing and no reason was given.")
        }
    }
}

/// One provider service that failed while the rest of the refresh went through.
struct ProviderServiceFailure: Codable, Equatable, Sendable, Identifiable {
    let feature: AppFeature
    let service: String
    let label: String
    let cause: ServiceFailureCause

    var id: String { service }
}

/// When each part of the snapshot last answered, and what it said the time before.
///
/// Values survive a failed refresh by being carried forward, so the snapshot alone cannot say how
/// old they are or that a service keeps failing. This record can, and it is stored with the
/// snapshot so a relaunch does not reset it.
struct ServiceRefreshLog: Codable, Equatable, Sendable {
    struct Record: Codable, Equatable, Sendable {
        var lastSuccess: Date?
        var failingSince: Date?
        var cause: ServiceFailureCause?
        /// The values at the good refresh before the latest good one.
        var baseline: Baseline?
    }

    struct Baseline: Codable, Equatable, Sendable {
        var at: Date
        var battery: Double?
        var rangeKm: Int?
        var charging: ChargingState?
        var odometerKm: Int?
        var isLocked: Bool?
        var open: [VehicleOpening]?
        var warnings: [VehicleWarning]?
        var softwareVersion: String?
    }

    struct Change: Equatable, Sendable, Identifiable {
        let id: String
        let title: String
        let summary: String
        let since: Date
    }

    var records: [AppFeature: Record] = [:]

    /// The parts of the snapshot with their own service behind them.
    static let tracked: [AppFeature] = [
        .chargingDetails, .vehicleHealth, .exteriorStatus, .tyreAndWarnings, .climateStatus,
        .tripMeters, .vehicleLocation, .softwareUpdates
    ]

    /// Folds one refresh in. `previous` is the snapshot shown until now, whose values are the last
    /// good ones for every service that answered then.
    static func merging(incoming: VehicleState, previous: VehicleState?, policy: SnapshotMergePolicy) -> ServiceRefreshLog {
        var log = previous?.freshness.serviceLog ?? ServiceRefreshLog()
        let causes = Dictionary((incoming.providerReport?.serviceFailures ?? []).map { ($0.feature, $0.cause) },
                                uniquingKeysWith: { first, _ in first })
        for feature in tracked where policy.features.contains(feature) && policy.wasRefreshed(feature) {
            var record = log.records[feature] ?? Record()
            if answered(incoming, feature), !policy.failedFeatures.contains(feature) {
                if let previous, let last = record.lastSuccess {
                    record.baseline = Baseline(previous, feature: feature, at: last)
                }
                record.lastSuccess = policy.fetchedAt
                record.failingSince = nil
                record.cause = nil
            } else {
                record.failingSince = record.failingSince ?? policy.fetchedAt
                record.cause = causes[feature] ?? .unknown
            }
            log.records[feature] = record
        }
        log.records = log.records.filter { policy.features.contains($0.key) }
        return log
    }

    private static func answered(_ state: VehicleState, _ feature: AppFeature) -> Bool {
        switch feature {
        case .chargingDetails: return state.energy.batteryPercentage != nil || state.energy.rangeKm != nil
        case .vehicleHealth: return state.maintenance.odometerKm != nil || state.maintenance.service.daysToService != nil
        default: return state.hasRetainedValue(for: feature)
        }
    }

    /// What differs between the last good refresh and the one before it, service by service.
    func changes(to state: VehicleState, unit: DistanceUnit) -> [Change] {
        var changes: [Change] = []
        for feature in Self.tracked {
            guard let record = records[feature], let latest = record.lastSuccess, let old = record.baseline else { continue }
            let new = Baseline(state, feature: feature, at: latest)
            func add(_ id: String, _ title: String, _ before: String?, _ after: String?) {
                guard let before, let after, before != after else { return }
                changes.append(Change(id: id, title: title, summary: L10n.format("%@ to %@", before, after), since: old.at))
            }
            add("battery", L10n.text("Battery"), old.battery.map { Format.percent($0) }, new.battery.map { Format.percent($0) })
            add("range", L10n.text("Range"), old.rangeKm.map { Format.distance(km: $0, unit: unit) },
                new.rangeKm.map { Format.distance(km: $0, unit: unit) })
            add("charging", L10n.text("Charging"), old.charging?.displayName, new.charging?.displayName)
            add("odometer", L10n.text("Odometer"), old.odometerKm.map { Format.distance(km: $0, unit: unit) },
                new.odometerKm.map { Format.distance(km: $0, unit: unit) })
            add("lock", L10n.text("Locks"), old.isLocked.map(Self.lockText), new.isLocked.map(Self.lockText))
            add("openings", L10n.text("Doors & Openings"), old.open.map { Self.list($0.map(\.displayName)) },
                new.open.map { Self.list($0.map(\.displayName)) })
            add("warnings", L10n.text("Warnings"), old.warnings.map { Self.list($0.map(\.displayName)) },
                new.warnings.map { Self.list($0.map(\.displayName)) })
            add("software", L10n.text("Software"), old.softwareVersion, new.softwareVersion)
        }
        return changes
    }

    private static func lockText(_ locked: Bool) -> String { locked ? L10n.text("Locked") : L10n.text("Unlocked") }
    private static func list(_ names: [String]) -> String {
        names.isEmpty ? L10n.text("None") : names.sorted().joined(separator: ", ")
    }
}

extension ServiceRefreshLog.Baseline {
    init(_ state: VehicleState, feature: AppFeature, at: Date) {
        self.init(at: at)
        switch feature {
        case .chargingDetails:
            battery = state.energy.batteryPercentage
            rangeKm = state.energy.rangeKm
            charging = state.energy.chargingState.isRecognised ? state.energy.chargingState : nil
        case .vehicleHealth: odometerKm = state.maintenance.odometerKm
        case .exteriorStatus:
            isLocked = state.exteriorStatus?.isLocked
            open = state.exteriorStatus.map { $0.itemsNeedingAttention }
        case .tyreAndWarnings: warnings = state.maintenance.details.map { $0.warnings }
        case .softwareUpdates: softwareVersion = state.softwareInfo?.installedVersion
        default: break
        }
    }
}
