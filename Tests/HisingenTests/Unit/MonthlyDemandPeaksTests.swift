import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct MonthlyDemandPeaksTests {
    private let calendar = ElectricityPriceService.stockholmCalendar

    @Test
    func monthlyRanksRespectTheRuleAndDiscardIncompleteHours() {
        let readings = [
            hour(1, 10, 7), hour(1, 11, 6), hour(2, 2, 10), hour(3, 10, 4),
            hour(5, 10, 100), hour(6, 10, 200)
        ]
        let now = date(5, 10).addingTimeInterval(1_800)
        let distinct = MonthlyDemandPeaks(hours: readings, rule: .distinctDays, now: now)
        #expect(distinct.topThree.map(\.kw) == [10, 7, 4])
        let all = MonthlyDemandPeaks(hours: readings, rule: .allHours, now: now)
        #expect(all.topThree.map(\.kw) == [10, 7, 6])
        let weighted = MonthlyDemandPeaks(hours: readings, rule: .halfNight, now: now)
        #expect(weighted.topThree.map(\.kw) == [7, 5, 4])
    }

    @Test
    func capUsesBaselineAndOnlyTheChargingMinutesInEachHour() throws {
        let readings = [hour(1, 10, 1), hour(2, 10, 2), hour(3, 10, 3), hour(1, 11, 1)]
        let model = MonthlyDemandPeaks(hours: readings, rule: .distinctDays, now: date(4, 9))
        let start = date(4, 10)
        #expect(model.fits(DateInterval(start: start, duration: 1_800), chargerKw: 4, capKw: 5))
        #expect(!model.fits(DateInterval(start: start, duration: 3_600), chargerKw: 4, capKw: 5))
        #expect(!model.fits(DateInterval(start: start, duration: 5_400), chargerKw: 2, capKw: 9))

        let cheap = ElectricityPricePoint(startDate: start, endDate: start.addingTimeInterval(3_600), sekPerKwh: -1)
        let later = ElectricityPricePoint(startDate: date(4, 12), endDate: date(4, 13), sekPerKwh: 1)
        let plan = try #require(ChargingPlanner.cheapestWindow(
            prices: [cheap, later], now: date(4, 9), energyKwh: 4, chargerPowerKw: 4,
            canSchedule: { $0.start == later.startDate }
        ))
        #expect(plan.start == later.startDate)
        #expect(ChargingPlanner.cheapestWindow(
            prices: [cheap, later], now: date(4, 9), energyKwh: 8, chargerPowerKw: 4
        ) == nil)
    }

    private func date(_ day: Int, _ hour: Int) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 1, day: day, hour: hour))!
    }

    private func hour(_ day: Int, _ hour: Int, _ kwh: Double) -> TibberConsumptionHour {
        let start = date(day, hour)
        return TibberConsumptionHour(start: start, end: start.addingTimeInterval(3_600), kwh: kwh)
    }
}
