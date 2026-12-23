import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The Log's figures: which trips count towards driving, what a trip used, and what the cards read.
@MainActor
@Suite struct LogFiguresTests {
    private static let vin = "YSMTEST0000000001"
    private static let start = Date(timeIntervalSince1970: 1_790_000_000)

    private func trip(_ id: String, from: TimeInterval, to: TimeInterval, km: Double,
                      gap: Bool = false) -> TripHistoryEntry {
        TripHistoryEntry(id: id, vin: Self.vin, startedAt: Self.start.addingTimeInterval(from),
                         endedAt: Self.start.addingTimeInterval(to), distanceKm: km, averageConsumption: nil,
                         ambientTemperatureCelsius: nil, startLatitude: nil, startLongitude: nil,
                         endLatitude: nil, endLongitude: nil, isReconciledGap: gap)
    }

    private func reading(_ id: Int64, _ offset: TimeInterval, _ value: Double, text: String? = nil) -> VehicleMetricRecord {
        VehicleMetricRecord(id: id, vin: Self.vin, timestamp: Self.start.addingTimeInterval(offset),
                            metric: "test", value: value, text: text, ref: nil)
    }

    // MARK: Gaps

    @Test func aGapCountsAsDistanceButNotAsDriving() {
        let trips = [trip("drive", from: 0, to: 1_800, km: 30), trip("gap", from: 10_000, to: 92_000, km: 269, gap: true)]
        #expect(trips.drivingTime == 1_800)
        #expect(trips.unrecordedKm == 269)
        #expect(HistoryInsights.longestTrip(from: trips)?.id == "drive")
        #expect(HistoryInsights.averageSpeedKmh(trips[1]) == nil)
        #expect(HistoryInsights.tripsByHourOfDay(from: trips).map(\.tripCount).reduce(0, +) == 1)
        #expect(HistoryInsights.tripsByWeekdayAndHour(trips).flatMap { $0 }.reduce(0, +) == 1)
        #expect(HistoryInsights.dailyDistance(from: trips).map(\.distanceKm).reduce(0, +) == 299)
    }

    // MARK: Trip energy

    @Test func aTripUsesTheEnergyCounterAcrossIt() throws {
        let filled = ConsumptionEstimate.fill(
            [trip("a", from: 3_600, to: 7_200, km: 40)],
            energy: [reading(1, 0, 5_000), reading(2, 5_400, 9_000), reading(3, 7_230, 13_000)],
            levels: [], capacityKwh: 0)
        let trip = try #require(filled.first)
        #expect(trip.consumptionIsEstimated)
        #expect(abs((trip.averageConsumption ?? 0) - 20) < 0.001)
    }

    @Test func aChargeInsideTheWindowLeavesTheTripUnknown() {
        let trips = [trip("a", from: 0, to: 7_200, km: 40)]
        let reset = [reading(1, 0, 9_000), reading(2, 3_600, 200), reading(3, 7_200, 9_500)]
        #expect(ConsumptionEstimate.fill(trips, energy: reset, levels: [], capacityKwh: 75)[0].averageConsumption == nil)
        let plugged = [reading(1, 0, 80), reading(2, 3_600, 75, text: "plugged"), reading(3, 7_200, 70)]
        #expect(ConsumptionEstimate.fill(trips, energy: [], levels: plugged, capacityKwh: 75)[0].averageConsumption == nil)
    }

    @Test func chargeLevelIsTheFallbackAndIgnoresRoundingSizedDrops() {
        let trips = [trip("a", from: 0, to: 3_600, km: 50)]
        let drop = [reading(1, 0, 80), reading(2, 3_600, 68)]
        let used = ConsumptionEstimate.fill(trips, energy: [], levels: drop, capacityKwh: 75)[0].averageConsumption
        #expect(abs((used ?? 0) - 18) < 0.001)
        let small = [reading(1, 0, 80), reading(2, 3_600, 78)]
        #expect(ConsumptionEstimate.fill(trips, energy: [], levels: small, capacityKwh: 75)[0].averageConsumption == nil)
    }

    @Test func gapsAndRecordedConsumptionAreLeftAlone() {
        var recorded = trip("logged", from: 0, to: 3_600, km: 50)
        recorded.averageConsumption = 17
        let drop = [reading(1, 0, 80), reading(2, 3_600, 60)]
        let filled = ConsumptionEstimate.fill([recorded, trip("gap", from: 0, to: 3_600, km: 50, gap: true)],
                                              energy: [], levels: drop, capacityKwh: 75)
        #expect(filled.map(\.averageConsumption) == [17, nil])
        #expect(filled.allSatisfy { !$0.consumptionIsEstimated })
    }

    // MARK: Between charges

    @Test func eachChargeCycleGivesOnePointFromItsLastReading() throws {
        func session(_ id: String, from: TimeInterval, to: TimeInterval) -> HistoricalChargingSession {
            HistoricalChargingSession(
                id: id, vin: Self.vin, startedAt: Self.start.addingTimeInterval(from),
                endedAt: Self.start.addingTimeInterval(to), startSoc: 20, endSoc: 80, energyDeliveredKwh: 40,
                peakPowerKw: 11, averagePowerKw: 10, locationName: nil, createdAt: Self.start)
        }
        func odometer(_ offset: TimeInterval, _ km: Double) -> HistoryInsights.OdometerPoint {
            .init(id: Int64(offset), timestamp: Self.start.addingTimeInterval(offset), odometerKm: km)
        }
        let sessions = [session("a", from: 0, to: 1_000), session("b", from: 50_000, to: 60_000)]
        let points = ConsumptionEstimate.betweenCharges(
            sessions: sessions,
            reported: [reading(1, 10_000, 30), reading(2, 40_000, 18)],
            energy: [reading(3, 61_000, 500), reading(4, 90_000, 20_000)],
            odometer: [odometer(0, 1_000), odometer(40_000, 1_200), odometer(90_000, 1_300)])
        #expect(points.map(\.kwhPer100Km) == [18, 20])
        #expect(points.map(\.distanceKm) == [200, 100])
        // 200 km at 18 and 100 km at 20.
        let average = try #require(HistoryInsights.averageEfficiency(of: points))
        #expect(abs(average - 18.667) < 0.001)
    }

