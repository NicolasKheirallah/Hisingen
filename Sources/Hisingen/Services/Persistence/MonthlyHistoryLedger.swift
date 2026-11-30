import Foundation

struct MonthlyHistoryLedger: Sendable {
    let sql: SQLiteDatabase

    static let schema = """
        CREATE TABLE IF NOT EXISTS monthly_vehicle_rollups (
            vin TEXT NOT NULL,
            month TEXT NOT NULL,
            payload BLOB NOT NULL,
            PRIMARY KEY (vin, month)
        );
        CREATE TABLE IF NOT EXISTS monthly_odometer_anchors (
            vin TEXT NOT NULL PRIMARY KEY,
            archived_before REAL NOT NULL,
            odometer_km REAL NOT NULL
        );
        """

    private struct Key: Hashable {
        let vin: String
        let month: String
    }

    private struct OdometerAnchor {
        let archivedBefore: Date
        let distanceKm: Double
    }

    func months(for vin: String) throws -> [MonthlyVehicleRollup] {
        guard !vin.normalizedVIN.isEmpty else { return [] }
        return try sql.withTransaction(writing: false) { try readMonths(vin: vin) }
    }

    func readMonths(vin: String) throws -> [MonthlyVehicleRollup] {
        var months = try storedMonths(vin: vin)
        try accumulateTelemetry(vin: vin, before: nil, into: &months)
        try accumulateCharging(vin: vin, before: nil, into: &months)
        return months.values.sorted { $0.month < $1.month }
    }

    func archivedMonths() throws -> [MonthlyVehicleRollup] {
        try storedMonths(vin: nil).values.sorted { ($0.vin, $0.month) < ($1.vin, $1.month) }
    }

    /// The caller deletes exactly these source rows in the same transaction.
    func archive(telemetryBefore: Date?, chargingBefore: Date?) throws {
        var additions: [Key: MonthlyVehicleRollup] = [:]
        if let telemetryBefore {
            let anchors = try accumulateTelemetry(vin: nil, before: telemetryBefore, into: &additions)
            for (vin, odometer) in anchors {
                try sql.query(sql: """
                    INSERT INTO monthly_odometer_anchors (vin, archived_before, odometer_km)
                    VALUES (?, ?, ?)
                    ON CONFLICT (vin) DO UPDATE SET
                        archived_before = excluded.archived_before, odometer_km = excluded.odometer_km;
                    """) { stmt in
                    try stmt.bindText(vin, at: 1)
                    try stmt.bindDate(telemetryBefore, at: 2)
                    try stmt.bindDouble(odometer, at: 3)
                    try stmt.executeUpdate()
                } process: { _ in }
            }
        }
        if let chargingBefore {
            try accumulateCharging(vin: nil, before: chargingBefore, into: &additions)
        }
        guard !additions.isEmpty else { return }

        let existing = try storedMonths(vin: nil)
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        for (key, addition) in additions {
            var month = existing[key] ?? MonthlyVehicleRollup(vin: key.vin, month: key.month)
            month.accumulate(addition)
            let payload = try encoder.encode(month)
            try sql.query(sql: """
                INSERT INTO monthly_vehicle_rollups (vin, month, payload) VALUES (?, ?, ?)
                ON CONFLICT (vin, month) DO UPDATE SET payload = excluded.payload;
                """) { stmt in
                try stmt.bindText(key.vin, at: 1)
                try stmt.bindText(key.month, at: 2)
                try stmt.bindBlob(payload, at: 3)
                try stmt.executeUpdate()
            } process: { _ in }
        }
    }

    private func storedMonths(vin: String?) throws -> [Key: MonthlyVehicleRollup] {
        let filter = vin == nil ? "" : " WHERE vin = ?"
        let decoder = JSONDecoder()
        return try sql.query(sql: "SELECT vin, month, payload FROM monthly_vehicle_rollups\(filter);") { stmt in
            if let vin { try stmt.bindText(vin, at: 1) }
        } process: { stmt in
            var months: [Key: MonthlyVehicleRollup] = [:]
            while try stmt.stepOrThrow() {
                guard let vin = stmt.columnText(at: 0), let key = stmt.columnText(at: 1),
                      let payload = stmt.columnBlob(at: 2) else {
                    throw SQLiteError.stepExecution("Missing monthly history row")
                }
                let month = try decoder.decode(MonthlyVehicleRollup.self, from: payload)
                guard month.vin == vin, month.month == key else {
                    throw SQLiteError.stepExecution("Monthly history row does not match its key")
                }
                months[Key(vin: vin, month: key)] = month
            }
            return months
        }
    }

