import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The owner's answer to "whose charge was this?", stored beside the charger's figures.
///
/// The answer lives on the row that holds the session key, so a repeated import finds the key,
/// refreshes the figures and leaves the answer alone. Assigning a session to a car that already
/// recorded the same charge joins the two rows, so the energy is counted once. The fields the join
/// drops are kept here for undo.
private struct WallboxOwnerChoice: Codable {
    var priorAttribution: String?
    /// Set when the session was joined to the car's own row and its first row was removed.
    var absorbed: AbsorbedRow?

    struct AbsorbedRow: Codable {
        var id: String
        var startSoc: Double
        var endSoc: Double?
        var locationName: String?
        var createdAt: Date
    }
}

extension ChargingSessionLedger {
    /// Charger sessions no car could be matched to, and those the owner has already settled.
    func wallboxSessionsForReview(limit: Int = 30) -> [HistoricalChargingSession] {
        (try? sql.readQuery(sql: """
            SELECT \(Self.chargingSessionColumns) FROM charging_sessions
            WHERE wallbox_session_key IS NOT NULL AND (vin = '' OR wallbox_owner_choice IS NOT NULL)
            ORDER BY wallbox_owner_choice IS NOT NULL, started_at DESC LIMIT ?;
            """) { stmt in
            try stmt.bindInt64(Int64(limit), at: 1)
        } process: { try Self.sessionRows($0) }) ?? []
    }

    /// Records the owner's answer. A `nil` car means a guest. Returns whether anything was written.
    @discardableResult
    func settleWallboxSession(rowID: String, vin: String?) -> Bool {
        var written = false
        logOnFailure("wallbox session assignment") {
            written = try sql.withTransaction { try settle(rowID: rowID, vin: vin) }
        }
        return written
    }

    /// Puts a settled session back among the unassigned ones, with the figures it holds now.
    @discardableResult
    func undoWallboxSettlement(rowID: String) -> Bool {
        var written = false
        logOnFailure("wallbox session assignment undo") {
            written = try sql.withTransaction { try undoSettlement(rowID: rowID) }
        }
        return written
    }

    private func settle(rowID: String, vin: String?) throws -> Bool {
        guard let row = try unsettledRow(rowID) else { return false }
        var choice = WallboxOwnerChoice(priorAttribution: row.attribution)
        guard let vin else {
            try writeChoice(choice, attribution: WallboxAttribution.ownerGuest, vin: "", rowID: rowID)
            return true
        }
        guard !vin.isEmpty else { return false }

        let candidate = HomeChargingSessionCandidate(key: "", keyKind: .history, chargerID: "", startedAt: row.start,
                                                     endedAt: row.end, energyKwh: 0, energySource: "", measuredAt: row.end)
        let own = observedVehicleSessions(from: row.start, to: row.end)
            .filter { $0.vin == vin && HomeSessionAttribution.overlapFraction(candidate: candidate, session: $0) >= HomeSessionAttribution.requiredOverlap }
            .max { HomeSessionAttribution.overlapSeconds(candidate: candidate, session: $0)
                < HomeSessionAttribution.overlapSeconds(candidate: candidate, session: $1) }
        guard let own, try !holdsWallboxSession(own.id) else {
            try writeChoice(choice, attribution: WallboxAttribution.ownerAssigned, vin: vin, rowID: rowID)
            return true
        }
        choice.absorbed = row.absorbed
        try moveWallboxColumns(from: rowID, to: own.id)
        try run("UPDATE session_attachments SET session_id = ?, vin = ? WHERE session_id = ?;") {
            try $0.bindText(own.id, at: 1)
            try $0.bindText(vin, at: 2)
            try $0.bindText(rowID, at: 3)
        }
        try run("DELETE FROM charging_sessions WHERE id = ?;") { try $0.bindText(rowID, at: 1) }
        try writeChoice(choice, attribution: WallboxAttribution.ownerAssigned, vin: vin, rowID: own.id)
        return true
    }

    private func undoSettlement(rowID: String) throws -> Bool {
        let stored = try sql.query(sql: "SELECT wallbox_owner_choice FROM charging_sessions WHERE id = ?;") { stmt in
            try stmt.bindText(rowID, at: 1)
        } process: { stmt -> String? in
            try stmt.stepOrThrow() ? stmt.columnText(at: 0) : nil
        }
        guard let stored, let choice = try? JSONDecoder().decode(WallboxOwnerChoice.self, from: Data(stored.utf8)) else { return false }
        guard let absorbed = choice.absorbed else {
            try run("""
                UPDATE charging_sessions SET vin = '', wallbox_attribution = ?, wallbox_owner_choice = NULL WHERE id = ?;
                """) { stmt in
                try stmt.bindText(choice.priorAttribution, at: 1)
                try stmt.bindText(rowID, at: 2)
            }
            return true
        }
        try run("""
            INSERT INTO charging_sessions (
                id, vin, started_at, ended_at, start_soc, end_soc, energy_delivered_kwh, peak_power_kw,
                average_power_kw, location_name, created_at, lifecycle_state, completion_reason, energy_source,
                confidence, summary_version, pending_stop_count, last_observed_at
            )
            SELECT ?, '', wallbox_started_at, wallbox_ended_at, ?, ?, 0.0, COALESCE(wallbox_peak_kw, 0),
                   0.0, ?, ?, 'completed', 'stopped', 'wallbox_only', 'medium', 2, 0, wallbox_ended_at
            FROM charging_sessions WHERE id = ?;
            """) { stmt in
            try stmt.bindText(absorbed.id, at: 1)
            try stmt.bindDouble(absorbed.startSoc, at: 2)
            try stmt.bindDouble(absorbed.endSoc, at: 3)
            try stmt.bindText(absorbed.locationName, at: 4)
            try stmt.bindDate(absorbed.createdAt, at: 5)
            try stmt.bindText(rowID, at: 6)
        }
        try moveWallboxColumns(from: rowID, to: absorbed.id)
        try run("UPDATE charging_sessions SET wallbox_attribution = ? WHERE id = ?;") { stmt in
            try stmt.bindText(choice.priorAttribution, at: 1)
            try stmt.bindText(absorbed.id, at: 2)
        }
        return true
    }

