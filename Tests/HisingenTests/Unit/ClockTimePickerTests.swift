import Foundation
import Testing
@testable import Hisingen
@testable import HisingenSupport

@MainActor
@Suite struct ClockTimePickerTests {
    @Test("What the field shows reads back as the same time in every language",
          arguments: ["en", "sv", "da", "de", "es", "fi", "fr", "it", "ko", "nb", "nl", "nn", "pl", "pt", "zh"])
    func roundTrip(language: String) {
        L10n.withInterfaceLanguageOverride(language) {
            for minute in [0, 7 * 60, 12 * 60 + 30, 1_439] {
                #expect(ClockTimePicker.minuteOfDay(from: ClockTimePicker.text(for: minute)) == minute)
            }
        }
    }

    @Test("Times are read the way people type them", arguments: [
        ("7", 420), ("730", 450), ("0730", 450), ("7:30", 450), ("07.30", 450), (" 22:15 ", 1_335), ("00:00", 0),
        ("7:30 PM", 1_170), ("12 am", 0), ("12pm", 720), ("9 p.m.", 1_260)
    ])
    func typed(text: String, minute: Int) {
        #expect(ClockTimePicker.minuteOfDay(from: text) == minute)
    }

    @Test("A 12-hour time waits for its half of the day before it counts")
    func whole() {
        for text in ["7:30", "0730"] {
            #expect(ClockTimePicker.isWhole(text, format: .twentyFourHour))
            #expect(!ClockTimePicker.isWhole(text, format: .twelveHour))
            #expect(ClockTimePicker.isWhole(text + " PM", format: .twelveHour))
        }
        for text in ["7", "123"] { #expect(!ClockTimePicker.isWhole(text, format: .twentyFourHour)) }
    }

    @Test("Anything else is refused", arguments: ["", "12:3", "25", "7:75", "13 pm", "noon", "7:30:15", "7 cats", "12345"])
    func refused(text: String) {
        #expect(ClockTimePicker.minuteOfDay(from: text) == nil)
    }
}
