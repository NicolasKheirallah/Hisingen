import Foundation
@testable import HisingenSupport

enum EaseeScheduleError: LocalizedError, Equatable {
    case managedElsewhere, invalidTimes, changed, unconfirmed

    var errorDescription: String? {
        switch self {
        case .managedElsewhere: return L10n.text("The Easee app has a different schedule on this charger. Hisingen left it unchanged.")
        case .invalidTimes: return L10n.text("Choose a start and an end that differ, and a current from 6 to 32 A.")
        case .changed: return L10n.text("The charger schedule changed. Open it again.")
        case .unconfirmed: return L10n.text("The schedule could not be verified. Check it in the Easee app before trying again.")
        }
    }
}

/// The same charging hours every night, kept by Easee and installed on the charger.
///
/// It is stored as a weekly schedule with one period for each day. Easee's daily schedule has no
/// day fields, and what it does with a period that ends after midnight is not documented.
struct EaseeNightSchedule: Equatable, Sendable {
    static let days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"]
    static let currentRange = 6...32

    var startMinute: Int
    var stopMinute: Int
    var maximumAmps: Int
    var timeZone: TimeZone
    var enabled = true

    var isValid: Bool {
        (0..<1_440).contains(startMinute) && (0..<1_440).contains(stopMinute) && startMinute != stopMinute
            && Self.currentRange.contains(maximumAmps)
    }

    var crossesMidnight: Bool { stopMinute < startMinute }

    var body: [String: Any] {
        ["enabled": enabled, "timezone": timeZone.identifier, "periods": Self.days.indices.map { index -> [String: Any] in
            ["startDay": Self.days[index], "startTime": Self.clockText(startMinute),
             "stopDay": Self.days[(index + (crossesMidnight ? 1 : 0)) % 7], "stopTime": Self.clockText(stopMinute),
             "maximumAmps": maximumAmps]
        }]
    }

    static func clockText(_ minute: Int) -> String {
        String(format: "%02d:%02d:00", locale: Locale(identifier: "en_US_POSIX"), minute / 60, minute % 60)
    }
}
