import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let vin = "YSMTEST0000000045"
private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func at(_ minutes: Double) -> Date { base.addingTimeInterval(minutes * 60) }

@discardableResult
private func record(_ ledger: VehicleHistoryLedger, _ minutes: Double, _ odometer: Double) -> Bool {
    ledger.recordTelemetry(vin: vin, odometerKm: odometer, tripManualKm: nil, tripAutoKm: nil,
                           avgConsumption: nil, ambientTempC: nil, latitude: nil, longitude: nil,
                           timestamp: at(minutes))
}

@Suite struct TripCorrectionTests {
    @Test func splitKeepsNotesSurvivesNewReadingsAndUndoes() throws {
        let database = VehicleDatabase.inMemory()
        let ledger = database.history
        for (minute, odometer) in [(0.0, 100.0), (10, 105), (20, 112), (30, 120)] { record(ledger, minute, odometer) }
        let original = try #require(ledger.derivedTrips(for: vin).first)
        let detailsStored = ledger.setTripDetails(TripDetails(startPlace: "Home", endPlace: "Office", note: "Client"),
                                                  tripID: original.id, vin: vin)
        let purposeStored = ledger.setTripPurpose(.business, tripID: original.id, vin: vin)
        #expect(detailsStored && purposeStored)

        let added = ledger.addTripCorrection(kind: .split, from: at(10), to: at(10), vin: vin)
        #expect(added)
        var parts = ledger.derivedTrips(for: vin).sorted { $0.startedAt < $1.startedAt }
        #expect(parts.map(\.distanceKm) == [5, 15])
        let details = ledger.tripDetails(for: vin)
        #expect(details[parts[0].id] == TripDetails(startPlace: "Home", note: "Client"))
        #expect(details[parts[1].id] == TripDetails(endPlace: "Office", note: "Client"))
        #expect(parts.map { ledger.tripPurposes(for: vin)[$0.id] } == [.business, .business])

        record(ledger, 40, 123)
        parts = ledger.derivedTrips(for: vin).sorted { $0.startedAt < $1.startedAt }
        #expect(parts.map(\.distanceKm) == [5, 18])

        let noted = ledger.setTripDetails(TripDetails(note: "Parking"), tripID: parts[0].id, vin: vin)
        #expect(noted)
        let mark = try #require(ledger.inferredTrips(for: vin, limit: 100).corrected.marks[parts[0].id])
        let removed = ledger.removeTripCorrection(id: mark.correctionID, vin: vin)
        #expect(removed)
        let restored = ledger.derivedTrips(for: vin)
        #expect(restored.map(\.distanceKm) == [23])
        #expect(ledger.tripDetails(for: vin)[restored[0].id]?.note.contains("Parking") == true)
        #expect(ledger.tripPurposes(for: vin)[restored[0].id] == .business)
    }

    @Test func joinExposesTheGapAndLeavesMixedPurposesUnclassified() throws {
        let database = VehicleDatabase.inMemory()
        let ledger = database.history
        for (minute, odometer) in [(0.0, 100.0), (10, 110), (70, 110.5), (80, 130.5)] { record(ledger, minute, odometer) }
        let legs = ledger.derivedTrips(for: vin).sorted { $0.startedAt < $1.startedAt }
        #expect(legs.count == 2)
        let first = ledger.setTripPurpose(.business, tripID: legs[0].id, vin: vin)
        let second = ledger.setTripPurpose(.privateTrip, tripID: legs[1].id, vin: vin)
        #expect(first && second)

        let added = ledger.addTripCorrection(kind: .join, from: legs[0].startedAt, to: legs[1].startedAt, vin: vin)
        #expect(added)
        let joined = ledger.derivedTrips(for: vin)
        #expect(joined.map(\.distanceKm) == [30])
        #expect(ledger.tripPurposes(for: vin)[joined[0].id] == nil)
        let mark = try #require(ledger.inferredTrips(for: vin, limit: 100).corrected.marks[joined[0].id])
        #expect(mark.gaps == [TripCorrection.Gap(start: at(10), end: at(70), unrecordedKm: 0.5)])

        // The joined trip can be split again at the reading where the car set off.
        let points = TripCorrection.splitPoints(of: joined[0], records: ledger.inferredTrips(for: vin, limit: 100).records)
        #expect(points.map(\.at) == [at(10), at(70)])

        let removed = ledger.removeTripCorrection(id: mark.correctionID, vin: vin)
        #expect(removed)
        #expect(ledger.derivedTrips(for: vin).map(\.id) == [legs[1].id, legs[0].id])
        #expect(ledger.tripPurposes(for: vin)[legs[0].id] == .business)
    }

