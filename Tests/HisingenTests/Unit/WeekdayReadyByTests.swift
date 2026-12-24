import Foundation
import Testing
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Ready By per weekday")
struct WeekdayReadyByTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        return calendar
    }

    private func date(_ day: Int, _ hour: Int) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 12, day: day, hour: hour))!
    }

    private func next(_ weekdays: [Int: Int], after now: Date, daily: Int? = 7 * 60) -> Date? {
        ChargingPlanRules.nextReadyBy(daily: daily, weekdays: weekdays, after: now, calendar: calendar)
    }

    @Test func dailyScheduleIsUnchangedWithoutOverrides() {
        #expect(next([:], after: date(25, 22)) == date(26, 7))
        #expect(next([:], after: date(25, 22), daily: nil) == nil)
    }

    // 2026-12-25 is a Friday, weekday 7 is Saturday.
    @Test func anOvernightWindowFollowsTheDepartureDay() {
        #expect(next([7: 9 * 60], after: date(25, 22)) == date(26, 9))
        #expect(next([7: -1], after: date(25, 22)) == nil)
        #expect(next([7: -1], after: date(26, 22)) == date(27, 7))
    }
}
