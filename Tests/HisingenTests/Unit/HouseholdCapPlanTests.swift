import Foundation
import Testing
@testable import HisingenDomain
@testable import HisingenSupport

private let base = Date(timeIntervalSince1970: 1_800_000_000 - 1_800_000_000.truncatingRemainder(dividingBy: 3_600))
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }
private func prices(_ rates: [Double]) -> [ElectricityPricePoint] {
    rates.enumerated().map { .init(startDate: hour(Double($0.offset)), endDate: hour(Double($0.offset + 1)), sekPerKwh: $0.element) }
}

@Suite("Strict household cap and power-peak fees")
struct HouseholdCapPlanTests {
    /// The cap allows charging only between hours 2 and 4.
    private let fits: (DateInterval) -> Bool = { $0.start >= hour(2) && $0.end <= hour(4) || $0.start >= hour(8) }

    private func plan(strict: Bool) -> SmartChargingPlan? {
        ChargingPlanner.smartPlan(
            prices: prices(Array(repeating: 1, count: 12)), now: base, energyKwh: 40, chargerPowerKw: 10,
            rules: ChargingPlanRules(readyBy: hour(6), capIsStrict: strict), canSchedule: fits)
    }

    @Test func readyByStillWinsByDefault() throws {
        let smart = try #require(plan(strict: false))
        #expect(smart.reason == .readyBy)
        #expect(smart.plan.start == hour(2))
        #expect(smart.plan.end == hour(6))
    }

    @Test func theStrictCapChargesWhatFitsAndReportsTheShortfall() throws {
        let smart = try #require(plan(strict: true))
        #expect(smart.reason == .capLimited)
        #expect(smart.plan.start == hour(2))
        #expect(smart.plan.end == hour(4))
        #expect(smart.plan.energyKwh == 20)
        let shortfall = try #require(ChargingPlanner.capShortfall(
            now: base, energyKwh: 40, chargerPowerKw: 10,
            rules: ChargingPlanRules(readyBy: hour(6), capIsStrict: true), canSchedule: fits))
        #expect(shortfall.shortfallKwh == 20)
        #expect(shortfall.earliestFinish == hour(12))
    }

    @Test func theStrictCapAlsoHoldsBackTheMinimumCharge() throws {
        let smart = try #require(ChargingPlanner.smartPlan(
            prices: prices(Array(repeating: 1, count: 12)), now: base, energyKwh: 10, minimumEnergyKwh: 5,
            chargerPowerKw: 10, rules: ChargingPlanRules(capIsStrict: true), canSchedule: fits))
        #expect(smart.reason == .cheapest)
        #expect(smart.plan.start == hour(2))
    }

    @Test func aCheapHourLosesWhenItsPeakFeeCostsMore() throws {
        let series = prices([0.2, 1, 1])
        let plain = try #require(ChargingPlanner.smartPlan(
            prices: series, now: base, energyKwh: 10, chargerPowerKw: 10, rules: .init()))
        #expect(plain.plan.start == base)
        let fee: ([DateInterval]) -> Double = { $0.contains { $0.start < hour(1) } ? 500 : 0 }
        let smart = try #require(ChargingPlanner.smartPlan(
            prices: series, now: base, energyKwh: 10, chargerPowerKw: 10, rules: .init(), addedFee: fee))
        #expect(smart.plan.start == hour(1))
        #expect(smart.plan.peakFee == 0)
    }

    @Test func theFeeIsOnlyWhatChargingAddsToTheMonthsPeaks() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        let now = try #require(calendar.date(from: DateComponents(year: 2027, month: 1, day: 20)))
        var hours: [TibberConsumptionHour] = []
        for offset in 1...(15 * 24) {
            let start = now.addingTimeInterval(Double(-offset) * 3_600)
            hours.append(TibberConsumptionHour(start: start, end: start.addingTimeInterval(3_600), kwh: 2, cost: nil))
        }
        let peaks = MonthlyDemandPeaks(hours: hours, rule: .allHours, now: now, calendar: calendar)
        let tariff = CapacityPeakTariff(ratePerKw: 60, topPeaksCount: 3, nightDiscountFactor: 0.5,
                                        nightStartHour: 22, nightEndHour: 6)
        let estimate = try #require(PeakFeeEstimate(tariff: tariff, peaks: peaks, chargerKw: 10))
        let evening = DateInterval(start: now.addingTimeInterval(18 * 3_600), duration: 3_600)
        let night = DateInterval(start: now.addingTimeInterval(2 * 3_600), duration: 3_600)
        // One new 12 kW peak replaces one of three 2 kW days: (12 - 2) / 3 * 60.
        #expect(abs(estimate.added(by: [evening]) - 200) < 0.001)
        #expect(abs(estimate.added(by: [night]) - 80) < 0.001)
        #expect(PeakFeeEstimate(tariff: tariff, peaks: nil, chargerKw: 10) == nil)
    }
}
