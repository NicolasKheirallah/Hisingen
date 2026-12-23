import Foundation

/// A usual departure time for one weekday, from the first trip of the morning on recorded days.
struct DepartureSuggestion: Equatable, Sendable, Identifiable {
    /// 1 is Sunday.
    var weekday: Int
    var minuteOfDay: Int
    /// The departures behind the time, newest first.
    var samples: [Date]
    var id: Int { weekday }

    static let minimumSamples = 3
    static let lookback: TimeInterval = 8 * 7 * 86_400

    static func make(tripStarts: [Date], now: Date, calendar: Calendar = .current) -> [DepartureSuggestion] {
        var firstOfDay: [Date: Date] = [:]
        for start in tripStarts where start <= now && now.timeIntervalSince(start) <= lookback {
            // Only morning departures say anything about when an overnight charge must be done.
            guard (4..<12).contains(calendar.component(.hour, from: start)) else { continue }
            let day = calendar.startOfDay(for: start)
            firstOfDay[day] = min(firstOfDay[day] ?? start, start)
        }
        return Dictionary(grouping: firstOfDay.values) { calendar.component(.weekday, from: $0) }
            .compactMap { weekday, departures in
                guard departures.count >= minimumSamples else { return nil }
                let minutes = departures.map { calendar.component(.hour, from: $0) * 60 + calendar.component(.minute, from: $0) }.sorted()
                // The earlier middle value, rounded down to five minutes, so the car is not late for it.
                let median = minutes[(minutes.count - 1) / 2]
                return DepartureSuggestion(weekday: weekday, minuteOfDay: median / 5 * 5, samples: departures.sorted(by: >))
            }
            .sorted { $0.weekday < $1.weekday }
    }
}
