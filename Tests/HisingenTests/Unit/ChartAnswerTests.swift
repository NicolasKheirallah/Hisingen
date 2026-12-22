import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct ChartAnswerTests {
    private let start = Date(timeIntervalSince1970: 1_799_020_800)

    private func curve(_ powers: [Double?]) -> [HistoryInsights.ChargingCurvePoint] {
        powers.enumerated().map { index, power in
            .init(id: Int64(index), timestamp: start.addingTimeInterval(Double(index) * 300), soc: 40 + Double(index) * 2,
                  powerKw: power, voltageVolts: nil, currentAmps: nil)
        }
    }

    @Test func aSteadyChargeNamesWhereItSlowsDown() {
        let shape = HistoryInsights.chargeShape(curve([5, 9, 9.1, 9, 9.1, 9, 9, 9, 9.1, 7.5, 6.5, 5.5, 0]))
        #expect(shape == .steady(powerKw: 9, slowsFromSoc: 58, slowsAt: start.addingTimeInterval(2_700)))
        #expect(HistoryInsights.chargeShape(curve([9, 9, 9, 9, 9, 9])) == .steady(powerKw: 9, slowsFromSoc: nil, slowsAt: nil))
    }

    @Test func aFallingFastChargeNamesItsPeakAndAShortOneSaysNothing() {
        #expect(HistoryInsights.chargeShape(curve([60, 150, 120, 95, 70, 50, 30])) == .peak(powerKw: 150, soc: 42))
        #expect(HistoryInsights.chargeShape(curve([9, 9, nil, 9])) == nil)
    }

    private func bars(_ prices: [Double], minutes: Double = 60) -> [PriceHour] {
        prices.enumerated().map { index, price in
            PriceHour(start: start.addingTimeInterval(Double(index) * minutes * 60),
                      end: start.addingTimeInterval(Double(index + 1) * minutes * 60), price: price)
        }
    }

    @Test func theCheapestPeriodIsOneUnbrokenStretch() {
        // The single lowest hour sits alone; the four cheap hours together win.
        let hourly = bars([0.1, 3, 3, 3, 1, 1, 1, 1, 3])
        let period = PriceOutlook.cheapestPeriod(hourly)
        #expect(period?.start == start.addingTimeInterval(4 * 3_600) && period?.hours == 4 && period?.average == 1)
        #expect(hourly.filter { period?.contains($0) == true }.count == 4)
        let quarters = bars(hourly.flatMap { Array(repeating: $0.price, count: 4) }, minutes: 15)
        #expect(PriceOutlook.cheapestPeriod(quarters)?.start == period?.start)
    }

    @Test func noCheapestPeriodForAFlatShortOrBrokenOutlook() {
        #expect(PriceOutlook.cheapestPeriod(bars(Array(repeating: 2, count: 24))) == nil)
        #expect(PriceOutlook.cheapestPeriod(bars([1, 2, 3, 4, 5])) == nil)
        var broken = bars([5, 5, 1, 1, 1, 1, 5, 5, 5, 5])
        broken.remove(at: 3)
        #expect(PriceOutlook.cheapestPeriod(broken)?.start != start.addingTimeInterval(2 * 3_600))
        #expect(PriceOutlook.cheapestPeriod([]) == nil)
    }

    private func tyres(_ kilopascals: [TyrePosition: Double], reference: Double? = 250) -> [TyrePressureRecord] {
        kilopascals.enumerated().map { index, entry in
            .init(id: Int64(index), vin: "V", timestamp: start, position: entry.key, kilopascals: entry.value, referenceKilopascals: reference)
        }
    }

    @Test func tyresAreOnlyNormalWhenAllFourAreKnownAndTheCarAgrees() {
        let good = tyres([.frontLeft: 245, .frontRight: 246, .rearLeft: 244, .rearRight: 250])
        #expect(HistoryInsights.tyreFinding(good, reported: []) == .normal)
        #expect(HistoryInsights.tyreFinding(good, reported: [.init(position: .rearRight, kilopascals: nil, warning: .low)]) == .low(.rearRight))
        #expect(HistoryInsights.tyreFinding(good, reported: [.init(position: .rearRight, kilopascals: nil, warning: .sensorFault)]) == nil)
        #expect(HistoryInsights.tyreFinding(tyres([.frontLeft: 245, .frontRight: 246]), reported: []) == nil)
        #expect(HistoryInsights.tyreFinding(tyres([.frontLeft: 245, .frontRight: 246, .rearLeft: 244, .rearRight: 250], reference: nil),
                                            reported: []) == nil)
        #expect(HistoryInsights.tyreFinding(tyres([.frontLeft: 245, .frontRight: 220]), reported: []) == .low(.frontRight))
    }

    private func health(_ rows: [(Double, Double)]) -> [BatteryHealthRecord] {
        rows.enumerated().map { index, row in
            .init(id: Int64(index), vin: "V", timestamp: start.addingTimeInterval(Double(index) * 86_400), odometerKm: row.0,
                  stateOfHealthPct: row.1, degradationPct: 100 - row.1, effectiveUsableKwh: 70)
        }
    }

    @Test func theBatteryForecastWaitsForEnoughDistance() {
        let long = HistoryInsights.healthForecast(health([(10_000, 99), (15_000, 98.5), (20_000, 98), (25_000, 97.5)]))
        #expect(long.map { ($0.slope * 100).rounded() } == -100)
        #expect(long?.untilKm == 35_000)
        #expect(long.map { ($0.value(atKm: 35_000) * 10).rounded() } == 965)
        let short = HistoryInsights.healthForecast(health([(10_000, 99), (12_000, 98.8), (14_000, 98.6), (16_000, 98.4)]))
        #expect(short != nil && short?.untilKm == nil)
        #expect(HistoryInsights.healthForecast(health([(10_000, 99), (10_500, 98), (11_000, 97), (12_000, 96)])) == nil)
        #expect(HistoryInsights.healthForecast(health([(10_000, 97), (15_000, 97.5), (20_000, 98), (25_000, 98.5)]))?.untilKm == nil)
    }

    @Test func placesAreComparedInOneCurrencyAndUnnamedOnesAreNotNamed() {
        let row: (String, String?, Double, Double?) -> HistoryInsights.LocationCostRow = {
            .init(name: $0, currency: $1, sessionCount: 1, energyKwh: $2, totalCost: $3)
        }
        let rows = [row("Home", "kr", 100, 190), row("Work", "kr", 50, 70), row("Unknown", "kr", 10, 1), row("Ferry", "€", 10, 1)]
        let result = HistoryInsights.placeExtremes(rows, currency: "kr", excluding: "Unknown")
        #expect(result?.cheapest.name == "Work" && result?.dearest.name == "Home")
        #expect(HistoryInsights.placeExtremes([rows[0]], currency: "kr", excluding: "Unknown") == nil)
        #expect(HistoryInsights.placeExtremes(rows, currency: nil, excluding: "Unknown") == nil)
    }

    @Test func houseUseIsComparedOnlyWithAnEarlierWeek() {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        let days = (0..<21).map { (start: start.addingTimeInterval(Double($0) * 86_400), kwh: $0 < 14 ? 20.0 : 26) }
        let use = HistoryInsights.dailyUse(days, calendar: calendar)
        #expect(use?.average == 26 && use?.usual == 20 && use?.days == 7)
        #expect(use?.weekStart == days[14].start)
        let few = HistoryInsights.dailyUse(Array(days.suffix(9)), calendar: calendar)
        #expect(few?.usual == nil && few?.days == 9)
        #expect(HistoryInsights.dailyUse([], calendar: calendar) == nil)
    }
}
