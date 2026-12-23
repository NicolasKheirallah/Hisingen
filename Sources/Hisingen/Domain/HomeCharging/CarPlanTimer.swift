import Foundation
@testable import HisingenSupport

/// One planned window saved as the car's own charging timer, so the car keeps it while this Mac
/// sleeps. The car repeats that timer every day, so the reader's previous one is put back afterwards.
struct CarPlanTimer: Codable, Equatable, Sendable {
    struct Times: Codable, Equatable, Sendable {
        var startHour: Int
        var startMinute: Int
        var endHour: Int
        var endMinute: Int
        var isActive: Bool

        var schedule: VehicleSchedule {
            VehicleSchedule(kind: .globalCharging, startHour: startHour, startMinute: startMinute,
                            endHour: endHour, endMinute: endMinute, isActive: isActive)
        }

        init(startHour: Int, startMinute: Int, endHour: Int, endMinute: Int, isActive: Bool) {
            (self.startHour, self.startMinute, self.endHour, self.endMinute, self.isActive)
                = (startHour, startMinute, endHour, endMinute, isActive)
        }

        init?(_ schedule: VehicleSchedule) {
            guard schedule.kind == .globalCharging, let startHour = schedule.startHour, let startMinute = schedule.startMinute,
                  let endHour = schedule.endHour, let endMinute = schedule.endMinute else { return nil }
            self.init(startHour: startHour, startMinute: startMinute, endHour: endHour, endMinute: endMinute,
                      isActive: schedule.isActive)
        }
    }

    enum Phase: String, Codable, Sendable {
        /// Asked for by the reader, not sent yet.
        case requested
        /// Sent; the car has not read it back.
        case sent
        /// The car reported these hours.
        case saved
        /// The window is over and the previous timer has been sent.
        case restoring
    }

    var written: Times
    /// The timer the car had before, or `nil` when it reported none.
    var prior: Times?
    var windowEnd: Date
    /// Optional so records saved before these fields still decode.
    var windowStart: Date?
    /// How far the price series reached when these hours were chosen.
    var pricesThrough: Date?
    var phase: Phase = .requested
    var sentAt: Date?
    /// The planned hours the car still holds while new ones are on their way to it.
    var held: Times?
    var restoreFailures: Int?
    var retryAfter: Date?

    /// Falls back to the hours the car holds, so the previous timer is still put back after them.
    mutating func keepHeld() -> Bool {
        guard let held else { return false }
        written = held
        self.held = nil
        phase = .saved
        return true
    }

    /// Waits longer after each refusal. Returns whether this was the first.
    mutating func noteRestoreFailure(now: Date) -> Bool {
        let count = (restoreFailures ?? 0) + 1
        restoreFailures = count
        retryAfter = now.addingTimeInterval(min(Double(count) * 600, 6 * 3_600))
        return count == 1
    }

    /// A readback that does not match this long after a write means the car did not keep it.
    static let readbackTimeout: TimeInterval = 15 * 60

    /// What goes back: the previous timer, or the planned hours switched off when there was none.
    var restored: Times {
        if let prior { return prior }
        var off = written
        off.isActive = false
        return off
    }

    /// Split plans cannot be held by the car's single timer, and a day or more has no single meaning.
    static func make(windows: [DateInterval], current: VehicleSchedule?, now: Date,
                     calendar: Calendar = .current) -> CarPlanTimer? {
        guard windows.count == 1, let window = windows.first, window.end > now, window.duration < 24 * 3_600 else { return nil }
        let start = calendar.dateComponents([.hour, .minute], from: window.start)
        let end = calendar.dateComponents([.hour, .minute], from: window.end)
        guard let startHour = start.hour, let startMinute = start.minute,
              let endHour = end.hour, let endMinute = end.minute,
              (startHour, startMinute) != (endHour, endMinute) else { return nil }
        return CarPlanTimer(
            written: Times(startHour: startHour, startMinute: startMinute, endHour: endHour, endMinute: endMinute, isActive: true),
            prior: current.flatMap(Times.init), windowEnd: window.end, windowStart: window.start)
    }

    /// Nearly a day more of prices: tomorrow's file has arrived, not a stray slot.
    static let newPriceSpan: TimeInterval = 20 * 3_600

    /// The record after new prices, or `nil` to leave it. Hours the reader changed in the car, a window
    /// already running and a split plan all stay as they are. `.requested` means the hours must be sent.
    func replanned(windows: [DateInterval], current: Times?, pricesThrough horizon: Date, now: Date,
                   calendar: Calendar = .current) -> CarPlanTimer? {
        guard phase == .saved, current == written, let windowStart, windowStart > now else { return nil }
        var next = self
        next.pricesThrough = horizon
        guard let known = pricesThrough else { return next }
        guard horizon.timeIntervalSince(known) >= Self.newPriceSpan,
              let fresh = CarPlanTimer.make(windows: windows, current: nil, now: now, calendar: calendar) else { return nil }
        next.windowStart = fresh.windowStart
        next.windowEnd = fresh.windowEnd
        if fresh.written != written {
            next.held = written
            next.written = fresh.written
            next.phase = .requested
        }
        return next
    }

    enum Step: Equatable, Sendable {
        case send(Times)
        case markSaved
        case wait
        /// Nothing left to do.
        case finished
        /// The reader changed the timer, so theirs stays.
        case keptOwnersChange
        /// The car never reported the hours that were sent.
        case notSaved
        /// The previous timer could not be read back; the reader has to check it.
        case restoreUnconfirmed
    }

    /// `current` is the car's timer in a reading made after `sentAt`; `nil` while there is none.
    func step(current: Times??, readAt: Date? = nil, now: Date) -> Step {
        switch phase {
        case .requested:
            return now < windowEnd ? .send(written) : .finished
        case .sent:
            // Without a reading nothing is known, however long the Mac slept.
            guard let current else { return .wait }
            if current == written { return .markSaved }
            return timedOut(readAt ?? now) ? .notSaved : .wait
        case .saved:
            guard let current else { return .wait }
            guard current == written else { return .keptOwnersChange }
            guard now >= windowEnd, now >= retryAfter ?? now else { return .wait }
            return .send(restored)
        case .restoring:
            guard let current else { return .wait }
            if current == restored { return .finished }
            if current != written { return .keptOwnersChange }
            return timedOut(readAt ?? now) ? .restoreUnconfirmed : .wait
        }
    }

    private func timedOut(_ now: Date) -> Bool {
        sentAt.map { now.timeIntervalSince($0) >= Self.readbackTimeout } ?? false
    }
}
