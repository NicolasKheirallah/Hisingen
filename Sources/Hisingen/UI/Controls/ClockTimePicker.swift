import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Edits a time of day held as minutes after midnight. The picker works in one fixed zone on both
/// ends, because a wall-clock time has none: read in the reader's zone it would show an offset.
struct ClockTimePicker: View {
    let label: String
    @Binding var minuteOfDay: Int

    var body: some View {
        DatePicker("", selection: Binding(
            get: { Format.clockDate(hour: minuteOfDay / 60, minute: minuteOfDay % 60) },
            set: { minuteOfDay = Self.minuteOfDay(of: $0) }
        ), displayedComponents: .hourAndMinute)
        .labelsHidden()
        .controlSize(.small)
        .environment(\.calendar, Self.calendar)
        .environment(\.timeZone, Format.clockTimeZone)
        .accessibilityLabel(label)
    }

    static func minuteOfDay(of date: Date) -> Int {
        calendar.component(.hour, from: date) * 60 + calendar.component(.minute, from: date)
    }

    private static let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = Format.clockTimeZone
        return calendar
    }()
}
