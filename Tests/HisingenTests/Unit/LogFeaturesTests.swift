import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Log features")
struct LogFeaturesTests {
    private static let day = 86_400.0
    private let start = Date(timeIntervalSince1970: 1_790_000_000)

    private func trip(_ id: String, day: Double, km: Double = 20, use: Double? = 18, celsius: Double? = nil,
                      from: (Double, Double)? = nil, to: (Double, Double)? = nil, gap: Bool = false) -> TripHistoryEntry {
        let begins = start.addingTimeInterval(day * Self.day)
        return TripHistoryEntry(id: id, vin: "TEST", startedAt: begins, endedAt: begins.addingTimeInterval(1_800), distanceKm: km,
                                averageConsumption: use, ambientTemperatureCelsius: celsius, startLatitude: from?.0,
                                startLongitude: from?.1, endLatitude: to?.0, endLongitude: to?.1, isReconciledGap: gap)
    }

    private func session(_ id: String, day: Double, kwh: Double = 30, average: Double = 80, peak: Double = 120, soc: Double = 20,
                         place: String? = nil) -> HistoricalChargingSession {
        let begins = start.addingTimeInterval(day * Self.day)
        return HistoricalChargingSession(id: id, vin: "TEST", startedAt: begins, endedAt: begins.addingTimeInterval(3_600), startSoc: soc,
                                         endSoc: 80, energyDeliveredKwh: kwh, peakPowerKw: peak, averagePowerKw: average,
                                         locationName: place, createdAt: begins)
    }

    @Test func aPeriodIsComparedOnlyWhenTheLogCoversTheOneBefore() {
        let range = start.addingTimeInterval(30 * Self.day)...start.addingTimeInterval(60 * Self.day)
        let trips = [trip("old", day: -2), trip("before", day: 10, km: 100), trip("now", day: 40, km: 150)]
        #expect(LogPeriodTotals.previous(of: range, trips: trips, sessions: [], recordedSince: start.addingTimeInterval(-2 * Self.day))?.distanceKm == 100)
        #expect(LogPeriodTotals.previous(of: range, trips: trips, sessions: [], recordedSince: start.addingTimeInterval(5 * Self.day)) == nil)
        #expect(LogPeriodTotals.change(150, from: 100) == 50)
        #expect(LogPeriodTotals.change(150, from: 0) == nil)
        #expect(LogPeriodTotals.change(320, from: 26) == nil, "almost nothing before is no basis for a percentage")
        #expect(LogPeriodTotals.change(0, from: 100) == -100)
    }

