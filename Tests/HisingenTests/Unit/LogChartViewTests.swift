import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct LogChartViewTests {
    /// Monday 4 January 2027, midnight UTC.
    private let monday = Date(timeIntervalSince1970: 1_799_020_800)
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        calendar.firstWeekday = 2
        return calendar
    }

    private func trip(_ day: Int, _ hour: Int) -> TripHistoryEntry {
        let start = monday.addingTimeInterval(Double(day * 24 + hour) * 3_600)
        return .init(id: "\(day)-\(hour)", vin: "V", startedAt: start, endedAt: start.addingTimeInterval(600), distanceKm: 10,
                     averageConsumption: nil, ambientTemperatureCelsius: nil, startLatitude: nil, startLongitude: nil,
                     endLatitude: nil, endLongitude: nil)
    }

    @Test func aStoredViewFromAnotherChartFallsBackToTheDefault() {
        #expect(LogChart.tyres.view(stored: nil) == .tyrePanels)
        #expect(LogChart.tyres.view(stored: "tyreTargets") == .tyreTargets)
        #expect(LogChart.tyres.view(stored: "calendar") == .tyrePanels)
        #expect(LogChart.allCases.allSatisfy { $0.views.contains($0.defaultView) && Set($0.views).count == $0.views.count })
    }

    @Test func tripsLandOnTheirWeekdayHourAndDayPart() {
        let trips = [trip(0, 7), trip(0, 7), trip(2, 16), trip(5, 23)]
        let grid = HistoryInsights.tripsByWeekdayAndHour(trips, calendar: calendar)
        #expect(grid[0][7] == 2 && grid[2][16] == 1 && grid[5][23] == 1)
        let parts = HistoryInsights.tripsByDayPart(trips, calendar: calendar)
        #expect(parts.first { $0.part == .morning }?.weekday == 2)
        #expect(parts.first { $0.part == .evening }?.weekend == 1)
    }

    @Test func runningDistanceCountsFromTheLastReadingBeforeThePeriod() {
        let points = [(-1.0, 100.0), (0.5, 130), (0.9, 150), (3, 210), (40, 900)].enumerated().map { index, item in
            HistoryInsights.OdometerPoint(id: Int64(index), timestamp: monday.addingTimeInterval(item.0 * 86_400), odometerKm: item.1)
        }
        let running = HistoryInsights.runningDistance(from: points, start: monday, end: monday.addingTimeInterval(31 * 86_400), calendar: calendar)
        #expect(running.map(\.day) == [0, 3])
        #expect(running.map(\.distanceKm) == [50, 110])
    }

    @Test func theDistributionKeepsEveryReadingInRoundBins() {
        let bins = HistoryInsights.distribution([12.2, 13, 18, 18.4, 26, .infinity])
        #expect(bins.reduce(0) { $0 + $1.count } == 5)
        #expect(bins.count <= 10 && bins.first?.lower == 12)
        #expect(HistoryInsights.distribution([18, 18]).isEmpty)
    }

    @Test func aTemperatureBandNeedsTwoTrips() {
        let bands = HistoryInsights.consumptionByTemperature([(-1, 24), (-4, 26), (7, 20), (22, 16), (24, 18)])
        #expect(bands.map(\.lowerCelsius) == [-5, 20])
        #expect(bands.map(\.average) == [25, 17])
    }

    @Test func energyIsSplitAcrossPriceSlotsAndGapsAreLeftOut() {
        let sample: (Double, Double?) -> HistoryInsights.ChargingCurvePoint = { minute, power in
            .init(id: Int64(minute), timestamp: monday.addingTimeInterval(minute * 60), soc: 50, powerKw: power, voltageVolts: nil, currentAmps: nil)
        }
        let slots = HistoryInsights.pricedEnergy(
            curve: [sample(10, 6), sample(20, 6), sample(60, 6), sample(70, nil)],
            prices: [.init(start: monday, end: monday.addingTimeInterval(900), pricePerKwh: 2)])
        #expect(slots.map(\.kwh).map { ($0 * 100).rounded() } == [50, 50, 100])
        #expect(slots.map(\.pricePerKwh) == [2, nil, nil])
    }

    @Test func levelsHoldUntilTheNextReadingAndLongGapsDoNotCount() {
        let level: (Double, Double) -> VehicleMetricRecord = { hour, value in
            .init(id: Int64(hour), vin: "V", timestamp: monday.addingTimeInterval(hour * 3_600), metric: "soc", value: value, text: nil, ref: nil)
        }
        let time = HistoryInsights.timeByLevel([level(0, 10), level(1, 50), level(3, 90), level(30, 90)])
        #expect(time == .init(low: 3_600, middle: 7_200, high: 0))
    }

    @Test func aHealthTrendNeedsFourReadings() {
        let record: (Int, Double) -> BatteryHealthRecord = { index, value in
            .init(id: Int64(index), vin: "V", timestamp: monday.addingTimeInterval(Double(index) * 86_400), odometerKm: Double(index) * 1_000,
                  stateOfHealthPct: value, degradationPct: 0, effectiveUsableKwh: 70)
        }
        #expect(HistoryInsights.healthTrend([record(0, 98), record(1, 97), record(2, 96)]) == nil)
        let trend = HistoryInsights.healthTrend([record(0, 98), record(1, 97), record(2, 96), record(3, 95)])
        #expect(trend.map { abs($0.startPct - 98) < 0.001 && abs($0.endPct - 95) < 0.001 && $0.deviation < 0.001 } == true)
    }

    @Test func warmUpIsTimedOnlyOverCloseReadings() {
        let reading: (Double, Double?) -> HistoryInsights.ClimateReading = { minute, inside in
            .init(timestamp: monday.addingTimeInterval(minute * 60), interiorCelsius: inside, requestedCelsius: 21)
        }
        let outside = [(date: monday, celsius: -3.0)]
        let runs = HistoryInsights.warmUps([reading(0, 2), reading(6, 12), reading(14, 20.5), reading(20, 21)], outside: outside)
        #expect(runs.map(\.minutes) == [14] && runs.first?.outsideCelsius == -3)
        #expect(HistoryInsights.warmUps([reading(0, 2), reading(60, 21)], outside: outside).isEmpty)
        #expect(HistoryInsights.warmUps([reading(0, 2), reading(14, 21)], outside: []).isEmpty)
    }

    @Test func theCheapestFifthIsNeverEmpty() {
        let bars = [3.0, 1, 2].enumerated().map { index, price in
            PriceHour(start: monday.addingTimeInterval(Double(index) * 3_600), end: monday.addingTimeInterval(Double(index + 1) * 3_600), price: price)
        }
        #expect(PriceOutlook.cheapest(bars) == [bars[1].start])
    }

    @Test func cabinReadingsAreDenseOnlyWhileTheCabinSettles() {
        let history = VehicleDatabase.inMemory().history
        let record: (Double, Double, Bool) -> Bool = { minute, inside, running in
            history.recordCabinClimate(vin: "V", interiorCelsius: inside, requestedCelsius: 21, climateRunning: running,
                                       timestamp: monday.addingTimeInterval(minute * 60))
        }
        #expect(record(0, 5, true))
        #expect(!record(2, 7, true))
        #expect(record(6, 12, true))
        #expect(record(12, 21, true), "The reading that settles the cabin ends the run")
        #expect(!record(18, 21, true))
        #expect(!record(24, 5, false))
    }

    @Test func eachMonthIsNamedOnceAtItsMiddle() {
        let days = { (count: Double) in monday.addingTimeInterval(-3 * 86_400)...monday.addingTimeInterval(count * 86_400) }
        let two = HistoryTimeAxis.monthMiddles(in: days(40), calendar: calendar)
        #expect(two.map { calendar.component(.month, from: $0) } == [1, 2])
        #expect(two.map { calendar.component(.day, from: $0) } == [16, 15])
        let year = HistoryTimeAxis.monthMiddles(in: days(361), calendar: calendar)
        #expect(year.map { calendar.component(.month, from: $0) } == [1, 4, 7, 10])
    }

    /// "driving" contains "vin", which the transfer's identity filter rejects.
    @MainActor
    @Test func everyChartChoiceMovesWithASettingsExport() throws {
        let source = ScopedPreferences(label: "ChartViewSource"), target = ScopedPreferences(label: "ChartViewTarget")
        for chart in LogChart.allCases { source.store.d.set(chart.views[1].rawValue, forKey: chart.storageKey) }
        try target.store.importSettingsPropertyList(source.store.exportSettingsPropertyList())
        for chart in LogChart.allCases {
            #expect(chart.view(stored: target.store.d.string(forKey: chart.storageKey)) == chart.views[1])
        }
    }
}
