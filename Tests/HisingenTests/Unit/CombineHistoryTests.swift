import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite struct CombineHistoryTests {
    private static let vin = "YSMTEST0000000099"
    private static let base = Date(timeIntervalSince1970: 1_790_000_000)

    private func at(_ minutes: Double) -> Date { Self.base.addingTimeInterval(minutes * 60) }

    /// One 10 km drive starting at `minute`, with a note and purpose on it.
    private func drive(_ database: VehicleDatabase, at minute: Double, from odometer: Double,
                       note: String, purpose: TripPurpose) throws {
        for (offset, distance) in [(0.0, 0.0), (10, 10)] {
            _ = database.history.recordTelemetry(
                vin: Self.vin, odometerKm: odometer + distance, tripManualKm: nil, tripAutoKm: nil,
                avgConsumption: nil, ambientTempC: nil, latitude: nil, longitude: nil,
                timestamp: at(minute + offset))
        }
        let trip = try #require(database.history.derivedTrips(for: Self.vin).first { $0.startedAt == at(minute) })
        let noted = database.history.setTripDetails(TripDetails(note: note), tripID: trip.id, vin: Self.vin)
        let tagged = database.history.setTripPurpose(purpose, tripID: trip.id, vin: Self.vin)
        #expect(noted && tagged)
    }

    private func session(_ database: VehicleDatabase, id: String, cost: Double, typed: Bool) throws {
        try database.db.execute(sql: """
            INSERT INTO charging_sessions (id, vin, started_at, ended_at, start_soc, created_at,
                estimated_cost, cost_manually_edited)
            VALUES ('\(id)', '\(Self.vin)', \(at(2_000).timeIntervalSince1970), \(at(2_060).timeIntervalSince1970),
                20, 0, \(cost), \(typed ? 1 : 0));
            """)
    }

    private func notes(_ database: VehicleDatabase) -> [String] {
        let details = database.history.tripDetails(for: Self.vin)
        return drives(database).map { details[$0.id]?.note ?? "" }
    }

    /// The stretch between the two drives has no readings, so it is left out.
    private func drives(_ database: VehicleDatabase) -> [TripHistoryEntry] {
        database.history.derivedTrips(for: Self.vin).filter { !$0.isReconciledGap }.sorted { $0.startedAt < $1.startedAt }
    }

    @Test func anotherMacsHistoryIsAddedOnceAndNotesFollowTheirDrives() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("combine-\(UUID()).sqlite")
        defer { try? FileManager.default.removeItem(at: file) }
        // Both number their readings from one, so their trip ids collide.
        let here = VehicleDatabase.inMemory()
        try drive(here, at: 600, from: 200, note: "Mine", purpose: .business)
        try session(here, id: "here", cost: 10, typed: false)
        let there = VehicleDatabase.inMemory()
        try drive(there, at: 0, from: 100, note: "Theirs", purpose: .privateTrip)
        try session(there, id: "there", cost: 42, typed: true)
        try there.exportSQLiteBackup(to: file)

        let preview = try here.previewCombine(from: file)
        #expect(preview.chargingSessions == 0 && preview.readings == 2 && preview.tripNotes == 2)
        #expect(notes(here) == ["Mine"])

        let applied = try here.combine(from: file)
        #expect(applied == preview)
        #expect(notes(here) == ["Theirs", "Mine"])
        let trips = drives(here)
        #expect(trips.map { here.history.tripPurposes(for: Self.vin)[$0.id] } == [.privateTrip, .business])
        let cost = try here.db.query(sql: "SELECT COUNT(*), MAX(estimated_cost) FROM charging_sessions;") { statement in
            try statement.stepOrThrow() ? [statement.columnDouble(at: 0), statement.columnDouble(at: 1)] : []
        }
        #expect(cost == [1, 42])

        let again = try here.combine(from: file)
        #expect(again.addsNothing)
        #expect(notes(here) == ["Theirs", "Mine"])
    }
}
