import Foundation
import Testing
@testable import Hisingen
@testable import HisingenSupport

@MainActor
@Suite struct ClockTimePickerTests {
    @Test("A time of day survives the picker in any time zone", arguments: [0, 7 * 60, 12 * 60 + 30, 1_439])
    func roundTrip(minute: Int) {
        #expect(ClockTimePicker.minuteOfDay(of: Format.clockDate(hour: minute / 60, minute: minute % 60)) == minute)
    }
}
