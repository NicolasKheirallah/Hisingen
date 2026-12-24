import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Why a Data Portal call was made. Callers set it for the duration of their work and the
/// portal reads it when it meters the call.
enum DataPortalCause: String, CaseIterable, Sendable {
    case scheduled
    case manual
    case confirmation
    case garage
    case other

    @TaskLocal static var current: DataPortalCause = .other

    var title: String {
        switch self {
        case .scheduled: return L10n.text("Scheduled refresh")
        case .manual: return L10n.text("Manual refresh")
        case .confirmation: return L10n.text("Command confirmation")
        case .garage: return L10n.text("Other cars scan")
        case .other: return L10n.text("Sign-in and other reads")
        }
    }
}

/// Today's Data Portal calls split by car and cause. Cars are stored as the same digest the
/// diagnostic log uses, never as a VIN.
struct DataPortalUsage: Codable, Equatable, Sendable {
    var day: String
    var counts: [String: Int] = [:]

    struct Row: Hashable, Sendable {
        let partition: String
        let cause: DataPortalCause
        let calls: Int
    }

    mutating func record(vin: String?, cause: DataPortalCause, day: String) {
        if day != self.day { self = DataPortalUsage(day: day) }
        let partition = vin.map { APILogPartitionKey.vehicle($0).rawValue } ?? APILogPartitionKey.account.rawValue
        counts["\(partition)|\(cause.rawValue)", default: 0] += 1
    }

    /// Largest first, so the reader sees what spends the allowance.
    var rows: [Row] {
        counts.compactMap { key, calls in
            let parts = key.split(separator: "|", maxSplits: 1).map(String.init)
            guard parts.count == 2, let cause = DataPortalCause(rawValue: parts[1]) else { return nil }
            return Row(partition: parts[0], cause: cause, calls: calls)
        }
        .sorted { ($1.calls, $0.partition, $0.cause.rawValue) < ($0.calls, $1.partition, $1.cause.rawValue) }
    }

    /// What a different scheduled cadence would ask for before the quota day resets, against what
    /// is left of the scheduler's share of the daily limit.
    struct CadencePreview: Equatable, Sendable {
        let wantedReads: Int
        let fittingReads: Int
        var displacedReads: Int { wantedReads - fittingReads }
    }

    static func preview(cadence: TimeInterval, used: Int, secondsUntilReset: TimeInterval,
                        callsPerRefresh: Int = DataPortalQuotaGovernor.callsPerRefresh,
                        dailyLimit: Int = PolestarDataPortalAPI.dailyCallLimit) -> CadencePreview {
        let perRefresh = max(1, callsPerRefresh)
        let budget = Int(Double(dailyLimit) * DataPortalQuotaGovernor.safetyFraction)
        let wanted = Int(max(0, secondsUntilReset) / max(1, cadence)) * perRefresh
        let affordable = max(0, budget - max(0, used)) / perRefresh * perRefresh
        return CadencePreview(wantedReads: wanted, fittingReads: min(wanted, affordable))
    }
}

/// Where today's split is kept. Tests replace the store; the default is the app's own defaults.
enum DataPortalUsageStore {
    private static let key = "polestar_dataportal_usage"
    private static let lock = NSLock()

    static func load(day: String, defaults: UserDefaults = .standard) -> DataPortalUsage {
        lock.withLock { read(day: day, defaults: defaults) }
    }

    static func record(vin: String?, cause: DataPortalCause, day: String, defaults: UserDefaults = .standard) {
        lock.withLock {
            var usage = read(day: day, defaults: defaults)
            usage.record(vin: vin, cause: cause, day: day)
            defaults.set(try? JSONEncoder().encode(usage), forKey: key)
        }
    }

    private static func read(day: String, defaults: UserDefaults) -> DataPortalUsage {
        guard let data = defaults.data(forKey: key),
              let usage = try? JSONDecoder().decode(DataPortalUsage.self, from: data),
              usage.day == day else { return DataPortalUsage(day: day) }
        return usage
    }
}
