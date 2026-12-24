import Foundation
import Testing
@testable import HisingenDomain

private let base = Date(timeIntervalSince1970: 1_790_000_000 / 3_600 * 3_600)
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

@Suite("Cold mornings, winter storage and learned departures")
struct ColdAndStorageTests {
    private var prices: [ElectricityPricePoint] {
        (0..<10).map { ElectricityPricePoint(startDate: hour(Double($0)), endDate: hour(Double($0 + 1)), sekPerKwh: $0 == 1 ? 1 : 2) }
    }

    @Test func aColdMorningFinishesLateAndSaysWhatItCosts() throws {
        var rules = ChargingPlanRules(readyBy: hour(8))
        let cheap = try #require(ChargingPlanner.smartPlan(prices: prices, now: base, energyKwh: 10, chargerPowerKw: 10, rules: rules))
        #expect(cheap.plan.start == hour(1))
        rules.finishesLate = true
        let late = try #require(ChargingPlanner.smartPlan(prices: prices, now: base, energyKwh: 10, chargerPowerKw: 10, rules: rules))
        #expect(late.reason == .coldMorning)
        #expect(hour(8).timeIntervalSince(late.plan.end) <= 3_600)
        #expect(abs(late.extraCost - 10) < 0.001)
    }

    @Test func storageLowersTheLimitAndRestoresItWhenEnded() {
        var storage = ChargeLimitOverride(kind: .storage, until: .distantFuture, target: 60)
        #expect(storage.step(current: 90, isNewer: false, now: base) == .send(60, usual: 90))
        storage.phase = .applied
        storage.usual = 90
        #expect(storage.step(current: 60, isNewer: true, now: hour(1_000)) == .wait)
        storage.until = hour(1_000)
        #expect(storage.step(current: 60, isNewer: true, now: hour(1_000)) == .send(90, usual: nil))
    }

    @Test func aSuggestionNeedsThreeMorningsAndKeepsItsSample() {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        func date(_ day: Int, _ hour: Int, _ minute: Int) -> Date {
            calendar.date(from: DateComponents(year: 2026, month: 11, day: day, hour: hour, minute: minute))!
        }
        // Mondays, with a later second trip that must not count.
        let starts = [date(2, 7, 12), date(9, 7, 28), date(9, 9, 0), date(16, 7, 41), date(3, 7, 0), date(10, 7, 0)]
        let suggestions = DepartureSuggestion.make(tripStarts: starts, now: date(17, 0, 0), calendar: calendar)
        #expect(suggestions.map(\.weekday) == [2])
        #expect(suggestions.first?.minuteOfDay == 7 * 60 + 25)
        #expect(suggestions.first?.samples.count == 3)
    }
}
