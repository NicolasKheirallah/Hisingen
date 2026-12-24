import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// `logged_trips` and `trip_details`: the trips the reader entered or imported, and the places
/// and notes on any trip. Both tables are keyed by the normalized VIN, as `trip_tags` is.
extension VehicleHistoryLedger {
    func loggedTrips(for vin: String, since: Date? = nil) -> [LoggedTrip] {
        let dateClause = since == nil ? "" : " AND ended_at >= ?"
        let query = """
        SELECT \(HistoryRowDecoder.Columns.loggedTrip)
        FROM logged_trips WHERE vin = ?\(dateClause) ORDER BY ended_at DESC;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
            if let since { try stmt.bindDate(since, at: 2) }
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.loggedTrip)
        }) ?? []
    }

    func saveLoggedTrip(_ trip: LoggedTrip, details: TripDetails, purpose: TripPurpose?) -> Bool {
        do {
            try sql.withTransaction { () -> Void in
                try insert(trip, replacing: true)
                try write(details.trimmed, tripID: trip.id, vin: trip.vin)
            }
        } catch {
            return false
        }
        return setTripPurpose(purpose, tripID: trip.id, vin: trip.vin)
    }

    func deleteLoggedTrip(id: String, vin: String) -> Bool {
        (try? sql.withTransaction { () -> Void in
            for query in [
                "DELETE FROM logged_trips WHERE id = ? AND vin = ?;",
                "DELETE FROM trip_details WHERE trip_id = ? AND vin = ?;",
                "DELETE FROM trip_import_batches WHERE trip_id = ? AND vin = ?;",
                "DELETE FROM trip_tags WHERE trip_id = ? AND vin = ?;",
                "DELETE FROM trip_extras WHERE trip_id = ? AND vin = ?;"
            ] {
                try self.sql.query(sql: query) { stmt in
                    try stmt.bindText(id, at: 1)
                    try stmt.bindText(vin.normalizedVIN, at: 2)
                    try stmt.executeUpdate()
                } process: { _ in }
            }
        }) != nil
    }

    /// Adds the journeys that are not stored yet, all of them or none, and returns how many were
    /// new. A journey already here keeps whatever the reader has since written on it.
    /// `fileName` names the batch, so that one import can be reversed on its own.
    func importJourneys(_ journeys: [JourneyLogImport.Journey], fileName: String = "") -> Int? {
        let batchID = UUID().uuidString
        let importedAt = Date()
        do {
            var known: [String: Set<String>] = [:]
            var added = 0
            try sql.withTransaction { () -> Void in
                for journey in journeys {
                    let vin = journey.trip.vin.normalizedVIN
                    if known[vin] == nil { known[vin] = Set(self.loggedTrips(for: vin).map(\.id)) }
                    guard known[vin]?.insert(journey.trip.id).inserted == true else { continue }
                    try insert(journey.trip, replacing: false)
                    try recordImportedTrip(journey.trip.id, vin: vin, batchID: batchID, fileName: fileName, at: importedAt)
                    if !journey.details.isEmpty {
                        try write(journey.details, tripID: journey.trip.id, vin: vin)
                    }
                    if let purpose = journey.purpose {
                        try self.sql.query(sql: "INSERT OR IGNORE INTO trip_tags (trip_id, vin, purpose, updated_at) VALUES (?, ?, ?, ?);") { stmt in
                            try stmt.bindText(journey.trip.id, at: 1)
                            try stmt.bindText(vin, at: 2)
                            try stmt.bindText(purpose.rawValue, at: 3)
                            try stmt.bindDate(Date(), at: 4)
                            try stmt.executeUpdate()
                        } process: { _ in }
                    }
                    added += 1
                }
            }
            return added
        } catch {
            return nil
        }
    }

    func tripDetails(for vin: String) -> [String: TripDetails] {
        (try? self.sql.readQuery(sql: "SELECT trip_id, start_place, end_place, note FROM trip_details WHERE vin = ?;") { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
        } process: { stmt -> [String: TripDetails] in
            var result: [String: TripDetails] = [:]
            while try stmt.stepOrThrow() {
                guard let id = stmt.columnText(at: 0) else { continue }
                result[id] = TripDetails(startPlace: stmt.columnText(at: 1) ?? "",
                                         endPlace: stmt.columnText(at: 2) ?? "",
                                         note: stmt.columnText(at: 3) ?? "")
            }
            return result
        }) ?? [:]
    }

    func setTripDetails(_ details: TripDetails, tripID: String, vin: String) -> Bool {
        guard !tripID.isEmpty, !vin.normalizedVIN.isEmpty else { return false }
        return (try? write(details.trimmed, tripID: tripID, vin: vin)) != nil
    }

    /// A detected trip starts and ends on a stored reading, so its odometer is that reading's.
    func mileageLines(vin: String, trips: [TripHistoryEntry]) -> [MileageLogExport.Line] {
        guard let first = trips.map(\.startedAt).min() else { return [] }
        let details = tripDetails(for: vin)
        let purposes = tripPurposes(for: vin)
        let logged = Dictionary(loggedTrips(for: vin, since: first).map { ($0.id, $0) },
                                uniquingKeysWith: { first, _ in first })
        var odometer: [Date: Double] = [:]
        for record in recentTelemetry(for: vin, limit: 12_000, since: first.addingTimeInterval(-1)) {
            odometer[record.timestamp] = record.odometerKm
        }
        let places = namedPlaces()
        return trips.map { trip in
            MileageLogExport.Line(
                trip: trip, details: details[trip.id] ?? TripDetails(), purpose: purposes[trip.id],
                startOdometerKm: logged[trip.id].map(\.startOdometerKm) ?? odometer[trip.startedAt],
                endOdometerKm: logged[trip.id].map(\.endOdometerKm) ?? odometer[trip.endedAt],
                startPlaceName: NamedPlace.at(latitude: trip.startLatitude, longitude: trip.startLongitude, in: places)?.name,
                endPlaceName: NamedPlace.at(latitude: trip.endLatitude, longitude: trip.endLongitude, in: places)?.name)
        }
    }

    private func insert(_ trip: LoggedTrip, replacing: Bool) throws {
        let query = """
        INSERT OR \(replacing ? "REPLACE" : "IGNORE") INTO logged_trips
            (\(HistoryRowDecoder.Columns.loggedTrip))
        VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?);
        """
        try self.sql.query(sql: query) { stmt in
            try stmt.bindText(trip.id, at: 1)
            try stmt.bindText(trip.vin.normalizedVIN, at: 2)
            try stmt.bindDate(trip.startedAt, at: 3)
            try stmt.bindDate(trip.endedAt, at: 4)
            try stmt.bindDouble(trip.distanceKm, at: 5)
            let optional = [trip.startOdometerKm, trip.endOdometerKm, trip.averageConsumption,
                            trip.startLatitude, trip.startLongitude, trip.endLatitude, trip.endLongitude]
            for (offset, value) in optional.enumerated() { try stmt.bindDouble(value, at: Int32(6 + offset)) }
            try stmt.bindText(trip.source.rawValue, at: 13)
            try stmt.executeUpdate()
        } process: { _ in }
    }

    private func write(_ details: TripDetails, tripID: String, vin: String) throws {
        let query = details.isEmpty
            ? "DELETE FROM trip_details WHERE trip_id = ? AND vin = ?;"
            : """
            INSERT OR REPLACE INTO trip_details (trip_id, vin, start_place, end_place, note, updated_at)
            VALUES (?,?,?,?,?,?);
            """
        try self.sql.query(sql: query) { stmt in
            try stmt.bindText(tripID, at: 1)
            try stmt.bindText(vin.normalizedVIN, at: 2)
            if !details.isEmpty {
                try stmt.bindText(details.startPlace, at: 3)
                try stmt.bindText(details.endPlace, at: 4)
                try stmt.bindText(details.note, at: 5)
                try stmt.bindDate(Date(), at: 6)
            }
            try stmt.executeUpdate()
        } process: { _ in }
    }
}
