import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Adds another Mac's history to this one. What is already here is never replaced by what arrives,
/// and the same file imported twice adds nothing the second time.
extension VehicleDatabase {
    struct CombineReport: Equatable, Sendable {
        struct Conflict: Equatable, Identifiable, Sendable {
            enum Kind: String, Sendable {
                case chargingCost, tripNote, tripPurpose, tripExtra, loggedTrip
            }

            let kind: Kind
            /// When the session or trip started, where that is known.
            let date: Date?
            let id = UUID()

            static func == (a: Conflict, b: Conflict) -> Bool { a.kind == b.kind && a.date == b.date }
        }

        var chargingSessions = 0
        var readings = 0
        var trips = 0
        var tripNotes = 0
        var otherRecords = 0
        var conflicts: [Conflict] = []

        var addsNothing: Bool { chargingSessions + readings + trips + tripNotes + otherRecords == 0 }
    }

    /// Runs the whole combination on a throwaway copy and reports what it would add.
    func previewCombine(from source: URL, passphrase: String? = nil) throws -> CombineReport {
        try withStagedBackup(from: source, passphrase: passphrase) { other, directory, _ in
            let copy = directory.appendingPathComponent("combined.sqlite")
            try db.query(sql: "VACUUM INTO ?;") { statement in
                try statement.bindText(copy.path, at: 1)
                try statement.executeUpdate()
            } process: { _ in }
            let working = try SQLiteDatabase(path: copy.path)
            defer { working.close() }
            return try Self.combine(other, at: directory.appendingPathComponent("history.sqlite"), into: working)
        }
    }

    /// Takes the same `.pre-restore` snapshot as a restore before any page is replaced.
    func combine(from source: URL, passphrase: String? = nil) throws -> CombineReport {
        try withStagedBackup(from: source, passphrase: passphrase) { other, directory, _ in
            let blocked = beginHistoryErase(scope: .everything(.all))
            defer { endHistoryErase(blocked) }
            return try eraseWithHistoryBarrier {
                let snapshot = try writePreRestoreSnapshot(in: directory)
                let working = try SQLiteDatabase(path: snapshot.path)
                defer { working.close() }
                let report = try Self.combine(other, at: directory.appendingPathComponent("history.sqlite"),
                                              into: working)
                guard working.passesQuickCheck() else { throw DatabaseBackupError.invalidBackup }
                if !report.addsNothing {
                    try db.discardUndo()
                    try db.restorePages(from: working)
                }
                return report
            }
        }
    }

    // MARK: - Merge

    /// Caches, sign-in state and settings stay as this Mac has them.
    private static let combineSkippedTables = Set(restorePreservedTables).union([
        "vehicle_snapshots", "charging_baselines", "command_receipts"
    ])
    /// Keyed by trip id, which depends on the readings, so these wait until the readings are in.
    private static let tripKeyedTables = ["trip_details", "trip_tags", "trip_extras"]

    private struct TripKey: Hashable {
        let vin: String
        let id: String
    }

