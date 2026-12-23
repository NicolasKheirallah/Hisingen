import Foundation
@testable import HisingenSupport

/// The local hours the reader last saved to a charger's own timer.
struct HomeTimerIntent: Codable, Equatable, Sendable {
    struct Window: Codable, Hashable, Sendable {
        var startMinute: Int
        var stopMinute: Int

        var text: String {
            L10n.format("%@–%@", Format.clockTime(hour: startMinute / 60, minute: startMinute % 60),
                        Format.clockTime(hour: stopMinute / 60, minute: stopMinute % 60))
        }
    }

    var chargerID: String
    var windows: [Window]
    /// The zone the hours were meant in.
    var timeZoneIdentifier: String

    var hoursText: String { windows.map(\.text).joined(separator: ", ") }
}

extension HomeTimerIntent.Window {
    init(_ item: NexBlueScheduleItem) {
        self.init(startMinute: item.startHour * 60 + item.startMinute, stopMinute: item.stopHour * 60 + item.stopMinute)
    }
}

/// What a charger's timer holds compared with what the reader meant.
enum HomeTimerDrift: Equatable, Sendable {
    case matches
    /// The charger holds other hours than the saved ones, or none that are switched on.
    case hoursDiffer(stored: [HomeTimerIntent.Window])
    /// Same hours, read on a clock that is not the home's.
    case zoneDiffers(stored: String)
    /// The timer could not be read, so nothing is known about it.
    case unverified

    /// `stored` is the enabled windows read back, or `nil` when the timer could not be read.
    static func compare(_ intent: HomeTimerIntent, stored: [HomeTimerIntent.Window]?, storedZone: TimeZone?,
                        homeZone: TimeZone, now: Date) -> Self {
        guard let stored, let storedZone,
              let intendedZone = TimeZone(identifier: intent.timeZoneIdentifier) else { return .unverified }
        guard Set(stored) == Set(intent.windows) else { return .hoursDiffer(stored: stored) }
        // Two names for the same clock are not drift. Check both halves of the year, so zones that
        // only disagree after a clock change are still caught.
        let moments = [now, now.addingTimeInterval(182 * 86_400)]
        let drifted = moments.contains { moment in
            let expected = intendedZone.secondsFromGMT(for: moment)
            return storedZone.secondsFromGMT(for: moment) != expected || homeZone.secondsFromGMT(for: moment) != expected
        }
        return drifted ? .zoneDiffers(stored: storedZone.identifier) : .matches
    }
}
