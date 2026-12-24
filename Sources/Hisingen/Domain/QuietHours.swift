import Foundation

/// The hours when alerts wait. A window belongs to the weekday it starts on, so Friday's
/// 22:00–07:00 covers Saturday morning even when Saturday is not chosen.
struct QuietHours: Equatable, Sendable {
    /// Minutes after local midnight. Equal values mean no window.
    var startMinute: Int
    var endMinute: Int
    /// Calendar weekday numbers (1 = Sunday … 7 = Saturday). Empty means every day.
    var weekdays: Set<Int> = []

    /// When the window covering `date` ends, or nil when no window covers it.
    func end(covering date: Date, calendar: Calendar = .current) -> Date? {
        guard startMinute != endMinute else { return nil }
        let today = calendar.startOfDay(for: date)
        guard let yesterday = calendar.date(byAdding: .day, value: -1, to: today) else { return nil }
        for day in [today, yesterday] {
            guard weekdays.isEmpty || weekdays.contains(calendar.component(.weekday, from: day)),
                  let start = moment(startMinute, on: day, calendar: calendar),
                  let endDay = endMinute > startMinute ? day : calendar.date(byAdding: .day, value: 1, to: day),
                  let end = moment(endMinute, on: endDay, calendar: calendar) else { continue }
            if date >= start && date < end { return end }
        }
        return nil
    }

    /// Set by clock time rather than by adding minutes, so a night with a clock change still
    /// starts and ends at the times the reader picked.
    private func moment(_ minute: Int, on day: Date, calendar: Calendar) -> Date? {
        calendar.date(bySettingHour: minute / 60, minute: minute % 60, second: 0, of: day)
    }
}