    private func storedAnchors(vin: String?) throws -> [String: OdometerAnchor] {
        let filter = vin == nil ? "" : " WHERE vin = ?"
        return try sql.query(sql: "SELECT vin, archived_before, odometer_km FROM monthly_odometer_anchors\(filter);") { stmt in
            if let vin { try stmt.bindText(vin, at: 1) }
        } process: { stmt in
            var anchors: [String: OdometerAnchor] = [:]
            while try stmt.stepOrThrow() {
                if let vin = stmt.columnText(at: 0), let boundary = stmt.columnDate(at: 1),
                   let distance = stmt.columnDouble(at: 2) {
                    anchors[vin] = OdometerAnchor(archivedBefore: boundary, distanceKm: distance)
                }
            }
            return anchors
        }
    }

    @discardableResult
    private func accumulateTelemetry(
        vin: String?, before cutoff: Date?, into months: inout [Key: MonthlyVehicleRollup]
    ) throws -> [String: Double] {
        let anchors = try storedAnchors(vin: vin)
        let filter = Self.filters(vin: vin, cutoff: cutoff, dateColumn: "timestamp")
        return try sql.query(sql: """
            SELECT vin, timestamp, odometer_km, ambient_temp_c
            FROM telemetry_logs\(filter) ORDER BY vin, timestamp, id;
            """) { stmt in
            try Self.bind(vin: vin, cutoff: cutoff, to: stmt)
        } process: { stmt in
            var newestOdometer: [String: Double] = [:]
            while try stmt.stepOrThrow() {
                if cutoff == nil { try Task.checkCancellation() }
                guard let vin = stmt.columnText(at: 0), let timestamp = stmt.columnDate(at: 1) else { continue }
                let anchor = anchors[vin]
                let previous = newestOdometer[vin] ?? anchor?.distanceKm
                let temperature = stmt.columnDouble(at: 3).flatMap { $0.isFinite ? $0 : nil }
                var distance: Double?
                // Late samples before a committed boundary cannot rebuild already archived deltas.
                if let odometer = stmt.columnDouble(at: 2), timestamp >= (anchor?.archivedBefore ?? .distantPast),
                   HistoryInsights.plausibleOdometer(odometer, following: previous) {
                    newestOdometer[vin] = odometer
                    if let previous, odometer >= previous { distance = odometer - previous }
                }
                guard temperature != nil || distance != nil else { continue }
                let key = Key(vin: vin, month: MonthlyVehicleRollup.monthKey(for: timestamp))
                var month = months[key] ?? MonthlyVehicleRollup(vin: key.vin, month: key.month)
                if let distance { month.distanceKm = (month.distanceKm ?? 0) + distance }
                if let temperature {
                    month.temperatureSum += temperature
                    month.temperatureCount += 1
                }
                months[key] = month
            }
            return newestOdometer
        }
    }

    private func accumulateCharging(
        vin: String?, before cutoff: Date?, into months: inout [Key: MonthlyVehicleRollup]
    ) throws {
        let filters = Self.filters(vin: vin, cutoff: cutoff, dateColumn: "started_at")
        let predicate = ChargingSessionLedger.finishedHistoryPredicate
        let whereClause = filters.isEmpty ? " WHERE \(predicate)" : "\(filters) AND \(predicate)"
        let sessions = try sql.query(sql: """
            SELECT \(ChargingSessionLedger.chargingSessionColumns) FROM charging_sessions\(whereClause)
            ORDER BY vin, started_at, id;
            """) { stmt in
            try Self.bind(vin: vin, cutoff: cutoff, to: stmt)
        } process: { try ChargingSessionLedger.sessionRows($0) }
        for session in sessions {
            if cutoff == nil { try Task.checkCancellation() }
            let key = Key(vin: session.vin, month: MonthlyVehicleRollup.monthKey(for: session.startedAt))
            months[key, default: MonthlyVehicleRollup(vin: key.vin, month: key.month)].add(session)
        }
    }

    private static func filters(vin: String?, cutoff: Date?, dateColumn: String) -> String {
        let parts = [vin == nil ? nil : "vin = ?", cutoff == nil ? nil : "\(dateColumn) < ?"].compactMap { $0 }
        return parts.isEmpty ? "" : " WHERE " + parts.joined(separator: " AND ")
    }

    private static func bind(vin: String?, cutoff: Date?, to stmt: SQLiteStatement) throws {
        if let vin { try stmt.bindText(vin, at: 1) }
        if let cutoff { try stmt.bindDate(cutoff, at: vin == nil ? 1 : 2) }
    }
}