    @Test func correctionsAndExceptionsAreBackedUpAndErased() throws {
        let database = VehicleDatabase.inMemory()
        let ledger = database.history
        let corrected = ledger.addTripCorrection(kind: .split, from: at(10), to: at(10), vin: vin)
        let accepted = ledger.setMileageIssue("reason|1-2", acknowledged: true, vin: vin)
        #expect(corrected && accepted)
        #expect(ledger.acknowledgedMileageIssues(for: vin) == ["reason|1-2"])
        let json = String(decoding: try database.exportBackupJSON(includeCoordinates: false), as: UTF8.self)
        #expect(json.contains("tripCorrections") && json.contains("reason|1-2"))
        try database.wipeVehicleOrThrow(for: vin)
        #expect(ledger.tripCorrections(for: vin).isEmpty)
        #expect(ledger.acknowledgedMileageIssues(for: vin).isEmpty)
    }
}

@Suite struct MileageCheckTests {
    private func line(_ id: String, from: Double, to: Double, km: Double, odometer: (Double, Double)? = nil,
                      note: String = "Client", purpose: TripPurpose? = .business) -> MileageLogExport.Line {
        MileageLogExport.Line(
            trip: TripHistoryEntry(id: id, vin: vin, startedAt: at(from), endedAt: at(to), distanceKm: km,
                                   averageConsumption: nil, ambientTemperatureCelsius: nil, startLatitude: nil,
                                   startLongitude: nil, endLatitude: nil, endLongitude: nil),
            details: TripDetails(note: note), purpose: purpose,
            startOdometerKm: odometer?.0, endOdometerKm: odometer?.1)
    }

    @Test func flagsMissingReasonsOverlapsAndOdometerBreaks() {
        let lines = [
            line("a", from: 0, to: 30, km: 10, odometer: (100, 110), note: ""),
            line("b", from: 20, to: 40, km: 5),
            line("c", from: 60, to: 70, km: 5, odometer: (130, 135)),
            line("logged-d", from: 90, to: 99, km: 9, odometer: (135, 140)),
            line("e", from: 120, to: 130, km: 2, odometer: (138, 140))
        ]
        let issues = MileageCheck.issues(lines: lines, exported: Set(lines.map(\.trip.id)))
        #expect(issues.map(\.id) == ["reason|a", "overlap|b|a", "gap|c|a|20", "mismatch|logged-d|5|9", "gap|e|logged-d|-2"])
    }

    @Test func privateTripsExplainTheOdometerAndCountedOnceTripsAreNotOverlaps() {
        let lines = [
            line("a", from: 0, to: 10, km: 10, odometer: (100, 110)),
            line("p", from: 20, to: 30, km: 10, odometer: (110, 120), note: "", purpose: .privateTrip),
            line("c", from: 40, to: 400, km: 5, odometer: (120, 135)),
            line("logged-x", from: 100, to: 130, km: 10)
        ]
        #expect(MileageCheck.issues(lines: lines, exported: ["a", "c", "logged-x"]).isEmpty)
        #expect(MileageCheck.issues(lines: lines, exported: []).isEmpty)
    }
}

@Suite struct JourneyReconciliationTests {
    private let utc = TimeZone(identifier: "UTC")!

    private func inferred(_ from: Date, km: Double, gap: Bool = false) -> TripHistoryEntry {
        TripHistoryEntry(id: "1-2", vin: vin, startedAt: from, endedAt: from.addingTimeInterval(1_800),
                         distanceKm: km, averageConsumption: nil, ambientTemperatureCelsius: nil,
                         startLatitude: nil, startLongitude: nil, endLatitude: nil, endLongitude: nil,
                         isReconciledGap: gap)
    }

    @Test func comparesRowsWithInferredAndStoredTrips() throws {
        let log = try JourneyLogImport.parse("""
        Start Date;End Date;Distance in KM
        2026-03-02 08:00;2026-03-02 08:30;12,0
        2026-03-03 08:00;2026-03-03 08:30;12,0
        2026-03-04 08:00;2026-03-04 08:30;12,0
        """, vin: vin, timeZone: utc)
        let starts = log.journeys.map(\.trip.startedAt)
        let rows = JourneyReconciliation.rows(
            log.journeys, inferred: [inferred(starts[0], km: 30), inferred(starts[1], km: 40, gap: true)],
            logged: [log.journeys[2].trip])
        #expect(rows.map(\.status) == [.matches(inferredKm: 30, differs: true), .withoutReadings, .alreadyImported])
        #expect(rows.map(\.includedByDefault) == [true, true, false])
    }