    // MARK: Cards

    @Test func anUnknownPeakIsNotAveragedAsZero() {
        func session(peak: Double) -> HistoricalChargingSession {
            HistoricalChargingSession(id: UUID().uuidString, vin: Self.vin, startedAt: Self.start, endedAt: nil, startSoc: 20,
                                      endSoc: nil, energyDeliveredKwh: 1, peakPowerKw: peak, averagePowerKw: 0,
                                      locationName: nil, createdAt: Self.start)
        }
        #expect(HistoryInsights.averageObservedPeakKw([session(peak: 0), session(peak: 10), session(peak: 8)]) == 9)
        #expect(HistoryInsights.averageObservedPeakKw([session(peak: 0)]) == nil)
    }

    @Test func aSearchNarrowsTheListAndNothingElse() {
        let trips = [trip("a", from: 0, to: 600, km: 10), trip("b", from: 90_000, to: 90_600, km: 20)]
        let presentation = HistoryTripPresentation.build(
            from: trips, reportTrips: trips, purposes: ["a": .business], hidden: [], searchText: "nothing like this",
            sort: .newest, dateStrings: [:])
        #expect(presentation.trips.isEmpty)
        #expect(presentation.aggregateTrips.count == 2)
        #expect(presentation.mileageReports.map(\.totalKm).reduce(0, +) == 30)
    }

    @Test func hiddenTripsStayOutOfTheMonthlyMileage() {
        let trips = [trip("a", from: 0, to: 600, km: 10), trip("b", from: 900, to: 1_600, km: 20)]
        let presentation = HistoryTripPresentation.build(
            from: trips, reportTrips: trips, hidden: ["b"], searchText: "", sort: .newest, dateStrings: [:])
        #expect(presentation.mileageReports.map(\.totalKm).reduce(0, +) == 10)
    }

    @Test func thePeriodReportReadsTheSameTripsAsTheLog() async {
        let scoped = ScopedPreferences(label: "LogFigures")
        let database = VehicleDatabase.inMemory()
        for step in 0..<2 {
            _ = database.history.recordTelemetry(
                vin: Self.vin, odometerKm: 1_000 + Double(step) * 40, tripManualKm: nil, tripAutoKm: nil,
                avgConsumption: nil, consumptionUnit: nil, ambientTempC: nil, latitude: nil, longitude: nil,
                timestamp: Self.start.addingTimeInterval(Double(step) * 1_200))
        }
        let added = LoggedTrip(id: LoggedTrip.idPrefix + "x", vin: Self.vin, startedAt: Self.start.addingTimeInterval(40_000),
                               endedAt: Self.start.addingTimeInterval(42_000), distanceKm: 25)
        #expect(database.history.saveLoggedTrip(added, details: TripDetails(), purpose: nil))
        let workspace = HistoryWorkspace(database: database, preferences: scoped.store)
        let period = ReportPeriod(cadence: .monthly, start: Self.start.addingTimeInterval(-86_400),
                                  end: Self.start.addingTimeInterval(5 * 86_400))
        func distances() async -> [Double] {
            await workspace.periodReport(vin: Self.vin, vehicleName: "", period: period, redacted: true)
                .trips.map(\.distanceKm).sorted()
        }
        #expect(await distances() == [25, 40])
        scoped.store.setTripHidden(true, id: added.id, for: Self.vin)
        #expect(await distances() == [40])
    }

    @Test func aTripIsPricedAtWhatChargingCostThatMonth() throws {
        func charge(_ day: Double, _ kwh: Double, _ cost: Double?) -> PeriodReportCharge {
            PeriodReportCharge(startedAt: Self.start.addingTimeInterval(day * 86_400), energyKwh: kwh, cost: cost)
        }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try #require(TimeZone(identifier: "UTC"))
        let month = try #require(calendar.dateInterval(of: .month, for: Self.start))
        let next = month.end.timeIntervalSince(Self.start) / 86_400 + 1
        let prices = PaidEnergyPrices([charge(0, 10, 30), charge(0, 30, 50), charge(0, 99, nil), charge(next, 10, nil)], calendar: calendar)
        #expect(prices.price(at: month.start) == 2)
        #expect(prices.price(at: month.end.addingTimeInterval(-1)) == 2)
        #expect(prices.price(at: month.end) == nil, "a month without a recorded cost has no price of its own")
    }

    @Test func aLongSeriesKeepsItsNewestRowsAndBothChartEnds() {
        let database = VehicleDatabase.inMemory()
        for step in 0..<5 {
            database.history.recordMetric(vin: Self.vin, metric: .batteryLevel, value: Double(step),
                                          timestamp: Self.start.addingTimeInterval(Double(step) * 60))
        }
        #expect(database.history.metrics(for: Self.vin, metric: .batteryLevel, limit: 2).map(\.value) == [3, 4])
        let thinned = VehicleHistoryLedger.thinned(Array(0..<1_000), to: 11)
        #expect(thinned.count == 11 && thinned.first == 0 && thinned.last == 999)
    }
}
