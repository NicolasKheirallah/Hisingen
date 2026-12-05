import Foundation

/// The calendar the Nordic spot market and the Swedish grid tariffs are published in.
enum MarketCalendar {
    static let stockholm: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm") ?? .current
        return calendar
    }()
}
