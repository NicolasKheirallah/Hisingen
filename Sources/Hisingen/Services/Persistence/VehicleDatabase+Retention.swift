import Foundation
@testable import HisingenDomain

extension VehicleDatabase {
    /// Error-reporting variant used by Settings so success is only shown after the
    /// transaction and compaction both finish.
    func pruneHistoricalSamplesOrThrow(olderThanDays: Int = 90) throws {
        let cutoff = Date().addingTimeInterval(-Double(olderThanDays * 86400))
        try db.withTransaction {
            try archiveDistance(before: cutoff)
            try db.query(sql: "DELETE FROM charging_samples WHERE timestamp < ?;") { stmt in
                try stmt.bindDate(cutoff, at: 1)
                try stmt.executeUpdate()
            } process: { _ in }
            try db.query(sql: "DELETE FROM telemetry_logs WHERE timestamp < ?;") { stmt in
                try stmt.bindDate(cutoff, at: 1)
                try stmt.executeUpdate()
            } process: { _ in }
        }
        try vacuumOrThrow()
    }

    /// Whether a prune pass ends with a full-file rewrite.
    enum VacuumPolicy: Sendable {
        /// Interactive maintenance: the reader asked for compaction and sees its result.
        case always
        /// The unattended weekly pass: `VACUUM` holds the one writer lock for the whole rewrite,
        /// so it only runs once enough of the file is free space to repay that stall.
        case whenFragmented
    }

    /// Free pages are worth a rewrite once they make up a quarter of the file or 16 MB.
    private static let fragmentedFreeFraction = 0.25
    private static let fragmentedFreeBytes: Int64 = 16 * 1_024 * 1_024

    /// True when the free-page share of the file justifies a `VACUUM`. Unreadable counters
    /// answer `false`: skipping one compaction costs disk space, a needless one costs a stall.
    func isFragmentedEnoughToVacuum() -> Bool {
        func pragma(_ name: String) -> Int64? {
            try? db.query(sql: "PRAGMA \(name);") { _ in } process: { stmt -> Int64? in
                try stmt.stepOrThrow() ? stmt.columnInt64(at: 0) : nil
            }
        }
        guard let free = pragma("freelist_count"), let total = pragma("page_count"),
              let pageSize = pragma("page_size"), total > 0, free > 0 else { return false }
        return Double(free) / Double(total) >= Self.fragmentedFreeFraction
            || free * pageSize >= Self.fragmentedFreeBytes
    }

    /// The horizon the storage card states next to the sample-retention picker, so the two
    /// numbers the reader compares come from one place.
    static let sessionRetentionDays = 730

    /// Battery health is written only when the reading changes and holds no position, and its whole
    /// value is the slope over the life of the car, so it is kept for ten years.
    static let batteryHealthRetentionDays = 3_650

    /// How long a cached snapshot or charging baseline may answer. The snapshot read and the
    /// store's baseline read and pruning pass all use this one figure.
    static let cacheRetention: TimeInterval = 7 * 24 * 60 * 60