    @Test func anAmbiguousDateOrderCanBeChosenByWhatTheCarRecorded() throws {
        let text = "Start Date,End Date,Distance in KM\n03/04/2026 08:00,03/04/2026 08:30,12\n"
        let dayFirst = try JourneyLogImport.parse(text, vin: vin, timeZone: utc)
        let monthFirst = try JourneyLogImport.parse(text, vin: vin, timeZone: utc, monthFirst: true)
        #expect(dayFirst.dateOrderIsAmbiguous)
        #expect(dayFirst.journeys[0].trip.startedAt != monthFirst.journeys[0].trip.startedAt)
        #expect(JourneyReconciliation.prefersMonthFirst(
            dayFirst: dayFirst.journeys, monthFirst: monthFirst.journeys,
            inferred: [inferred(monthFirst.journeys[0].trip.startedAt, km: 12)]))
        let proven = try JourneyLogImport.parse(
            "Start Date,End Date,Distance in KM\n13/04/2026 08:00,13/04/2026 08:30,12\n",
            vin: vin, timeZone: utc, monthFirst: true)
        #expect(!proven.dateOrderIsAmbiguous && proven.journeys.count == 1)
    }

    @Test func reversingABatchRemovesOnlyWhatItAdded() throws {
        let database = VehicleDatabase.inMemory()
        let ledger = database.history
        let header = "Start Date,End Date,Distance in KM,Category\n"
        let first = try JourneyLogImport.parse(header + "2026-03-02 08:00,2026-03-02 08:30,12,Business\n",
                                               vin: vin, timeZone: utc)
        let second = try JourneyLogImport.parse(
            header + "2026-03-02 08:00,2026-03-02 08:30,12,Business\n2026-03-05 08:00,2026-03-05 08:30,7,\n",
            vin: vin, timeZone: utc)
        let one = ledger.importJourneys(first.journeys, fileName: "march.csv")
        let two = ledger.importJourneys(second.journeys, fileName: "april.csv")
        #expect(one == 1 && two == 1)
        let batches = ledger.importBatches(for: vin)
        #expect(Set(batches.map(\.fileName)) == ["march.csv", "april.csv"])

        let march = try #require(batches.first { $0.fileName == "march.csv" })
        let reversed = ledger.reverseImportBatch(id: march.id, vin: vin)
        #expect(reversed)
        #expect(ledger.loggedTrips(for: vin).map(\.distanceKm) == [7])
        #expect(ledger.tripPurposes(for: vin).isEmpty)
        #expect(ledger.importBatches(for: vin).map(\.fileName) == ["april.csv"])
    }
}

@Suite struct NamedPlaceTests {
    private let home = NamedPlace(id: "home", name: "Home", latitude: 57.7, longitude: 11.9)

    @Test func theNearestPlaceWhoseCircleHoldsThePositionNamesIt() {
        let wide = NamedPlace(id: "town", name: "Town", latitude: 57.705, longitude: 11.9, radiusMeters: 1_000)
        #expect(NamedPlace.at(latitude: 57.7001, longitude: 11.9, in: [wide, home])?.name == "Home")
        #expect(NamedPlace.at(latitude: 57.71, longitude: 11.9, in: [wide, home])?.name == "Town")
        #expect(NamedPlace.at(latitude: 58, longitude: 11.9, in: [wide, home]) == nil)
        #expect(NamedPlace.at(latitude: nil, longitude: 11.9, in: [home]) == nil)
    }

    @Test func renamingKeepsIdentityAndReachesTheMileageLog() throws {
        let database = VehicleDatabase.inMemory()
        let ledger = database.history
        let saved = ledger.savePlace(home)
        var renamed = home
        renamed.name = "Studio"
        let again = ledger.savePlace(renamed)
        #expect(saved && again)
        #expect(ledger.namedPlaces() == [renamed])
        let trip = TripHistoryEntry(id: "1-2", vin: vin, startedAt: at(0), endedAt: at(10), distanceKm: 4,
                                    averageConsumption: nil, ambientTemperatureCelsius: nil,
                                    startLatitude: 57.7, startLongitude: 11.9, endLatitude: 58, endLongitude: 11.9)
        let line = try #require(ledger.mileageLines(vin: vin, trips: [trip]).first)
        #expect(line.startPlaceName == "Studio" && line.endPlaceName == nil && line.details.startPlace.isEmpty)
        #expect(MileageLogExport(lines: [line], ratePerKm: nil, currency: "SEK").csv().contains("Studio"))
        try database.clearAllStoredLocationsOrThrow()
        #expect(ledger.namedPlaces().isEmpty)
    }

