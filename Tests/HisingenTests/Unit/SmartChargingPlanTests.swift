import Foundation
import Testing
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Smart charging plan")
struct SmartChargingPlanTests {
    /// Midnight UTC, which is a whole hour in every time zone the planner reads.
    private let start = Date(timeIntervalSince1970: 1_797_811_200)

    private func at(_ hour: Double) -> Date { start.addingTimeInterval(hour * 3_600) }

    private func series(_ prices: [Double]) -> [ElectricityPricePoint] {
        prices.enumerated().map {
            ElectricityPricePoint(startDate: at(Double($0.offset)), endDate: at(Double($0.offset + 1)), sekPerKwh: $0.element)
        }
    }

    private func plan(_ prices: [Double], now: Double = 0, energy: Double, minimum: Double = 0, readyBy: Double? = nil,
                      split: Bool = false, fits: (DateInterval) -> Bool = { _ in true }) -> SmartChargingPlan? {
        ChargingPlanner.smartPlan(
            prices: series(prices), now: at(now), energyKwh: energy, minimumEnergyKwh: minimum, chargerPowerKw: 10,
            rules: ChargingPlanRules(readyBy: readyBy.map(at), splitsWindows: split), canSchedule: fits)
    }

    @Test("Without rules the plan is the cheapest window")
    func noRules() throws {
        let result = try #require(plan([5, 4, 3, 2, 1, 1, 9], energy: 20))
        #expect(result.reason == .cheapest)
        #expect(result.plan.start == at(4))
        #expect(result.next == result.plan)
    }

    @Test("A cheaper window after the ready-by time is not used")
    func readyByLimitsTheWindow() throws {
        let result = try #require(plan([5, 4, 3, 2, 1, 1, 9], energy: 20, readyBy: 4))
        #expect(result.reason == .cheapest)
        #expect(result.plan.start == at(2))
        #expect(result.plan.end == at(4))
    }

    @Test("When the household cap leaves nothing, the ready-by time still holds")
    func readyByWinsOverTheCap() throws {
        let result = try #require(plan([5, 4, 3, 2], energy: 20, readyBy: 4, fits: { _ in false }))
        #expect(result.reason == .readyBy)
        #expect(result.plan.start == at(2))
        #expect(result.plan.end == at(4))
        #expect(plan([5, 4, 3, 2], energy: 20, fits: { _ in false }) == nil)
    }

    @Test("A charge that cannot finish in time starts now")
    func tooLate() throws {
        let result = try #require(plan([5, 4, 3, 2], now: 1, energy: 50, readyBy: 3))
        #expect(result.reason == .readyBy)
        #expect(result.plan.start == at(1))
        #expect(result.plan.end == at(6))
    }

    @Test("A battery under the minimum charges now, for the minimum only")
    func minimumFirst() throws {
        let result = try #require(plan([5, 4, 3, 2, 1, 1, 9], energy: 40, minimum: 10))
        #expect(result.reason == .minimumCharge)
        #expect(result.plan.start == at(0))
        #expect(result.plan.end == at(1))
        // Already in the cheapest hours: the normal plan covers the minimum as well.
        #expect(plan([1, 1, 5, 5], energy: 20, minimum: 10)?.reason == .cheapest)
    }

    @Test("Split charging uses separate cheap hours and carries their own totals")
    func splitUsesBothValleys() throws {
        let result = try #require(plan([9, 1, 9, 9, 1, 9], energy: 20, split: true))
        #expect(result.plan.windows == [DateInterval(start: at(1), end: at(2)), DateInterval(start: at(4), end: at(5))])
        #expect(abs(result.plan.averagePrice - 1) < 1e-9)
        #expect(abs(result.plan.hours - 2) < 1e-9)
        #expect(result.next.start == at(1))
        #expect(result.next.end == at(2))
        #expect(plan([9, 1, 9, 9, 1, 9], energy: 20)?.plan.windows.isEmpty == true)
    }

    @Test("A saving too small for another stop keeps one window")
    func splitNeedsARealSaving() throws {
        let result = try #require(plan([1.001, 1, 1.001, 1, 1.001], energy: 20, split: true))
        #expect(result.plan.chargingWindows.count == 1)
    }

    @Test("Split charging respects the ready-by time, the cap and the shortest window")
    func splitLimits() throws {
        let result = try #require(plan([9, 1, 9, 2, 9, 0], energy: 20, readyBy: 5, split: true, fits: { !$0.contains(self.at(1.5)) }))
        #expect(result.plan.chargingWindows.allSatisfy { $0.end <= at(5) && $0.duration >= 3_600 })
        #expect(result.plan.chargingWindows.allSatisfy { !$0.contains(at(1.5)) })
    }

    @Test("Split charging started mid-hour lands on the real price boundaries")
    func splitAlignment() throws {
        let result = try #require(plan([9, 9, 1, 9, 1, 9], now: 0.3, energy: 20, split: true))
        #expect(result.plan.windows.map(\.start) == [at(2), at(4)])
    }

    @Test("The next ready-by moment is today or tomorrow")
    func nextReadyBy() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try #require(TimeZone(identifier: "Europe/Stockholm"))
        let now = try #require(calendar.date(from: DateComponents(year: 2026, month: 2, day: 10, hour: 8)))
        let next = try #require(ChargingPlanRules.nextReadyBy(minuteOfDay: 7 * 60, after: now, calendar: calendar))
        #expect(calendar.dateComponents([.day, .hour, .minute], from: next) == DateComponents(day: 11, hour: 7, minute: 0))
    }
}
