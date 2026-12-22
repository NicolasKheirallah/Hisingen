import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite struct LoggedTripTests {
    private static let vin = "YSMTEST0000000001"
    private static let start = Date(timeIntervalSince1970: 1_790_000_000)

    private func detected(_ id: String, from: TimeInterval, to: TimeInterval, km: Double, gap: Bool = false,
                          celsius: Double? = nil) -> TripHistoryEntry {
        TripHistoryEntry(id: id, vin: Self.vin, startedAt: Self.start.addingTimeInterval(from),
                         endedAt: Self.start.addingTimeInterval(to), distanceKm: km, averageConsumption: nil,
                         ambientTemperatureCelsius: celsius, startLatitude: nil, startLongitude: nil,
                         endLatitude: nil, endLongitude: nil, isReconciledGap: gap)
    }

    private func logged(_ id: String, from: TimeInterval, to: TimeInterval, km: Double) -> LoggedTrip {
        LoggedTrip(id: LoggedTrip.idPrefix + id, vin: Self.vin, startedAt: Self.start.addingTimeInterval(from),
                   endedAt: Self.start.addingTimeInterval(to), distanceKm: km)
    }

    @Test func aLoggedTripComesOffTheGapItWasDrivenIn() {
        let trips = LoggedTrip.merge([logged("a", from: 3_600, to: 5_400, km: 30)],
                                     into: [detected("gap", from: 0, to: 40_000, km: 50, gap: true)])
        #expect(trips.map(\.distanceKm).reduce(0, +) == 50)
        #expect(trips.first { $0.id == "gap" }?.distanceKm == 20)
    }

    @Test func aDetectedTripFullyLoggedByHandDisappears() {
        let trips = LoggedTrip.merge([logged("a", from: 0, to: 900, km: 10.4)],
                                     into: [detected("same", from: 60, to: 960, km: 10)])
        #expect(trips.map(\.id) == ["logged-a"])
    }

    @Test func aLoggedTripTakesTheTemperatureOfTheTripItWasDrivenInButNotOfAGap() {
        let trip = logged("a", from: 3_600, to: 5_400, km: 30)
        let driven = LoggedTrip.merge([trip], into: [detected("same", from: 3_500, to: 5_500, km: 30, celsius: -4)])
        #expect(driven.map(\.ambientTemperatureCelsius) == [-4])
        let slept = LoggedTrip.merge([trip], into: [detected("gap", from: 0, to: 40_000, km: 30, gap: true, celsius: -4)])
        #expect(slept.map(\.ambientTemperatureCelsius) == [nil])
    }

    @Test func unrelatedTripsStayAsTheyWere() {
        let other = detected("other", from: 90_000, to: 91_000, km: 12)
        #expect(LoggedTrip.merge([logged("a", from: 0, to: 900, km: 5)], into: [other]).map(\.id) == ["other", "logged-a"])
        #expect(LoggedTrip.merge([], into: [other]) == [other])
    }

    @Test func theFormTakesDistanceFromTheOdometer() {
        let end = Self.start.addingTimeInterval(600)
        let read = LoggedTripValidation.validate(distanceText: "", startOdometerText: "1000", endOdometerText: "1025,5",
                                                 startedAt: Self.start, endedAt: end, unit: .kilometers)
        #expect(read.isValid)
        #expect(read.distanceKm == 25.5)
        let miles = LoggedTripValidation.validate(distanceText: "10", startOdometerText: "", endOdometerText: "",
                                                  startedAt: Self.start, endedAt: end, unit: .miles)
        #expect(abs((miles.distanceKm ?? 0) - 16.09) < 0.01)
        for (distance, first, last) in [("", "", ""), ("-3", "", ""), ("5", "20", "10"), ("5", "abc", "")] {
            #expect(!LoggedTripValidation.validate(distanceText: distance, startOdometerText: first, endOdometerText: last,
                                                   startedAt: Self.start, endedAt: end, unit: .kilometers).isValid)
        }
        #expect(!LoggedTripValidation.validate(distanceText: "5", startOdometerText: "", endOdometerText: "",
                                               startedAt: end, endedAt: Self.start, unit: .kilometers).isValid)
    }

    @Test func storedTripsReachHistoryAndCanBeEditedAndDeleted() throws {
        let database = VehicleDatabase.inMemory()
        let ledger = database.history
        let trip = logged("a", from: 0, to: 900, km: 14)
        #expect(ledger.saveLoggedTrip(trip, details: TripDetails(startPlace: " Home ", endPlace: "Office", note: "Client"),
                                      purpose: .business))
        #expect(ledger.derivedTrips(for: Self.vin).map(\.id) == [trip.id])
        #expect(ledger.tripDetails(for: Self.vin)[trip.id] == TripDetails(startPlace: "Home", endPlace: "Office", note: "Client"))
        #expect(ledger.tripPurposes(for: Self.vin)[trip.id] == .business)
        #expect(ledger.loggedTrips(for: "OTHER").isEmpty)

        try database.clearStoredLocationsOrThrow(for: Self.vin)
        #expect(ledger.tripDetails(for: Self.vin)[trip.id] == TripDetails(note: "Client"))

        try database.pruneAgedHistoryOrThrow(tripTagsOlderThanDays: -1, vacuum: .whenFragmented)
        #expect(ledger.tripPurposes(for: Self.vin)[trip.id] == .business)

        #expect(ledger.deleteLoggedTrip(id: trip.id, vin: Self.vin))
        #expect(ledger.loggedTrips(for: Self.vin).isEmpty)
        #expect(ledger.tripDetails(for: Self.vin).isEmpty)
        #expect(ledger.tripPurposes(for: Self.vin).isEmpty)
    }

    @Test func importingTwiceAddsNothingAndKeepsEdits() throws {
        let ledger = VehicleDatabase.inMemory().history
        let csv = """
        Start Date,End Date,Start Address,End Address,Distance in KM,Category
        "2026-06-10, 08:12","2026-06-10, 08:40","Road 1","Road 2",21.4,Business
        """
        let journeys = try JourneyLogImport.parse(csv, vin: Self.vin).journeys
        #expect(ledger.importJourneys(journeys) == 1)
        _ = ledger.setTripDetails(TripDetails(note: "Edited"), tripID: journeys[0].trip.id, vin: Self.vin)
        #expect(ledger.importJourneys(journeys) == 0)
        #expect(ledger.tripDetails(for: Self.vin)[journeys[0].trip.id]?.note == "Edited")
        #expect(ledger.tripPurposes(for: Self.vin)[journeys[0].trip.id] == .business)
    }
}

