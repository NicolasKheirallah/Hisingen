import Foundation
@testable import HisingenSupport

/// The Home Assistant power sensors for what an inverter or home battery is doing. Each is kept
/// apart: generation, export and discharge are three measurements and none is derived from another.
struct HomeEnergySources: Codable, Equatable, Sendable {
    enum Role: String, CaseIterable, Sendable, Identifiable {
        case generation, gridExport, batteryDischarge
        var id: String { rawValue }

        var title: String {
            switch self {
            case .generation: return L10n.text("Measured generation")
            case .gridExport: return L10n.text("Grid export")
            case .batteryDischarge: return L10n.text("Battery discharge")
            }
        }
    }

    /// Entity identifiers keyed by role.
    var entities: [String: String] = [:]

    subscript(role: Role) -> String? {
        get { entities[role.rawValue] }
        set { entities[role.rawValue] = newValue?.isEmpty == false ? newValue : nil }
    }

    var entityIDs: [String] { Role.allCases.compactMap { self[$0] } }

    /// Only a power sensor in W or kW can be shown as one of these.
    static func isPowerSensor(_ state: HAEntityState) -> Bool {
        state.domain == "sensor" && watts(1, unit: state.unit) != nil
    }

    static func watts(_ value: Double, unit: String?) -> Double? {
        switch unit {
        case "W": return value
        case "kW": return value * 1_000
        default: return nil
        }
    }
}

/// One source as last read.
struct HomeEnergyReading: Equatable, Sendable, Identifiable {
    enum Value: Equatable, Sendable {
        case watts(Double)
        /// Below zero: the sensor counts the other direction, so it is not reported as this one.
        case reversed
        case unavailable
        case wrongUnit(String)
    }

    /// Power older than this is called old.
    static let staleAfter: TimeInterval = 300

    var role: HomeEnergySources.Role
    var value: Value
    var measuredAt: Date?
    var id: String { role.rawValue }

    static func read(_ role: HomeEnergySources.Role, entity: HAEntityState?) -> Self {
        guard let entity, !entity.isUnavailable, let number = entity.number, number.isFinite else {
            return Self(role: role, value: .unavailable, measuredAt: entity?.freshestTimestamp)
        }
        let value: Value
        if let watts = HomeEnergySources.watts(number, unit: entity.unit) {
            value = watts < 0 ? .reversed : .watts(watts)
        } else {
            value = .wrongUnit(entity.unit ?? "")
        }
        return Self(role: role, value: value, measuredAt: entity.freshestTimestamp)
    }

    func isStale(now: Date) -> Bool {
        guard let measuredAt else { return true }
        return now.timeIntervalSince(measuredAt) > Self.staleAfter
    }

    var valueText: String {
        switch value {
        case .watts(let watts): return Format.powerKw(watts / 1_000)
        case .reversed: return L10n.text("Flowing the other way")
        case .unavailable: return L10n.text("Unavailable")
        case .wrongUnit(let unit): return L10n.format("Not a power unit: %@", unit)
        }
    }
}
