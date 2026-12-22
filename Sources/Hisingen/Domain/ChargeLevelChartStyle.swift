import Foundation
@testable import HisingenSupport

/// How the Log draws the level each charge started and ended at.
enum ChargeLevelChartStyle: String, CaseIterable, Codable, Sendable {
    case automatic
    case dailyBars = "daily-bars"
    case timeline
    case perCharge = "per-charge"
    case habits

    /// Past this many days a daily bar is too narrow to read, so Automatic counts charges instead.
    static let longestDailySpan = 45

    var title: String {
        switch self {
        case .automatic: return L10n.text("Automatic")
        case .dailyBars: return L10n.text("Daily range bars")
        case .timeline: return L10n.text("Battery timeline")
        case .perCharge: return L10n.text("One bar per charge")
        case .habits: return L10n.text("Charging habits")
        }
    }

    var subtitle: String {
        switch self {
        case .automatic:
            return L10n.format("Daily range bars up to %d days, charging habits for longer periods", Self.longestDailySpan)
        case .dailyBars: return L10n.text("Each charge from start to end level, on the day it began")
        case .timeline: return L10n.text("Battery level over time, estimated between charges")
        case .perCharge: return L10n.text("Evenly spaced bars, oldest to newest")
        case .habits: return L10n.text("How many charges start and end in each range")
        }
    }

    /// The style to draw for a period, with Automatic settled to one of the others.
    func resolved(forDays days: Double) -> ChargeLevelChartStyle {
        guard self == .automatic else { return self }
        return days <= Double(Self.longestDailySpan) ? .dailyBars : .habits
    }
}
