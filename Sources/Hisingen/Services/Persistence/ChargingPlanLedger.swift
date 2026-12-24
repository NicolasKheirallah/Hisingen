import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Owns `charging_plan_records`: the planner's own plans and their results.
final class ChargingPlanLedger: @unchecked Sendable {
    private let db: SQLiteDatabase
    private let logger = AppLog.logger("database")
    init(sql: SQLiteDatabase) { self.db = sql }

    func insert(_ record: ChargingPlanRecord) {
        write(record, sql: """
            INSERT OR IGNORE INTO charging_plan_records (state, payload, vin, created_at, id) VALUES (?, ?, ?, ?, ?);
            """)
    }

    /// Changes a stored record only. One that was erased while its plan was running stays erased.
    func update(_ record: ChargingPlanRecord) {
        write(record, sql: """
            UPDATE charging_plan_records SET state = ?, payload = ?, vin = ?, created_at = ? WHERE id = ?;
            """)
    }

    private func write(_ record: ChargingPlanRecord, sql: String) {
        do {
            let payload = try JSONEncoder().encode(record)
            try db.query(sql: sql) { stmt in
                try stmt.bindText(record.state.rawValue, at: 1)
                try stmt.bindBlob(payload, at: 2)
                try stmt.bindText(record.vin, at: 3)
                try stmt.bindDate(record.createdAt, at: 4)
                try stmt.bindText(record.id.uuidString, at: 5)
                try stmt.executeUpdate()
            } process: { _ in }
        } catch {
            logger.error("Could not persist a charging plan record: \(error, privacy: .public)")
        }
    }

    func active() -> [ChargingPlanRecord] {
        read("SELECT payload FROM charging_plan_records WHERE state = 'active' ORDER BY created_at;") { _ in }
    }

    /// Newest first.
    func records(for vin: String, limit: Int = 200) -> [ChargingPlanRecord] {
        read("SELECT payload FROM charging_plan_records WHERE vin = ? ORDER BY created_at DESC LIMIT ?;") { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
            try stmt.bindInt64(Int64(limit), at: 2)
        }
    }

    private func read(_ sql: String, bind: (SQLiteStatement) throws -> Void) -> [ChargingPlanRecord] {
        let blobs: [Data] = (try? db.readQuery(sql: sql, bindings: bind) { stmt in
            var rows: [Data] = []
            while try stmt.stepOrThrow() { if let blob = stmt.columnBlob(at: 0) { rows.append(blob) } }
            return rows
        }) ?? []
        return blobs.compactMap { try? JSONDecoder().decode(ChargingPlanRecord.self, from: $0) }
    }
}
