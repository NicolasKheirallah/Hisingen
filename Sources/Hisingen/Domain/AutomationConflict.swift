import Foundation
@testable import HisingenSupport

/// Two rules for the same car that ask for opposite things at the same time.
struct AutomationConflict: Equatable, Identifiable, Sendable {
    enum Kind: Equatable, Sendable {
        /// Both run at the same moment as a matter of course. `at` is the next time, when known.
        case certain(at: Date?)
        /// Only when the clocks change, because one of the two times moves next to the other.
        case clockChange(at: Date)
        /// The saved places are too close, or have no coordinates, to tell apart.
        case unclearPlace
        /// Nothing in the rules keeps them apart, but whether they meet depends on the day.
        case possible
    }

    let first: AutomationRule
    let second: AutomationRule
    let kind: Kind

    var id: String { "\(first.id)-\(second.id)" }

    var explanation: String {
        switch kind {
        case .certain(let date?): L10n.format("Both run around %@. The last one decides.", Format.dateTimeFormatter.string(from: date))
        case .certain(nil): L10n.text("Both run at the same moment. The last one decides.")
        case .clockChange(let date): L10n.format("They meet only when the clocks change, on %@.", Format.dateFormatter.string(from: date))
        case .unclearPlace: L10n.text("The saved places are too close, or have no position, so Hisingen cannot tell which one applies.")
        case .possible: L10n.text("They can run at the same time, depending on the day.")
        }
    }

    /// Two scheduled actions closer than this compete: a late wake can run both together.
    static let window = ScheduledCommand.defaultCatchUp

    static func find(in rules: [AutomationRule], places: [ChargeLocationSnapshot], knownVINs: [String],
                     now: Date, calendar: Calendar) -> [AutomationConflict] {
        let rules = rules.filter(\.isEnabled)
        var found: [AutomationConflict] = []
        for (index, first) in rules.enumerated() {
            for second in rules[(index + 1)...]
            where sameCar(first, second, knownVINs: knownVINs)
                && first.commands.contains(where: { command in second.commands.contains(where: command.opposes) }) {
                guard let kind = kind(first.trigger, second.trigger, places: places, now: now, calendar: calendar) else { continue }
                found.append(AutomationConflict(first: first, second: second, kind: kind))
            }
        }
        return found
    }

    private static func sameCar(_ first: AutomationRule, _ second: AutomationRule, knownVINs: [String]) -> Bool {
        let targets = [first, second].map { AutomationCommandPolicy.targetVIN($0.targetVIN, knownVINs: knownVINs) ?? $0.targetVIN?.normalizedVIN }
        guard let one = targets[0], let other = targets[1] else { return true }
        return one == other
    }

    private static func kind(_ first: AutomationRule.Trigger, _ second: AutomationRule.Trigger,
                             places: [ChargeLocationSnapshot], now: Date, calendar: Calendar) -> Kind? {
        switch (first, second) {
        case (.schedule(let one), .schedule(let other)):
            return schedules(one, other, now: now, calendar: calendar)
        case (.location(let one), .location(let other)):
            return locations(one, other, places: places)
        case (.condition(let one), .condition(let other)):
            return conditions(one, other)
        default:
            return .possible
        }
    }

    // MARK: Schedules

    private static func schedules(_ one: ScheduledCommand, _ other: ScheduledCommand,
                                  now: Date, calendar: Calendar) -> Kind? {
        let today = calendar.startOfDay(for: now)
        // Two weeks hold every weekday at least once away from a clock change.
        let ordinary = (0..<15).compactMap { calendar.date(byAdding: .day, value: $0, to: today) }
        let changes = clockChanges(after: today, calendar: calendar)
        let around = changes.flatMap { change in
            (-1...1).compactMap { calendar.date(byAdding: .day, value: $0, to: calendar.startOfDay(for: change)) }
        }
        func meeting(on days: [Date]) -> Date? {
            for day in days {
                guard let date = one.fireDate(on: day, calendar: calendar), date > now else { continue }
                let near = (-1...1).compactMap { calendar.date(byAdding: .day, value: $0, to: day) }
                if near.contains(where: { other.fireDate(on: $0, calendar: calendar).map { abs($0.timeIntervalSince(date)) <= window } == true }) {
                    return date
                }
            }
            return nil
        }
        let undisturbed = ordinary.filter { day in !changes.contains { abs($0.timeIntervalSince(day)) < 2 * 86_400 } }
        if meeting(on: undisturbed) != nil { return .certain(at: meeting(on: ordinary)) }
        return meeting(on: around).map(Kind.clockChange)
    }

    private static func clockChanges(after date: Date, calendar: Calendar) -> [Date] {
        var changes: [Date] = []
        var cursor = date
        while changes.count < 2, let next = calendar.timeZone.nextDaylightSavingTimeTransition(after: cursor),
              next.timeIntervalSince(date) < 366 * 86_400 {
            changes.append(next)
            cursor = next
        }
        return changes
    }

    // MARK: Places and readings

    private static func locations(_ one: LocationTrigger, _ other: LocationTrigger, places: [ChargeLocationSnapshot]) -> Kind? {
        let sameEvent = one.event == other.event
        guard let first = one.locationID, let second = other.locationID, !first.isEmpty, !second.isEmpty else {
            // "Any saved place" includes the other one. Leaving one place for another is both events.
            return sameEvent ? .certain(at: nil) : .possible
        }
        if first == second { return sameEvent ? .certain(at: nil) : nil }
        guard sameEvent else { return .possible }
        func position(_ id: String) -> (Double, Double)? {
            guard let place = places.first(where: { $0.id == id }), let latitude = place.latitude,
                  let longitude = place.longitude else { return nil }
            return (latitude, longitude)
        }
        guard let a = position(first), let b = position(second) else { return .unclearPlace }
        let distance = ChargeLocationPresence.distanceMeters(a.0, a.1, b.0, b.1)
        return distance < 2 * ChargeLocationPresence.matchRadiusMeters ? .unclearPlace : nil
    }

    private static func conditions(_ one: ConditionTrigger, _ other: ConditionTrigger) -> Kind? {
        let sameKind = (one.event.watchesBattery && other.event.watchesBattery)
            || (one.event.watchesPrice && other.event.watchesPrice)
            || (!one.event.watchesBattery && !one.event.watchesPrice && !other.event.watchesBattery && !other.event.watchesPrice)
        guard sameKind else { return .possible }
        guard one.event == other.event else { return nil }
        switch one.event {
        case .pluggedIn, .unplugged, .chargingStarted, .chargingStopped, .unlocked: return .certain(at: nil)
        case .batteryBelow, .batteryAbove:
            return one.batteryPercent == other.batteryPercent ? .certain(at: nil) : .possible
        case .priceBelow, .priceAbove:
            guard one.currency == other.currency else { return nil }
            return one.pricePerKwh == other.pricePerKwh ? .certain(at: nil) : .possible
        }
    }
}