    private static func combine(_ other: SQLiteDatabase, at path: URL,
                                into working: SQLiteDatabase) throws -> CombineReport {
        let file = path.resolvingSymlinksInPath().standardizedFileURL.path
        guard !file.contains("\0"), !file.contains(";"), !file.contains("--") else {
            throw DatabaseBackupError.invalidBackup
        }
        // The source's trips are inferred from its own readings, before anything is rewritten.
        let theirs = try tripRanges(in: other)
        try other.execute(sql: "PRAGMA wal_checkpoint(TRUNCATE);")
        let mine = try tripRanges(in: working)
        try working.execute(sql: "ATTACH DATABASE '\(file.replacingOccurrences(of: "'", with: "''"))' AS other;")
        defer { try? working.execute(sql: "DETACH DATABASE other;") }

        let tables = try strings(working, """
            SELECT name FROM main.sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite!_%' ESCAPE '!'
              AND name IN (SELECT name FROM other.sqlite_schema WHERE type = 'table') ORDER BY name;
            """).filter { !combineSkippedTables.contains($0) }
        var before: [String: Int] = [:]
        for table in tables { before[table] = try count(working, "main.\(table)") }

        var report = CombineReport()
        try working.withTransaction {
            try matchSessions(in: working, report: &report)
            try matchLoggedTrips(in: working, report: &report)
            try dropKnownRows(in: working)
            for table in tables where !tripKeyedTables.contains(table) && table != "monthly_vehicle_rollups" {
                try insert(table, into: working)
            }
            // Judged against this Mac's own rows plus what has just arrived.
            if tables.contains("monthly_vehicle_rollups") { try insert("monthly_vehicle_rollups", into: working) }
        }
        // Read after the commit: reads run on their own connection.
        let merged = try tripRanges(in: working)
        try working.withTransaction {
            for table in tripKeyedTables where tables.contains(table) {
                try rekey("main.\(table)", ranges: mine, onto: merged, in: working)
                try rekey("other.\(table)", ranges: theirs, onto: merged, in: working)
            }
            try settleTripConflicts(in: working, tables: tables, merged: merged, report: &report)
            for table in tripKeyedTables where tables.contains(table) { try insert(table, into: working) }
        }

        for table in tables {
            let added = max(0, try count(working, "main.\(table)") - (before[table] ?? 0))
            switch table {
            case "charging_sessions": report.chargingSessions += added
            case "telemetry_logs": report.readings += added
            case "logged_trips": report.trips += added
            case "trip_details", "trip_tags": report.tripNotes += added
            default: report.otherRecords += added
            }
        }
        return report
    }

    /// Text-keyed tables take rows whose key is new. A table with a numbered id would collide with
    /// the other Mac's numbering, so its rows are compared by everything except that number.
    private static func insert(_ table: String, into working: SQLiteDatabase) throws {
        let theirs = Set(try strings(working, "SELECT name FROM pragma_table_info('\(table)', 'other');"))
        let columns = try strings(working, "SELECT name FROM pragma_table_info('\(table)', 'main') ORDER BY cid;")
            .filter(theirs.contains)
        let numbered = try !strings(working, """
            SELECT name FROM pragma_table_info('\(table)', 'main')
            WHERE name = 'id' AND pk = 1 AND upper(type) = 'INTEGER';
            """).isEmpty
        let kept = numbered ? columns.filter { $0 != "id" } : columns
        let list = kept.joined(separator: ", ")
        if table == "monthly_vehicle_rollups" {
            // A month this Mac still has readings or charges for would otherwise be counted twice.
            let live = ["telemetry_logs": "timestamp", "charging_sessions": "started_at"].map { source, column in
                "AND NOT EXISTS (SELECT 1 FROM main.\(source) l WHERE l.vin = o.vin "
                    + "AND strftime('%Y-%m', l.\(column), 'unixepoch', 'localtime') = o.month)"
            }.joined(separator: " ")
            try working.execute(sql: """
                INSERT OR IGNORE INTO main.\(table) (\(list)) SELECT \(list) FROM other.\(table) AS o WHERE 1 \(live);
                """)
            return
        }
        guard numbered else {
            try working.execute(sql: "INSERT OR IGNORE INTO main.\(table) (\(list)) SELECT \(list) FROM other.\(table);")
            return
        }
        // `=` on the indexed pair keeps this from scanning the table once per arriving row.
        let same = kept.map { column in
            column == "vin" || column == "timestamp" ? "m.\(column) = o.\(column)" : "m.\(column) IS o.\(column)"
        }.joined(separator: " AND ")
        try working.execute(sql: """
            INSERT INTO main.\(table) (\(list)) SELECT \(list) FROM other.\(table) AS o
            WHERE NOT EXISTS (SELECT 1 FROM main.\(table) AS m WHERE \(same));
            """)
    }

    /// Two Macs watching one car record the same charge under different ids.
    private static func matchSessions(in working: SQLiteDatabase, report: inout CombineReport) throws {
        try working.execute(sql: """
            CREATE TEMP TABLE session_map AS
            SELECT theirs, mine FROM (
                SELECT o.id AS theirs, m.id AS mine,
                       ROW_NUMBER() OVER (PARTITION BY o.id ORDER BY (m.id = o.id) DESC, m.started_at) AS pick
                FROM other.charging_sessions o
                JOIN main.charging_sessions m ON
                    m.wallbox_session_key = o.wallbox_session_key
                    OR (m.vin = o.vin AND (
                        m.id = o.id OR m.started_at = o.started_at OR (
                            o.started_at < COALESCE(m.ended_at, m.started_at)
                            AND m.started_at < COALESCE(o.ended_at, o.started_at))))
            ) WHERE pick = 1;
            """)
        report.conflicts += try dates(working, """
            SELECT m.started_at FROM temp.session_map s
            JOIN main.charging_sessions m ON m.id = s.mine JOIN other.charging_sessions o ON o.id = s.theirs
            WHERE m.cost_manually_edited = 1 AND o.cost_manually_edited = 1
              AND m.estimated_cost IS NOT o.estimated_cost;
            """).map { CombineReport.Conflict(kind: .chargingCost, date: $0) }
        // A charge this Mac holds without a car takes the car the other Mac assigned it to.
        try working.execute(sql: """
            UPDATE main.charging_sessions SET vin = o.vin
            FROM temp.session_map s JOIN other.charging_sessions o ON o.id = s.theirs
            WHERE main.charging_sessions.id = s.mine AND main.charging_sessions.vin = '' AND o.vin != '';
            """)
        // A cost typed on the other Mac outlasts an estimate made on this one.
        try working.execute(sql: """
            UPDATE main.charging_sessions SET estimated_cost = o.estimated_cost, cost_manually_edited = 1,
                currency_code = o.currency_code, currency_symbol = o.currency_symbol, charging_place = o.charging_place
            FROM temp.session_map s JOIN other.charging_sessions o ON o.id = s.theirs
            WHERE main.charging_sessions.id = s.mine AND main.charging_sessions.cost_manually_edited = 0
              AND o.cost_manually_edited = 1;
            DELETE FROM other.charging_samples WHERE session_id IN
                (SELECT theirs FROM temp.session_map WHERE mine != theirs);
            UPDATE other.charging_receipts SET session_id = s.mine FROM temp.session_map s WHERE session_id = s.theirs;
            UPDATE other.session_attachments SET session_id = s.mine FROM temp.session_map s WHERE session_id = s.theirs;
            UPDATE other.vehicle_metric_log SET ref = s.mine FROM temp.session_map s WHERE ref = s.theirs;
            DELETE FROM other.charging_sessions WHERE id IN (SELECT theirs FROM temp.session_map);
            DROP TABLE temp.session_map;
            """)
    }

    /// A drive typed in on both Macs is one drive.
    private static func matchLoggedTrips(in working: SQLiteDatabase, report: inout CombineReport) throws {
        try working.execute(sql: """
            CREATE TEMP TABLE trip_map AS SELECT * FROM (SELECT o.id AS theirs, o.vin AS vin, (
                SELECT m.id FROM main.logged_trips m WHERE m.vin = o.vin AND m.id != o.id
                  AND o.started_at < m.ended_at AND m.started_at < o.ended_at LIMIT 1) AS mine
            FROM other.logged_trips o
            WHERE NOT EXISTS (SELECT 1 FROM main.logged_trips m WHERE m.id = o.id AND m.vin = o.vin))
            WHERE mine IS NOT NULL;
            """)
        report.conflicts += try dates(working, """
            SELECT o.started_at FROM temp.trip_map t
            JOIN other.logged_trips o ON o.id = t.theirs AND o.vin = t.vin
            JOIN main.logged_trips m ON m.id = t.mine AND m.vin = t.vin
            WHERE o.distance_km IS NOT m.distance_km;
            """).map { CombineReport.Conflict(kind: .loggedTrip, date: $0) }
        for table in tripKeyedTables + ["trip_import_batches"] {
            try working.execute(sql: """
                UPDATE OR IGNORE other.\(table) SET trip_id = t.mine FROM temp.trip_map t
                WHERE trip_id = t.theirs AND other.\(table).vin = t.vin;
                """)
        }
        try working.execute(sql: """
            DELETE FROM other.logged_trips WHERE (id, vin) IN (SELECT theirs, vin FROM temp.trip_map);
            DROP TABLE temp.trip_map;
            """)
    }

    /// Rows that say the same thing under another id.
    private static func dropKnownRows(in working: SQLiteDatabase) throws {
        try working.execute(sql: """
            DELETE FROM other.charging_receipts WHERE fingerprint IN (SELECT fingerprint FROM main.charging_receipts);
            DELETE FROM other.bill_lines WHERE fingerprint IN (SELECT fingerprint FROM main.bill_lines);
            DELETE FROM other.session_attachments WHERE EXISTS (SELECT 1 FROM main.session_attachments m
                WHERE m.session_id = other.session_attachments.session_id AND m.data = other.session_attachments.data);
            DELETE FROM other.electricity_contracts WHERE EXISTS (SELECT 1 FROM main.electricity_contracts m
                WHERE m.effective_from = other.electricity_contracts.effective_from
                  AND m.payload = other.electricity_contracts.payload);
            DELETE FROM other.named_places WHERE EXISTS (SELECT 1 FROM main.named_places m
                WHERE m.name = other.named_places.name AND abs(m.latitude - other.named_places.latitude) < 0.001
                  AND abs(m.longitude - other.named_places.longitude) < 0.001);
            DELETE FROM other.trip_corrections WHERE EXISTS (SELECT 1 FROM main.trip_corrections m
                WHERE m.vin = other.trip_corrections.vin AND m.kind = other.trip_corrections.kind
                  AND m.from_at = other.trip_corrections.from_at AND m.to_at = other.trip_corrections.to_at);
            """)
    }

    /// The inferred trips of every car, by the readings a database holds.
    private static func tripRanges(in database: SQLiteDatabase) throws -> [TripKey: ClosedRange<Date>] {
        let history = VehicleHistoryLedger(sql: database, charging: ChargingSessionLedger(sql: database))
        var ranges: [TripKey: ClosedRange<Date>] = [:]
        for vin in try strings(database, "SELECT DISTINCT vin FROM telemetry_logs;") {
            let records = Array(history.recentTelemetry(for: vin, limit: 10_000_000).reversed())
            let detected = TripSegmentation.trips(from: records, vin: vin, limit: records.count,
                                                  includeReconciledGaps: true)
            let corrected = TripCorrection.apply(history.tripCorrections(for: vin), to: detected, records: records)
            for trip in corrected.trips where trip.startedAt <= trip.endedAt {
                ranges[TripKey(vin: vin, id: trip.id)] = trip.startedAt...trip.endedAt
            }
        }
        return ranges
    }

    /// Moves rows from the id a trip had to the id the same drive has once the readings are
    /// combined. Arriving rows whose trip cannot be placed are left out.
    private static func rekey(_ table: String, ranges: [TripKey: ClosedRange<Date>],
                              onto merged: [TripKey: ClosedRange<Date>], in working: SQLiteDatabase) throws {
        let byCar = Dictionary(grouping: merged, by: \.key.vin)
        let rows = try working.query(sql: "SELECT DISTINCT vin, trip_id FROM \(table) WHERE trip_id NOT LIKE 'logged-%';") { statement in
            var rows: [TripKey] = []
            while try statement.stepOrThrow() {
                if let vin = statement.columnText(at: 0), let id = statement.columnText(at: 1) {
                    rows.append(TripKey(vin: vin, id: id))
                }
            }
            return rows
        }
        var moves: [(from: TripKey, to: String)] = []
        for key in rows {
            func overlap(_ a: ClosedRange<Date>, _ b: ClosedRange<Date>) -> TimeInterval {
                min(a.upperBound, b.upperBound).timeIntervalSince(max(a.lowerBound, b.lowerBound))
            }
            let target = ranges[key].flatMap { range in
                byCar[key.vin]?
                    .filter { overlap($0.value, range) > 0 }
                    .max { (overlap($0.value, range), $1.key.id) < (overlap($1.value, range), $0.key.id) }?.key.id
            }
            if let target {
                if target != key.id { moves.append((key, target)) }
            } else if table.hasPrefix("other.") {
                try run(working, "DELETE FROM \(table) WHERE vin = ? AND trip_id = ?;", [key.vin, key.id])
            }
        }
        // Marked first, so a row moving onto an id another row is leaving does not collide.
        for move in moves {
            try run(working, "UPDATE \(table) SET trip_id = ? WHERE vin = ? AND trip_id = ?;",
                    ["~" + move.from.id + "~" + move.to, move.from.vin, move.from.id])
        }
        for move in moves {
            let marked = "~" + move.from.id + "~" + move.to
            if table.hasSuffix("trip_extras") {
                // Two trips that became one cost what both cost.
                try run(working, """
                    UPDATE \(table) SET amount = amount + COALESCE((SELECT s.amount FROM \(table) s
                        WHERE s.vin = ?2 AND s.trip_id = ?3 AND s.kind = \(table.split(separator: ".")[1]).kind
                          AND s.currency_code = \(table.split(separator: ".")[1]).currency_code), 0)
                    WHERE trip_id = ?1 AND vin = ?2;
                    """, [move.to, move.from.vin, marked])
            }
            try run(working, "UPDATE OR IGNORE \(table) SET trip_id = ? WHERE vin = ? AND trip_id = ?;",
                    [move.to, move.from.vin, marked])
            // Two trips that became one: keep what the second said by folding it into the first.
            if table.hasSuffix("trip_details") {
                try foldNote(from: table, marked, into: table, move.to, vin: move.from.vin, in: working)
            }
            try run(working, "DELETE FROM \(table) WHERE vin = ? AND trip_id = ?;", [move.from.vin, marked])
        }
    }

    private static func foldNote(from source: String, _ sourceID: String, into target: String, _ targetID: String,
                                 vin: String, in working: SQLiteDatabase) throws {
        func note(_ table: String, _ id: String) throws -> String? {
            try working.query(sql: "SELECT note FROM \(table) WHERE vin = ? AND trip_id = ?;") { statement in
                try statement.bindText(vin, at: 1)
                try statement.bindText(id, at: 2)
            } process: { statement in
                try statement.stepOrThrow() ? statement.columnText(at: 0) : nil
            }
        }
        guard let extra = try note(source, sourceID), let kept = try note(target, targetID) else { return }
        let folded = TripCorrection.combine([TripDetails(note: kept), TripDetails(note: extra)]).note
        guard folded != kept else { return }
        try run(working, "UPDATE \(target) SET note = ? WHERE vin = ? AND trip_id = ?;", [folded, vin, targetID])
    }

    /// Where both Macs wrote about one trip, this Mac's entry stays; a differing note is added to it.
    private static func settleTripConflicts(in working: SQLiteDatabase, tables: [String],
                                            merged: [TripKey: ClosedRange<Date>],
                                            report: inout CombineReport) throws {
        func disagreements(_ table: String, _ condition: String) throws -> [TripKey] {
            guard tables.contains(table) else { return [] }
            return try working.query(sql: """
                SELECT m.vin, m.trip_id FROM main.\(table) m JOIN other.\(table) o ON \(condition);
                """) { statement in
                var keys: [TripKey] = []
                while try statement.stepOrThrow() {
                    if let vin = statement.columnText(at: 0), let id = statement.columnText(at: 1) {
                        keys.append(TripKey(vin: vin, id: id))
                    }
                }
                return keys
            }
        }
        let same = "o.vin = m.vin AND o.trip_id = m.trip_id"
        for key in try disagreements("trip_details", same + " AND o.note != '' AND instr(m.note, o.note) = 0") {
            report.conflicts.append(CombineReport.Conflict(kind: .tripNote, date: merged[key]?.lowerBound))
            try foldNote(from: "other.trip_details", key.id, into: "main.trip_details", key.id, vin: key.vin, in: working)
        }
        for key in try disagreements("trip_tags", same + " AND o.purpose != m.purpose") {
            report.conflicts.append(CombineReport.Conflict(kind: .tripPurpose, date: merged[key]?.lowerBound))
        }
        for key in try disagreements("trip_extras", same + " AND o.kind = m.kind AND o.amount != m.amount") {
            report.conflicts.append(CombineReport.Conflict(kind: .tripExtra, date: merged[key]?.lowerBound))
        }
    }

    // MARK: - SQL helpers

    private static func run(_ database: SQLiteDatabase, _ sql: String, _ values: [String]) throws {
        try database.query(sql: sql) { statement in
            for (index, value) in values.enumerated() { try statement.bindText(value, at: Int32(index + 1)) }
        } process: { try $0.executeUpdate() }
    }

    private static func strings(_ database: SQLiteDatabase, _ sql: String) throws -> [String] {
        try database.query(sql: sql) { statement in
            var values: [String] = []
            while try statement.stepOrThrow() {
                if let value = statement.columnText(at: 0) { values.append(value) }
            }
            return values
        }
    }

    private static func dates(_ database: SQLiteDatabase, _ sql: String) throws -> [Date] {
        try database.query(sql: sql) { statement in
            var values: [Date] = []
            while try statement.stepOrThrow() {
                if let value = statement.columnDate(at: 0) { values.append(value) }
            }
            return values
        }
    }

    private static func count(_ database: SQLiteDatabase, _ table: String) throws -> Int {
        try database.query(sql: "SELECT COUNT(*) FROM \(table);") { statement in
            try statement.stepOrThrow() ? Int(statement.columnInt64(at: 0) ?? 0) : 0
        }
    }
}
