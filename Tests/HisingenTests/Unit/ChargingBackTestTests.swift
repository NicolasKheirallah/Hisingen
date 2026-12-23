import Foundation
import Testing
@testable import HisingenDomain

@Suite("Planner back-test")
struct ChargingBackTestTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        return calendar
    }

    private func date(_ day: Int, _ hour: Int) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 11, day: day, hour: hour))!
    }

    /// 1 per kWh, except 0.1 from 02:00 to 04:00 on the 11th.
    private var prices: [ElectricityPricePoint] {
        (0..<48).map { offset in
            let start = date(10, 0).addingTimeInterval(Double(offset) * 3_600)
            return ElectricityPricePoint(startDate: start, endDate: start.addingTimeInterval(3_600),
                                         sekPerKwh: offset == 26 || offset == 27 ? 0.1 : 1)
        }
    }

    private func run(_ start: Date) -> ChargingBackTest {
        ChargingBackTest.run(sessions: [.init(start: start, end: start.addingTimeInterval(7_200), energyKwh: 20)],
                             prices: prices, readyByMinute: 7 * 60, chargerPowerKw: 10, calendar: calendar)
    }

    @Test func aPriceNotYetPublishedIsNotUsed() {
        let evening = run(date(10, 18))
        #expect(evening.compared == 1)
        #expect(abs(evening.actualCost - 20) < 0.001)
        #expect(abs(evening.plannedCost - 2) < 0.001)
        // At 08:00 on the 10th the 11th is unknown, so the cheap night cannot be chosen.
        let morning = run(date(10, 8))
        #expect(abs(morning.plannedCost - 20) < 0.001)
    }

    @Test func missingPricesAreCountedNotGuessed() {
        let result = run(date(14, 18))
        #expect(result.compared == 0)
        #expect(result.withoutPrices == 1)
        #expect(result.firstWithoutPrices == date(14, 18))
    }
}