    @Test func aBudgetForecastWaitsThreeDaysAndThenFollowsThePace() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        let second = try #require(calendar.date(from: DateComponents(year: 2026, month: 11, day: 2, hour: 12)))
        let eleventh = try #require(calendar.date(from: DateComponents(year: 2026, month: 11, day: 11)))
        #expect(BudgetStatus(budget: 300, spent: 40, now: second, calendar: calendar)?.forecast == nil)
        let status = try #require(BudgetStatus(budget: 300, spent: 200, now: eleventh, calendar: calendar))
        #expect(abs((status.forecast ?? 0) - 600) < 0.01)
        #expect(!status.isOver && status.headsOver)
        #expect(BudgetStatus(budget: nil, spent: 200) == nil)
    }

    @Test func aLeaseIsHeldAgainstAnEvenPace() throws {
        let terms = LeaseTerms(startDate: start, endDate: start.addingTimeInterval(1_000 * Self.day), allowedKm: 40_000,
                               startOdometerKm: 10, excessPricePerKm: 1.5)
        let progress = try #require(LeaseProgress(terms, odometerKm: 12_010, now: start.addingTimeInterval(250 * Self.day)))
        #expect(progress.expectedKm == 10_000 && progress.aheadKm == 2_000)
        #expect(progress.projectedKm == 48_000 && progress.excessCost == 12_000)
        #expect(abs((progress.kmPerDayLeft ?? 0) - 28_000 / 750) < 0.001)
        #expect(LeaseProgress(terms, odometerKm: 5, now: start.addingTimeInterval(Self.day)) == nil, "an odometer below the start is a mistake")
    }

    @Test func aChargingPlanCountsItsFee() throws {
        let plan = PublicChargingPlan(network: "Ionity", pricePerKwh: 4, regularPricePerKwh: 7, monthlyFee: 120)
        let sessions = [session("a", day: 1, kwh: 50, place: "IONITY Varberg"), session("b", day: 2, kwh: 30, place: "Home")]
        let result = try #require(PublicChargingPlanResult.build([plan], sessions: sessions, days: 30.44).first)
        #expect(result.energyKwh == 50 && result.sessionCount == 1)
        #expect(abs((result.saved ?? 0) - 30) < 0.001)
        #expect(result.breakEvenKwhPerMonth == 40)
    }

    @Test func petrolIsComparedOnlyWithBothOfItsFigures() {
        #expect(PetrolComparison(distanceKm: 1_000, electricCost: 400, pricePerLitre: 18, litresPer100Km: 7)?.saved == 860)
        #expect(PetrolComparison(distanceKm: 1_000, electricCost: 400, pricePerLitre: 18, litresPer100Km: nil) == nil)
        #expect(PetrolComparison(distanceKm: 1_000, electricCost: nil, pricePerLitre: 18, litresPer100Km: 7) == nil)
    }

    @Test func aThirstyDriveIsHeldAgainstDrivesOfItsLength() {
        var trips = (0..<9).map { trip("t\($0)", day: Double($0), km: 20, use: 18) }
        #expect(LogFinding.find(trips: trips, slowCharges: 0, parkedLossPerDay: 0.5, tyres: []).isEmpty)
        trips.append(trip("cold", day: 20, km: 22, use: 27))
        trips.append(trip("short", day: 21, km: 3, use: 45))
        let found = LogFinding.find(trips: trips, slowCharges: 2, parkedLossPerDay: 3, tyres: [])
        #expect(found.map(\.section) == ["trips", "charging-sessions", "battery-health"])
        guard case .thirstyTrip(let id, _, let percent) = found[0].kind else { Issue.record("the drive is not named"); return }
        #expect(id == "cold" && percent == 50)
    }

    @Test func aRouteNeedsThreeDrivesTheSameWay() throws {
        let home = (57.70, 11.97), office = (57.75, 12.05)
        let places = [NamedPlace(name: "Home", latitude: home.0, longitude: home.1)]
        let there = (0..<3).map { trip("t\($0)", day: Double($0), km: 10 + Double($0), from: home, to: office) }
        let back = (0..<2).map { trip("b\($0)", day: Double($0) + 0.4, from: office, to: home) }
        let routes = RepeatedRoute.build(from: there + back, details: [:], places: places)
        let route = try #require(routes.first)
        #expect(routes.count == 1 && route.count == 3 && route.averageKm == 11)
        #expect(route.start == "Home" && route.end == nil)
    }

    @Test func aChargeIsComparedWithEarlierOnesOfItsKind() throws {
        let earlier = (0..<3).map { session("p\($0)", day: Double($0), average: 80) }
        let slowAtHome = (0..<5).map { session("h\($0)", day: Double($0), average: 7, peak: 11) }
        let peers = try #require(SessionPeers(session("now", day: 9, average: 100), among: earlier + slowAtHome))
        #expect(peers.count == 3 && peers.percentFaster == 25)
        #expect(SessionPeers(session("now", day: 9, average: 100, soc: 60), among: earlier) == nil)
    }

    @Test func parkedLossIsSplitByTemperature() {
        let calendar = Calendar.current
        let first = calendar.startOfDay(for: start)
        let days = (0..<4).map { HistoryInsights.ParkedDrainDay(day: calendar.date(byAdding: .day, value: $0, to: first) ?? first, percentLost: $0 < 2 ? 3 : 1, hours: 24) }
        let temperatures = days.enumerated().map { (date: $1.day.addingTimeInterval(3_600), celsius: $0 < 2 ? -5.0 : 15.0) }
        let bands = ParkedLossByTemperature.build(days: days, temperatures: temperatures)
        #expect(bands.map(\.band) == [.freezing, .mild])
        #expect(bands.map(\.percentPerDay) == [3, 1])
    }

    @Test func aYearLeavesUnrecordedStretchesOutOfItsRecords() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        let year = calendar.component(.year, from: start)
        let trips = [trip("a", day: 1, km: 40, celsius: 8), trip("b", day: 2, km: 60, celsius: -3), trip("gap", day: 3, km: 500, gap: true)]
        let review = try #require(YearReview(year: year, trips: trips, sessions: [session("s", day: 1)], calendar: calendar))
        #expect(review.distanceKm == 600 && review.tripCount == 2)
        #expect(review.longestTrip?.id == "b" && review.busiestDay?.km == 60 && review.coldestTrip?.id == "b")
        #expect(YearReview(year: year - 3, trips: trips, sessions: [], calendar: calendar) == nil)
    }
}