@Suite struct JourneyLogImportTests {
    private let utc = TimeZone(identifier: "UTC")!

    private func parse(_ text: String) throws -> JourneyLogImport {
        try JourneyLogImport.parse(text, vin: "YSMTEST0000000001", timeZone: utc)
    }

    @Test func readsEveryKnownColumn() throws {
        let log = try parse("""
        Start Date,End Date,Start Address,End Address,Distance in KM,Consumption in Kwh,Category,Start Latitude,Start Longitude,End Latitude,End Longitude,Start Odometer,End Odometer,Comments
        "2026-06-10, 08:12","2026-06-10, 08:42","Road 1, Town",Road 2,20,3.6,Private,57.1,12.1,57.2,12.2,24813,24833,"Said ""hi"" twice"
        """)
        let journey = try #require(log.journeys.first)
        #expect(journey.trip.startedAt == Format.iso8601.date(from: "2026-06-10T08:12:00Z"))
        #expect(journey.trip.endedAt.timeIntervalSince(journey.trip.startedAt) == 1_800)
        #expect(journey.trip.distanceKm == 20)
        #expect(abs((journey.trip.averageConsumption ?? 0) - 18) < 0.001)
        #expect(journey.trip.endOdometerKm == 24_833)
        #expect(journey.trip.startLatitude == 57.1)
        #expect(journey.details == TripDetails(startPlace: "Road 1, Town", endPlace: "Road 2", note: "Said \"hi\" twice"))
        #expect(journey.purpose == .privateTrip)
    }

    @Test func readsSemicolonsDecimalCommasAndWindowsLineEndings() throws {
        let log = try parse("\u{FEFF}Started;Stopped;Distance (km);Start odometer (km)\r\n10.06.2026 08:12;10.06.2026 08:42;12,5;24.813\r\n")
        #expect(log.journeys.first?.trip.distanceKm == 12.5)
        #expect(log.journeys.first?.trip.startOdometerKm == 24_813)
    }