    @Test @MainActor func removingAPlaceTurnsOffOnlyTheRulesThatWatchIt() {
        let scoped = ScopedPreferences(label: "NamedPlaces")
        let preferences = scoped.store
        let workspace = HistoryWorkspace(database: .inMemory(), preferences: preferences)
        preferences.locationTriggers = [
            LocationTrigger(event: .arrival, locationID: home.locationID, command: .startChargingOverride),
            LocationTrigger(event: .arrival, command: .startChargingOverride)
        ]
        let saved = workspace.savePlace(home)
        let removed = workspace.deletePlace(home)
        #expect(saved && removed)
        #expect(preferences.locationTriggers.map(\.isEnabled) == [false, true])
    }
}

@Suite struct HistoryUndoTests {
    @Test @MainActor func aRemovedTripComesBackOnceWithWhatWasWrittenOnIt() {
        let scoped = ScopedPreferences(label: "HistoryUndo")
        let database = VehicleDatabase.inMemory()
        let workspace = HistoryWorkspace(database: database, preferences: scoped.store)
        let trip = LoggedTrip(id: "logged-u", vin: vin, startedAt: at(0), endedAt: at(10), distanceKm: 4)
        let saved = workspace.saveLoggedTrip(trip, details: TripDetails(note: "Client"), purpose: .business)
        let removed = workspace.deleteLoggedTrip(id: trip.id, vin: vin)
        #expect(saved && removed)
        #expect(workspace.undoableRemoval == .trip)
        let restored = workspace.undoRemoval()
        #expect(restored)
        #expect(database.history.loggedTrips(for: vin) == [trip])
        #expect(database.history.tripDetails(for: vin)[trip.id]?.note == "Client")
        #expect(database.history.tripPurposes(for: vin)[trip.id] == .business)
        #expect(workspace.undoableRemoval == nil)
    }

    @Test @MainActor func aReversedImportCanBeUndoneButAnErasureCannot() throws {
        let scoped = ScopedPreferences(label: "HistoryUndo")
        let database = VehicleDatabase.inMemory()
        let workspace = HistoryWorkspace(database: database, preferences: scoped.store)
        let log = try JourneyLogImport.parse("Start Date,End Date,Distance in KM\n2026-03-02 08:00,2026-03-02 08:30,12\n",
                                             vin: vin)
        let added = database.history.importJourneys(log.journeys, fileName: "march.csv")
        let batch = try #require(workspace.importBatches(for: vin).first)
        let reversed = workspace.reverseImportBatch(id: batch.id, vin: vin)
        let restored = workspace.undoRemoval()
        #expect(added == 1 && reversed && restored)
        #expect(workspace.importBatches(for: vin).map(\.tripCount) == [1])

        let again = workspace.reverseImportBatch(id: batch.id, vin: vin)
        #expect(again)
        try database.wipeVehicleOrThrow(for: vin)
        #expect(workspace.undoableRemoval == nil)
        #expect(database.history.loggedTrips(for: vin).isEmpty)
    }
}

@Suite struct RepeatedRoutesTests {
    private func trip(_ id: String, day: Double, km: Double = 10, from: Double = 57.7, to: Double = 57.8,
                      celsius: Double? = nil, gap: Bool = false) -> TripHistoryEntry {
        TripHistoryEntry(id: id, vin: vin, startedAt: at(day * 1_440), endedAt: at(day * 1_440 + 10 + day),
                         distanceKm: km, averageConsumption: nil, ambientTemperatureCelsius: celsius,
                         startLatitude: from, startLongitude: 11.9, endLatitude: to, endLongitude: 11.9,
                         isReconciledGap: gap)
    }

    @Test func onlySimilarJourneysAreCompared() throws {
        let routes = RepeatedRoutes.routes(from: [
            trip("a", day: 1, celsius: -3), trip("b", day: 2, km: 10.8, from: 57.7005, celsius: 5),
            trip("c", day: 3),
            trip("back", day: 4, from: 57.8, to: 57.7), trip("detour", day: 5, km: 25),
            trip("slept", day: 6, gap: true)
        ])
        let route = try #require(routes.first)
        #expect(routes.count == 1 && route.trips.map(\.id) == ["c", "b", "a"])
        #expect(route.medianDistanceKm == 10)
        #expect(route.medianDuration == 12 * 60)
        #expect(route.temperatures.count == 2 && route.temperatures.range == -3...5)
        #expect(route.consumption.count == 0 && route.consumption.median == nil)
    }
}
