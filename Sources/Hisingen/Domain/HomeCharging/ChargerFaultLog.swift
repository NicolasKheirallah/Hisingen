import Foundation
@testable import HisingenSupport

/// One time a charger reported a fault.
struct ChargerFaultEvent: Codable, Equatable, Sendable {
    var chargerID: String
    var chargerName: String
    var startedAt: Date
    var endedAt: Date?
    /// The phases that carried current in the last reading that had any. `nil` when the charger
    /// reports no phases or none was read shortly before the fault; it is never guessed.
    var phases: [Int]?
}

struct ChargerFaultGroup: Equatable, Sendable, Identifiable {
    var chargerID: String
    var chargerName: String
    var phases: [Int]?
    var count: Int
    var lastStartedAt: Date
    var isOngoing: Bool
    var id: String { "\(chargerID)|\(phases?.map(String.init).joined(separator: ",") ?? "unknown")" }

    var phaseText: String {
        guard let phases else { return L10n.text("Phase unknown") }
        return L10n.format("Current on phase %@", phases.map { "L\($0)" }.joined(separator: ", "))
    }
}

/// The faults seen while the app was watching, newest last. Faults while the app was closed are
/// not in it.
struct ChargerFaultLog: Codable, Equatable, Sendable {
    static let limit = 200
    static let keptFor: TimeInterval = 366 * 86_400

    var events: [ChargerFaultEvent] = []

    /// Records a status report. Returns whether the log changed. A missing or unreadable status
    /// neither starts nor ends a fault.
    @discardableResult
    mutating func observe(chargerID: String, chargerName: String, status: HomeChargerStatus,
                          phases: [Int]?, at: Date) -> Bool {
        let open = events.lastIndex { $0.chargerID == chargerID && $0.endedAt == nil }
        switch status {
        case .error:
            guard open == nil,
                  !events.contains(where: { $0.chargerID == chargerID && $0.startedAt == at }) else { return false }
            events.append(ChargerFaultEvent(chargerID: chargerID, chargerName: chargerName,
                                            startedAt: at, endedAt: nil, phases: phases))
            events = Array(events.filter { at.timeIntervalSince($0.startedAt) <= Self.keptFor }.suffix(Self.limit))
            return true
        case .unavailable, .unrecognised:
            return false
        default:
            guard let open else { return false }
            events[open].endedAt = max(at, events[open].startedAt)
            return true
        }
    }

    mutating func remove(chargerID: String) {
        events.removeAll { $0.chargerID == chargerID }
    }

    /// Faults grouped by charger and observed phases, most recent first.
    var groups: [ChargerFaultGroup] {
        var groups: [String: ChargerFaultGroup] = [:]
        for event in events.sorted(by: { $0.startedAt < $1.startedAt }) {
            var group = ChargerFaultGroup(chargerID: event.chargerID, chargerName: event.chargerName,
                                          phases: event.phases, count: 0,
                                          lastStartedAt: event.startedAt, isOngoing: false)
            if let known = groups[group.id] {
                group.count = known.count
                group.isOngoing = known.isOngoing
            }
            group.count += 1
            group.isOngoing = group.isOngoing || event.endedAt == nil
            groups[group.id] = group
        }
        return groups.values.sorted { $0.lastStartedAt > $1.lastStartedAt }
    }
}