    /// Bounds growth of the tables that previously had no retention path at all (manual or
    /// automatic) – `charging_sessions`, `battery_health_history`, `remote_commands_log`,
    /// and the per-hour `connectivity_history`/`cabin_climate_history` heartbeats. Defaults
    /// are deliberately longer than `pruneHistoricalSamples`'s 90 days: the session/health/
    /// audit rows are low-volume summaries (one per charge, one per command, health is
    /// change-gated), so there's little storage pressure to justify discarding a user's
    /// longer-term charging or health history as aggressively as the high-volume samples.
    /// `sampleRetentionDays` is opt-in: when set, `charging_samples` and `telemetry_logs` are
    /// pruned to that horizon too (the Settings retention picker). The one VACUUM at the end
    /// covers every table in the pass.
    func pruneAgedHistoryOrThrow(
        chargingSessionsOlderThanDays: Int = VehicleDatabase.sessionRetentionDays,
        batteryHealthOlderThanDays: Int = VehicleDatabase.batteryHealthRetentionDays,
        commandAuditsOlderThanDays: Int = 180,
        airQualityOlderThanDays: Int = 365,
        tyrePressureOlderThanDays: Int = 365,
        warningEventsOlderThanDays: Int = 365,
        connectivityOlderThanDays: Int = 180,
        cabinClimateOlderThanDays: Int = 180,
        vehicleImagesOlderThanDays: Int = 120,
        vehicleImagesHardCap: Int = 24,
        tripTagsOlderThanDays: Int = 365,
        sampleRetentionDays: Int? = nil,
        ratePolicy: ElectricityRatePolicy = .fixed,
        vacuum: VacuumPolicy = .always
    ) throws {
        let now = Date()
        func cutoff(_ days: Int) -> Date { now.addingTimeInterval(-Double(days * 86400)) }
        // Sessions leave their monthly totals behind; `ratePolicy` prices them as History does today.
        let agedCharging = try chargingTotals(before: cutoff(chargingSessionsOlderThanDays), policy: ratePolicy)
        var cutoffs: [(sql: String, column: String, days: Int)] = [
            ("DELETE FROM charging_sessions WHERE started_at < ?;", "started_at", chargingSessionsOlderThanDays),
            ("DELETE FROM charging_plan_records WHERE created_at < ?;", "created_at", chargingSessionsOlderThanDays),
            ("DELETE FROM battery_health_history WHERE timestamp < ?;", "timestamp", batteryHealthOlderThanDays),
            ("DELETE FROM remote_commands_log WHERE executed_at < ?;", "executed_at", commandAuditsOlderThanDays),
            ("DELETE FROM vehicle_activity WHERE timestamp < ?;", "timestamp", commandAuditsOlderThanDays),
            ("DELETE FROM air_quality_history WHERE timestamp < ?;", "timestamp", airQualityOlderThanDays),
            ("DELETE FROM tyre_pressure_history WHERE timestamp < ?;", "timestamp", tyrePressureOlderThanDays),
            // Only closed episodes age out. An open one is still true of the car, and dropping it
            // would make the next report open a second episode with a later start.
            ("DELETE FROM vehicle_warning_events WHERE cleared_at IS NOT NULL AND cleared_at < ?;",
             "cleared_at", warningEventsOlderThanDays),
            ("DELETE FROM connectivity_history WHERE timestamp < ?;", "timestamp", connectivityOlderThanDays),
            // Metric readings go after a year at most, and sooner when the sample retention below is
            // shorter. The reader's own session notes live as long as the sessions.
            ("DELETE FROM vehicle_metric_log WHERE metric != 'session_note' AND timestamp < ?;", "timestamp", 365),
            ("DELETE FROM vehicle_metric_log WHERE metric = 'session_note' AND timestamp < ?;", "timestamp", chargingSessionsOlderThanDays),
            ("DELETE FROM cabin_climate_history WHERE timestamp < ?;", "timestamp", cabinClimateOlderThanDays),
            // The render-image cache stores a full-resolution PNG plus a thumbnail per
            // (vin, angle) and was never pruned – it is the single biggest contributor to a
            // multi-megabyte database on accounts that have tried several render angles.
            ("DELETE FROM vehicle_images WHERE updated_at < ?;", "updated_at", vehicleImagesOlderThanDays),
            // A tag outlives its trip once the activity and metric rows the trip was detected from
            // are pruned, and nothing else ever removed it. Tagging a trip refreshes `updated_at`,
            // so only tags untouched for the whole horizon go. A logged trip never ages out, and
            // neither does what the reader wrote about it.
            ("DELETE FROM trip_tags WHERE updated_at < ? AND trip_id NOT LIKE 'logged-%';",
             "updated_at", tripTagsOlderThanDays),
            ("DELETE FROM trip_details WHERE updated_at < ? AND trip_id NOT LIKE 'logged-%';",
             "updated_at", tripTagsOlderThanDays)
        ]
        if let sampleRetentionDays {
            cutoffs += [
                ("DELETE FROM charging_samples WHERE timestamp < ?;", "timestamp", sampleRetentionDays),
                ("DELETE FROM telemetry_logs WHERE timestamp < ?;", "timestamp", sampleRetentionDays),
                ("DELETE FROM vehicle_metric_log WHERE metric != 'session_note' AND timestamp < ?;", "timestamp", sampleRetentionDays)
            ]
        }
        try db.withTransaction {
            if let sampleRetentionDays { try archiveDistance(before: cutoff(sampleRetentionDays)) }
            for (vin, months) in agedCharging {
                for (month, totals) in months { try addMonthlyTotals(totals, vin: vin, month: month) }
            }
            for (sql, _, days) in cutoffs {
                try db.query(sql: sql) { stmt in
                    try stmt.bindDate(cutoff(days), at: 1)
                    try stmt.executeUpdate()
                } process: { _ in }
            }
            // Hard ceiling regardless of age: keep only the most-recently-refreshed rows.
            try db.query(
                sql: "DELETE FROM vehicle_images WHERE rowid NOT IN (SELECT rowid FROM vehicle_images ORDER BY updated_at DESC LIMIT ?);"
            ) { stmt in
                try stmt.bindInt64(Int64(vehicleImagesHardCap), at: 1)
                try stmt.executeUpdate()
            } process: { _ in }
            // A receipt file goes with its session.
            _ = try db.query(
                sql: "DELETE FROM session_attachments WHERE session_id NOT IN (SELECT id FROM charging_sessions);",
                bindings: { try $0.executeUpdate() }, process: { _ in })
        }
        switch vacuum {
        case .always: try vacuumOrThrow()
        case .whenFragmented: if isFragmentedEnoughToVacuum() { try vacuumOrThrow() }
        }
    }
}