    @Test func oneMonthFirstDateSettlesTheWholeFile() throws {
        let log = try parse("""
        Start,End,Distance (miles)
        06/05/2026 08:00,06/05/2026 08:30,10
        06/25/2026 08:00,06/25/2026 08:30,10
        """)
        #expect(log.journeys.map(\.trip.startedAt) == ["2026-06-05T08:00:00Z", "2026-06-25T08:00:00Z"].map { Format.iso8601.date(from: $0) })
        #expect(abs((log.journeys.first?.trip.distanceKm ?? 0) - 16.09) < 0.01)
    }

    @Test(arguments: [("05/06/2026 08:00,05/06/2026 08:30", "2026-06-05T08:00:00Z"),
                      ("05-06-2026 08:00,05-06-2026 08:30", "2026-06-05T08:00:00Z"),
                      ("05.06.2026 08:00,05.06.2026 08:30", "2026-06-05T08:00:00Z"),
                      ("2026/06/05 08:00,2026/06/05 08:30", "2026-06-05T08:00:00Z")])
    func readsAnAmbiguousDateDayFirst(times: String, expected: String) throws {
        let log = try parse("Start,End,Distance\n\(times),10\n")
        #expect(log.journeys.first?.trip.startedAt == Format.iso8601.date(from: expected))
    }

    @Test func skipsRowsThatAreNotTripsAndRefusesOtherFiles() throws {
        let log = try parse("""
        Start,End,Distance
        2026-06-10 08:00,2026-06-10 08:30,10
        2026-06-10 09:00,2026-06-10 08:30,10
        2026-06-10 09:00,2026-06-10 09:30,
        soon,later,4
        """)
        #expect(log.journeys.count == 1)
        #expect(log.skippedRows == 3)
        #expect(throws: JourneyLogImport.Failure.notAJourneyLog) { try parse("Name,Age\nA,3\n") }
        #expect(throws: JourneyLogImport.Failure.notAJourneyLog) { try parse("") }
        #expect(throws: JourneyLogImport.Failure.noJourneys) { try parse("Start,End,Distance\nx,y,z\n") }
    }

    @Test func numbersFollowTheirMarks() {
        #expect(JourneyLogImport.number("1,234.5") == 1_234.5)
        #expect(JourneyLogImport.number("1.234,5") == 1_234.5)
        #expect(JourneyLogImport.number("12,345") == 12.345)
        #expect(JourneyLogImport.number("24,813", wholeNumber: true) == 24_813)
        #expect(JourneyLogImport.number("") == nil)
        #expect(JourneyLogImport.number("inf") == nil)
    }
}

@Suite struct MileageLogExportTests {
    @Test func onlyBusinessTripsEarnMoneyAndTextStaysText() {
        func line(_ purpose: TripPurpose?, _ details: TripDetails, id: String) -> MileageLogExport.Line {
            let start = Date(timeIntervalSince1970: 1_790_000_000)
            return .init(trip: TripHistoryEntry(id: id, vin: "V", startedAt: start, endedAt: start.addingTimeInterval(1_800),
                                                distanceKm: 40, averageConsumption: nil, ambientTemperatureCelsius: nil,
                                                startLatitude: nil, startLongitude: nil, endLatitude: nil, endLongitude: nil),
                         details: details, purpose: purpose, startOdometerKm: 100, endOdometerKm: 140)
        }
        let log = MileageLogExport(lines: [
            line(.business, TripDetails(startPlace: "Road 1, Town", endPlace: "Office", note: "=1+1"), id: "1-2"),
            line(.privateTrip, TripDetails(), id: "logged-x")
        ], ratePerKm: 2.5, currency: "kr")
        #expect(log.totalAmount == 100)
        let rows = log.csv(timeZone: TimeZone(identifier: "UTC")!).split(separator: "\n")
        #expect(rows.count == 3)
        #expect(rows[1].hasSuffix("\"Road 1, Town\",Office,100,140,40.0,Business,'=1+1,2.50,100.00,kr,Vehicle data"))
        #expect(rows[2].hasSuffix(",100,140,40.0,Private,,,,,Driver"))
        #expect(rows[0].split(separator: ",").count == 14)
    }
}
