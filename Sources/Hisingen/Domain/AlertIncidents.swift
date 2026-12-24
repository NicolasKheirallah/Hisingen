import Foundation
@testable import HisingenSupport

/// One condition of one car that has been alerted and has not recovered yet.
struct AlertIncident: Codable, Equatable, Sendable {
    var vin: String
    var condition: String
    var title: String
    var opened: Date
    /// Alerts that were folded into this incident instead of being sent again.
    var repeats = 0
}

/// The open incidents. Each one belongs to one car and one condition.
struct AlertIncidents: Codable, Equatable, Sendable {
    private(set) var open: [String: AlertIncident] = [:]

    private static func key(_ vin: String, _ condition: String) -> String { "\(vin)|\(condition)" }

    /// Records an alert for these conditions. Returns false when every one of them is already open,
    /// so the alert is a repeat and should not be sent.
    mutating func admit(vin: String, conditions: [String], title: String, now: Date = Date()) -> Bool {
        var opensNew = false
        for condition in conditions {
            let key = Self.key(vin, condition)
            if open[key] == nil {
                open[key] = AlertIncident(vin: vin, condition: condition, title: title, opened: now)
                opensNew = true
            } else {
                open[key]?.repeats += 1
            }
        }
        return opensNew || conditions.isEmpty
    }

    /// Closes this car's incidents whose condition is known to be over.
    mutating func recover(vin: String, where isOver: (String) -> Bool) {
        open = open.filter { $0.value.vin != vin || !isOver($0.value.condition) }
    }

    mutating func drop(where matches: (String) -> Bool) {
        open = open.filter { !matches($0.value.vin) }
    }

    /// Oldest first.
    var list: [AlertIncident] {
        open.values.sorted { ($0.opened, $0.vin, $0.condition) < ($1.opened, $1.vin, $1.condition) }
    }
}

extension AlertIncidents {
    private static let defaultsKey = "notifier_incidents_v1"

    static func load(from defaults: UserDefaults) -> AlertIncidents {
        defaults.data(forKey: defaultsKey).flatMap { try? JSONDecoder().decode(Self.self, from: $0) } ?? AlertIncidents()
    }

    func save(to defaults: UserDefaults) {
        defaults.set(try? JSONEncoder().encode(self), forKey: Self.defaultsKey)
    }
}