    // MARK: - Rows

    private struct UnsettledRow {
        var start: Date
        var end: Date
        var attribution: String?
        var absorbed: WallboxOwnerChoice.AbsorbedRow
    }

    private func unsettledRow(_ id: String) throws -> UnsettledRow? {
        try sql.query(sql: """
            SELECT COALESCE(wallbox_started_at, started_at), COALESCE(wallbox_ended_at, ended_at, started_at),
                   wallbox_attribution, start_soc, end_soc, location_name, created_at
            FROM charging_sessions
            WHERE id = ? AND vin = '' AND wallbox_session_key IS NOT NULL AND wallbox_owner_choice IS NULL;
            """) { stmt in
            try stmt.bindText(id, at: 1)
        } process: { stmt -> UnsettledRow? in
            guard try stmt.stepOrThrow(), let start = stmt.columnDate(at: 0), let end = stmt.columnDate(at: 1) else { return nil }
            return UnsettledRow(start: start, end: end, attribution: stmt.columnText(at: 2),
                                absorbed: .init(id: id, startSoc: stmt.columnDouble(at: 3) ?? -1, endSoc: stmt.columnDouble(at: 4),
                                                locationName: stmt.columnText(at: 5), createdAt: stmt.columnDate(at: 6) ?? end))
        }
    }

    private func holdsWallboxSession(_ id: String) throws -> Bool {
        try sql.query(sql: "SELECT 1 FROM charging_sessions WHERE id = ? AND wallbox_session_key IS NOT NULL;") { stmt in
            try stmt.bindText(id, at: 1)
        } process: { try $0.stepOrThrow() }
    }

    private func writeChoice(_ choice: WallboxOwnerChoice, attribution: String, vin: String, rowID: String) throws {
        let text = String(decoding: try JSONEncoder().encode(choice), as: UTF8.self)
        try run("UPDATE charging_sessions SET vin = ?, wallbox_attribution = ?, wallbox_owner_choice = ? WHERE id = ?;") { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindText(attribution, at: 2)
            try stmt.bindText(text, at: 3)
            try stmt.bindText(rowID, at: 4)
        }
    }

    /// Everything the charger measured, except the session key, which is unique and moves last.
    private static let measurementColumns = [
        "wallbox_charger_id", "wallbox_key_kind", "wallbox_energy_kwh", "wallbox_energy_source", "wallbox_measured_at",
        "wallbox_started_at", "wallbox_ended_at", "wallbox_peak_kw", "wallbox_intervals", "wallbox_cost",
        "wallbox_partial_cost", "wallbox_cost_method", "wallbox_price_source", "wallbox_cost_assumptions",
        "wallbox_missing_kwh", "wallbox_currency", "wallbox_start_reason", "wallbox_stop_reason", "wallbox_attribution"
    ]

    private func moveWallboxColumns(from source: String, to target: String) throws {
        let key = try sql.query(sql: "SELECT wallbox_session_key FROM charging_sessions WHERE id = ?;") { stmt in
            try stmt.bindText(source, at: 1)
        } process: { stmt -> String? in try stmt.stepOrThrow() ? stmt.columnText(at: 0) : nil }
        let columns = Self.measurementColumns.joined(separator: ", ")
        try run("UPDATE charging_sessions SET (\(columns)) = (SELECT \(columns) FROM charging_sessions WHERE id = ?) WHERE id = ?;") { stmt in
            try stmt.bindText(source, at: 1)
            try stmt.bindText(target, at: 2)
        }
        let cleared = Self.measurementColumns.map { "\($0) = NULL" }.joined(separator: ", ")
        try run("UPDATE charging_sessions SET \(cleared), wallbox_session_key = NULL, wallbox_owner_choice = NULL WHERE id = ?;") { stmt in
            try stmt.bindText(source, at: 1)
        }
        try run("UPDATE charging_sessions SET wallbox_session_key = ? WHERE id = ?;") { stmt in
            try stmt.bindText(key, at: 1)
            try stmt.bindText(target, at: 2)
        }
    }

    private func run(_ statement: String, _ bind: (SQLiteStatement) throws -> Void) throws {
        try sql.query(sql: statement) { stmt in
            try bind(stmt)
            try stmt.executeUpdate()
        } process: { _ in }
    }
}
