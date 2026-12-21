import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Automatic, time-boxed history pruning.
///
/// `VehicleDatabase.pruneAgedHistoryOrThrow(sampleRetentionDays:)` is the only thing that bounds
/// growth of `charging_sessions` / `battery_health_history` / `remote_commands_log` (the manual
/// "Prune Old Samples" Settings action does not touch those tables). Running it at most once
/// per week keeps them bounded without user involvement. The pass also trims
/// `charging_samples` and `telemetry_logs` to the Settings sample retention, deletes across
/// those tables, and VACUUMs when enough of the file is free space (a full-file rewrite that holds
/// the writer lock), so it runs off the main actor.
///
/// A menu-bar app can run for weeks without a relaunch, so the launch check alone left retention
/// idle for the whole session. `startPeriodicChecks` asks again every few hours; the weekly stamp
/// keeps all but one of those asks a no-op.
///
/// Extracted from `AppDelegate.pruneDatabaseIfDue`.
enum HistoryRetention {
    static let automaticInterval: TimeInterval = 7 * 86_400
    private static let lastRunKey = "last_automatic_history_prune"
    /// Same key and allowed values as `PreferencesStore.historySampleRetentionDays`, which is
    /// main-actor isolated and so cannot be read from the detached prune.
    private static let sampleRetentionKey = "history_sample_retention_days"
    private static let allowedSampleRetentionDays = [30, 90, 180, 365]
    private static let defaultSampleRetentionDays = 90
    /// How often a running app re-checks whether the weekly prune is due.
    static let checkInterval: TimeInterval = 6 * 3_600
    /// One prune at a time: a slow pass must not be joined by the next check's pass.
    private static let inFlight = NSLock()
    nonisolated(unsafe) private static var isRunning = false

    private static func beginRun() -> Bool {
        inFlight.lock()
        defer { inFlight.unlock() }
        if isRunning { return false }
        isRunning = true
        return true
    }

    private static func endRun() {
        inFlight.lock()
        isRunning = false
        inFlight.unlock()
    }

    // UserDefaults synchronizes access internally. Keep the injected suite together with
    // the write that crosses the detached task boundary.
    private struct PruneStamp: @unchecked Sendable {
        let defaults: UserDefaults

        func record(_ date: Date) {
            defaults.set(date, forKey: lastRunKey)
        }
    }

    /// The sample retention the Settings picker saved, falling back to the default for unset
    /// or out-of-range values exactly as the preference does.
    static func sampleRetentionDays(defaults: UserDefaults) -> Int {
        let value = defaults.integer(forKey: sampleRetentionKey)
        return allowedSampleRetentionDays.contains(value) ? value : defaultSampleRetentionDays
    }

    /// Prunes aged history if at least `automaticInterval` has elapsed since the last automatic
    /// run. The database work happens in a detached task and the run is stamped only after the
    /// prune succeeded, so a failed pass retries on the next launch instead of skipping
    /// retention for another week. A no-op when not due.
    static func pruneIfDue(
        database: VehicleDatabase,
        defaults: UserDefaults = .standard,
        now: Date = Date(),
        ratePolicy: ElectricityRatePolicy = .fixed
    ) {
        if let last = defaults.object(forKey: lastRunKey) as? Date,
           now.timeIntervalSince(last) < automaticInterval {
            return
        }
        guard beginRun() else { return }
        let stamp = PruneStamp(defaults: defaults)
        let sampleDays = sampleRetentionDays(defaults: defaults)
        Task.detached(priority: .utility) {
            defer { endRun() }
            do {
                try database.pruneAgedHistoryOrThrow(sampleRetentionDays: sampleDays, ratePolicy: ratePolicy, vacuum: .whenFragmented)
                stamp.record(now)
            } catch {
                AppLog.logger("history-retention").error(
                    "Automatic history prune failed; it will retry next launch: \(error, privacy: .public)")
            }
        }
    }

    /// Checks for a due prune now and then every `checkInterval` while the app runs. The caller
    /// keeps the returned timer and invalidates it on quit.
    @MainActor
    static func startPeriodicChecks(
        database: VehicleDatabase, defaults: UserDefaults = .standard,
        ratePolicy: @escaping @MainActor () -> ElectricityRatePolicy
    ) -> Timer {
        pruneIfDue(database: database, defaults: defaults, ratePolicy: ratePolicy())
        let stamp = PruneStamp(defaults: defaults)
        let timer = Timer(timeInterval: checkInterval, repeats: true) { _ in
            // Added to the main run loop below, so the block runs on the main thread.
            MainActor.assumeIsolated {
                pruneIfDue(database: database, defaults: stamp.defaults, ratePolicy: ratePolicy())
            }
        }
        timer.tolerance = checkInterval / 12
        RunLoop.main.add(timer, forMode: .common)
        return timer
    }
}
