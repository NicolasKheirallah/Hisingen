import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// `trip_corrections`, `trip_log_exceptions` and `trip_import_batches`: what the reader decided
/// about inferred trips, mileage findings and imported files. All keyed by the normalized VIN.
extension VehicleHistoryLedger {
    struct ImportBatch: Equatable, Identifiable, Sendable {
        let id: String
        let fileName: String
        let importedAt: Date
        let tripCount: Int
    }

    struct InferredTrips {
        var corrected: TripCorrection.Result
        /// Ascending.
        var records: [HistoricalTelemetryRecord]
    }

    /// Detected trips with the reader's corrections, before logged trips are put among them.
    func inferredTrips(for vin: String, limit: Int, since: Date? = nil) -> InferredTrips {
        let records = Array(recentTelemetry(for: vin, limit: Self.telemetryRowLimit(forTripLimit: limit),
                                            since: since).reversed())
        let detected = TripSegmentation.trips(from: records, vin: vin, limit: limit, includeReconciledGaps: true)
        return InferredTrips(corrected: TripCorrection.apply(tripCorrections(for: vin), to: detected, records: records),
                             records: records)
    }

    // MARK: - Corrections

    func tripCorrections(for vin: String) -> [TripCorrection] {
        let query = "SELECT id, kind, from_at, to_at, created_at FROM trip_corrections WHERE vin = ? ORDER BY created_at;"
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
        } process: { stmt -> [TripCorrection] in
            var result: [TripCorrection] = []
            while try stmt.stepOrThrow() {
                guard let id = stmt.columnText(at: 0),
                      let kind = stmt.columnText(at: 1).flatMap(TripCorrection.Kind.init(rawValue:)),
                      let from = stmt.columnDate(at: 2), let to = stmt.columnDate(at: 3),
                      let created = stmt.columnDate(at: 4) else { continue }
                result.append(TripCorrection(id: id, vin: vin.normalizedVIN, kind: kind,
                                             from: from, to: to, createdAt: created))
            }
            return result
        }) ?? []
    }

    /// Stores a split or join and gives the trips it makes the notes and classification of the
    /// ones it was made from.
    func addTripCorrection(kind: TripCorrection.Kind, from: Date, to: Date, vin: String) -> Bool {
        let added = TripCorrection(id: UUID().uuidString, vin: vin.normalizedVIN, kind: kind,
                                   from: from, to: to, createdAt: Date())
        return changeCorrections(vin: vin, keepingNotes: false, { $0 + [added] }) {
            try execute("INSERT INTO trip_corrections (id, vin, kind, from_at, to_at, created_at) VALUES (?,?,?,?,?,?);") { stmt in
                try stmt.bindText(added.id, at: 1)
                try stmt.bindText(added.vin, at: 2)
                try stmt.bindText(added.kind.rawValue, at: 3)
                try stmt.bindDate(added.from, at: 4)
                try stmt.bindDate(added.to, at: 5)
                try stmt.bindDate(added.createdAt, at: 6)
            }
        }
    }

    func removeTripCorrection(id: String, vin: String) -> Bool {
        changeCorrections(vin: vin, keepingNotes: true, { $0.filter { $0.id != id } }) {
            try execute("DELETE FROM trip_corrections WHERE id = ? AND vin = ?;") { stmt in
                try stmt.bindText(id, at: 1)
                try stmt.bindText(vin.normalizedVIN, at: 2)
            }
        }
    }

    /// The originals keep their rows under their own ids, so undoing shows them again; with
    /// `keepingNotes` a note written on a corrected trip is added to the trip that returns.
    private func changeCorrections(vin: String, keepingNotes: Bool,
                                   _ change: ([TripCorrection]) -> [TripCorrection],
                                   store: () throws -> Void) -> Bool {
        // Read before the transaction: reads run on their own connection.
        let limit = 3_000
        let records = Array(recentTelemetry(for: vin, limit: Self.telemetryRowLimit(forTripLimit: limit)).reversed())
        let detected = TripSegmentation.trips(from: records, vin: vin, limit: limit, includeReconciledGaps: true)
        let current = tripCorrections(for: vin)
        let before = TripCorrection.apply(current, to: detected, records: records).trips
        let after = TripCorrection.apply(change(current), to: detected, records: records).trips
        let details = tripDetails(for: vin)
        let purposes = tripPurposes(for: vin)
        let old = Set(before.map(\.id)), new = Set(after.map(\.id))
        return (try? sql.withTransaction { () -> Void in
            try store()
            // Tolls and parking move rather than copy, since reports count every row they find.
            for retired in before where !new.contains(retired.id) {
                guard let target = after
                    .filter({ !old.contains($0.id) && $0.startedAt < retired.endedAt && retired.startedAt < $0.endedAt })
                    .min(by: { $0.startedAt < $1.startedAt }) else { continue }
                try moveExtras(from: retired.id, to: target.id, vin: vin)
            }
            for trip in after where !old.contains(trip.id) {
                let sources = before
                    .filter { !new.contains($0.id) && $0.startedAt < trip.endedAt && trip.startedAt < $0.endedAt }
                    .sorted { $0.startedAt < $1.startedAt }
                var inherited = TripCorrection.combine(sources.map { details[$0.id] ?? TripDetails() })
                // Of two parts, only the first starts where the whole did, and only the last ends there.
                if let source = sources.first, trip.startedAt > source.startedAt { inherited.startPlace = "" }
                if let source = sources.last, trip.endedAt < source.endedAt { inherited.endPlace = "" }
                var stored = details[trip.id] ?? inherited
                if keepingNotes, details[trip.id] != nil {
                    stored.note = TripCorrection.combine([stored, inherited]).note
                }
                if stored != details[trip.id] ?? TripDetails(), !setTripDetails(stored, tripID: trip.id, vin: vin) {
                    throw CocoaError(.fileWriteUnknown)
                }
                if purposes[trip.id] == nil,
                   let purpose = TripCorrection.combine(sources.compactMap { purposes[$0.id] }),
                   !setTripPurpose(purpose, tripID: trip.id, vin: vin) {
                    throw CocoaError(.fileWriteUnknown)
                }
            }
        }) != nil
    }

    /// Adds to a cost of the same kind and currency. One in another currency stays where it was.
    private func moveExtras(from source: String, to target: String, vin: String) throws {
        let car = vin.normalizedVIN
        for (query, values) in [
            ("""
             UPDATE trip_extras SET amount = amount + (SELECT s.amount FROM trip_extras s
                 WHERE s.vin = trip_extras.vin AND s.trip_id = ?1 AND s.kind = trip_extras.kind
                   AND s.currency_code = trip_extras.currency_code)
             WHERE vin = ?3 AND trip_id = ?2 AND EXISTS (SELECT 1 FROM trip_extras s
                 WHERE s.vin = ?3 AND s.trip_id = ?1 AND s.kind = trip_extras.kind
                   AND s.currency_code = trip_extras.currency_code);
             """, [source, target, car]),
            ("""
             DELETE FROM trip_extras WHERE vin = ?3 AND trip_id = ?1 AND EXISTS (SELECT 1 FROM trip_extras t
                 WHERE t.vin = ?3 AND t.trip_id = ?2 AND t.kind = trip_extras.kind
                   AND t.currency_code = trip_extras.currency_code);
             """, [source, target, car]),
            ("UPDATE OR IGNORE trip_extras SET trip_id = ?2 WHERE vin = ?3 AND trip_id = ?1;", [source, target, car])
        ] {
            try execute(query) { stmt in
                for (index, value) in values.enumerated() { try stmt.bindText(value, at: Int32(index + 1)) }
            }
        }
    }

    // MARK: - Acknowledged mileage findings

    func acknowledgedMileageIssues(for vin: String) -> Set<String> {
        (try? self.sql.readQuery(sql: "SELECT issue_id FROM trip_log_exceptions WHERE vin = ?;") { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
        } process: { stmt -> Set<String> in
            var result: Set<String> = []
            while try stmt.stepOrThrow() {
                if let id = stmt.columnText(at: 0) { result.insert(id) }
            }
            return result
        }) ?? []
    }

    func setMileageIssue(_ issueID: String, acknowledged: Bool, vin: String) -> Bool {
        let query = acknowledged
            ? "INSERT OR REPLACE INTO trip_log_exceptions (issue_id, vin, created_at) VALUES (?,?,?);"
            : "DELETE FROM trip_log_exceptions WHERE issue_id = ? AND vin = ?;"
        return (try? execute(query) { stmt in
            try stmt.bindText(issueID, at: 1)
            try stmt.bindText(vin.normalizedVIN, at: 2)
            if acknowledged { try stmt.bindDate(Date(), at: 3) }
        }) != nil
    }

    // MARK: - Import batches

    func recordImportedTrip(_ tripID: String, vin: String, batchID: String, fileName: String, at date: Date) throws {
        try execute("INSERT OR REPLACE INTO trip_import_batches (trip_id, vin, batch_id, file_name, imported_at) VALUES (?,?,?,?,?);") { stmt in
            try stmt.bindText(tripID, at: 1)
            try stmt.bindText(vin.normalizedVIN, at: 2)
            try stmt.bindText(batchID, at: 3)
            try stmt.bindText(fileName, at: 4)
            try stmt.bindDate(date, at: 5)
        }
    }

    func importBatches(for vin: String) -> [ImportBatch] {
        let query = """
        SELECT b.batch_id, b.file_name, b.imported_at, COUNT(*)
        FROM trip_import_batches b JOIN logged_trips t ON t.id = b.trip_id AND t.vin = b.vin
        WHERE b.vin = ? GROUP BY b.batch_id, b.file_name, b.imported_at ORDER BY b.imported_at DESC;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
        } process: { stmt -> [ImportBatch] in
            var result: [ImportBatch] = []
            while try stmt.stepOrThrow() {
                guard let id = stmt.columnText(at: 0), let date = stmt.columnDate(at: 2),
                      let count = stmt.columnInt64(at: 3) else { continue }
                result.append(ImportBatch(id: id, fileName: stmt.columnText(at: 1) ?? "",
                                          importedAt: date, tripCount: Int(count)))
            }
            return result
        }) ?? []
    }

    /// Removes exactly the trips one import added, with what was written on them.
    func reverseImportBatch(id: String, vin: String) -> Bool {
        let members = "SELECT trip_id FROM trip_import_batches WHERE batch_id = ? AND vin = ?"
        return (try? sql.withTransaction { () -> Void in
            for (table, column) in [("logged_trips", "id"), ("trip_details", "trip_id"), ("trip_tags", "trip_id"),
                                    ("trip_extras", "trip_id")] {
                try execute("DELETE FROM \(table) WHERE vin = ? AND \(column) IN (\(members));") { stmt in
                    try stmt.bindText(vin.normalizedVIN, at: 1)
                    try stmt.bindText(id, at: 2)
                    try stmt.bindText(vin.normalizedVIN, at: 3)
                }
            }
            try execute("DELETE FROM trip_import_batches WHERE batch_id = ? AND vin = ?;") { stmt in
                try stmt.bindText(id, at: 1)
                try stmt.bindText(vin.normalizedVIN, at: 2)
            }
        }) != nil
    }

    private func execute(_ query: String, bind: (SQLiteStatement) throws -> Void) throws {
        try self.sql.query(sql: query) { stmt in
            try bind(stmt)
            try stmt.executeUpdate()
        } process: { _ in }
    }
}
