import Foundation
@testable import HisingenSupport

/// One job an entity does in a Home Assistant charger pairing.
enum HomeChargerEntityRole: String, CaseIterable, Sendable {
    case chargingState, power, sessionEnergy, chargingSwitch, lifetimeEnergy, currentLimit
    case currentLimitNumber, chargingEnabled, cableLock, vehicleBattery

    var keyPath: WritableKeyPath<HomeChargerEntityMap, String?> {
        switch self {
        case .chargingState: return \.chargingState
        case .power: return \.power
        case .sessionEnergy: return \.sessionEnergy
        case .chargingSwitch: return \.chargingSwitch
        case .lifetimeEnergy: return \.lifetimeEnergy
        case .currentLimit: return \.currentLimit
        case .currentLimitNumber: return \.currentLimitNumber
        case .chargingEnabled: return \.chargingEnabled
        case .cableLock: return \.cableLock
        case .vehicleBattery: return \.vehicleBattery
        }
    }

    var domain: String {
        switch self {
        case .chargingSwitch: return "switch"
        case .currentLimitNumber: return "number"
        case .chargingEnabled, .cableLock: return "binary_sensor"
        default: return "sensor"
        }
    }

    var isRequired: Bool {
        switch self {
        case .chargingState, .power, .sessionEnergy, .chargingSwitch: return true
        default: return false
        }
    }

    var title: String {
        switch self {
        case .chargingState: return L10n.text("Charging state")
        case .power: return L10n.text("Power")
        case .sessionEnergy: return L10n.text("Session energy")
        case .chargingSwitch: return L10n.text("Charging switch")
        case .lifetimeEnergy: return L10n.text("Lifetime energy")
        case .currentLimit: return L10n.text("Current limit")
        case .currentLimitNumber: return L10n.text("Writable current limit")
        case .chargingEnabled: return L10n.text("Charging enabled")
        case .cableLock: return L10n.text("Cable lock")
        case .vehicleBattery: return L10n.text("Battery sensor")
        }
    }

    /// How long a reading may go unreported before the card could not rely on it.
    var staleAfter: TimeInterval? {
        switch self {
        case .chargingState, .power, .sessionEnergy: return HomeChargerTelemetry.defaultStaleAfter
        case .vehicleBattery: return HomeChargingCapabilities.batterySensorStaleAfter
        default: return nil
        }
    }

    private var units: Set<String>? {
        switch self {
        case .power: return ["w", "kw"]
        case .sessionEnergy, .lifetimeEnergy: return ["wh", "kwh"]
        case .currentLimit, .currentLimitNumber: return ["a"]
        case .vehicleBattery: return ["%"]
        default: return nil
        }
    }

    /// What is wrong with using this entity for the job, ignoring age and availability.
    func mismatch(of state: HAEntityState) -> HomeChargerMappingFinding.Problem? {
        guard state.domain == domain else { return .wrongDomain }
        guard !state.isUnavailable else { return nil }
        if let units, !units.contains(state.unit?.lowercased() ?? "") { return .wrongUnit(state.unit ?? "") }
        switch self {
        case .chargingState:
            if case .unrecognised = HomeChargerStatus(haState: state.state) { return .unreadableStatus(state.state) }
        case .power, .sessionEnergy, .lifetimeEnergy, .currentLimit:
            if state.number == nil { return .notANumber }
        case .vehicleBattery:
            guard let value = state.number, (0...100).contains(value) else { return .notANumber }
        case .currentLimitNumber:
            let low = state.attributes["min"]?.doubleValue ?? 6
            let high = state.attributes["max"]?.doubleValue ?? 32
            if high < 6 || low > 32 { return .noUsableCurrent }
        case .chargingSwitch, .chargingEnabled, .cableLock:
            break
        }
        return nil
    }
}

/// What an entity looked like while it was mapped. An entity id can be renamed in Home
/// Assistant; its name, class and unit stay, which is how the new id is recognised.
struct HomeEntityFingerprint: Codable, Equatable, Sendable {
    var name: String?
    var deviceClass: String?
    var unit: String?
    var stateClass: String?
}

struct HomeChargerMappingFinding: Equatable, Identifiable, Sendable {
    enum Problem: Equatable, Sendable {
        case notMapped, missing, wrongDomain, unavailable, notANumber, noUsableCurrent
        case wrongUnit(String)
        case unreadableStatus(String)
        case stale(age: TimeInterval)
    }

    var role: HomeChargerEntityRole
    var entityID: String?
    var problem: Problem?
    /// The entity that a renamed one most likely became. Never applied without the reader.
    var suggestion: String?
    var id: String { role.rawValue }

    /// Whether the mapping itself is wrong, as opposed to a reading that is old or offline.
    var needsRepair: Bool {
        switch problem {
        case nil, .unavailable, .stale: return false
        default: return true
        }
    }

    var explanation: String {
        switch problem {
        case nil: return L10n.text("Checked")
        case .notMapped: return L10n.text("Not chosen. The charger needs it.")
        case .missing: return L10n.text("Home Assistant has no entity with this id. It may have been renamed or removed.")
        case .wrongDomain: return L10n.text("This is the wrong kind of entity for this job.")
        case .unavailable: return L10n.text("Home Assistant reports it unavailable.")
        case .notANumber: return L10n.text("Its value is not a usable number.")
        case .noUsableCurrent: return L10n.text("Its range has no current between 6 and 32 A.")
        case .wrongUnit(let unit):
            return L10n.format("The unit %@ cannot be read for this job.", unit.isEmpty ? L10n.text("None") : unit)
        case .unreadableStatus(let status): return L10n.format("Hisingen cannot read the status %@.", status)
        case .stale(let age): return L10n.format("Not reported for %@.", Format.shortDuration(minutes: Int(age / 60)))
        }
    }
}

/// Checks a charger mapping against Home Assistant's state table. Reading only.
enum HomeChargerMappingCheck {
    static func findings(map: HomeChargerEntityMap, states: [HAEntityState],
                         fingerprints: [String: HomeEntityFingerprint], now: Date) -> [HomeChargerMappingFinding] {
        let byID = Dictionary(states.map { ($0.entityID, $0) }, uniquingKeysWith: { first, _ in first })
        return HomeChargerEntityRole.allCases.compactMap { role in
            let entityID = map[keyPath: role.keyPath].flatMap { $0.isEmpty ? nil : $0 }
            var finding = HomeChargerMappingFinding(role: role, entityID: entityID)
            guard let entityID else {
                guard role.isRequired else { return nil }
                finding.problem = .notMapped
                return finding
            }
            guard let state = byID[entityID] else {
                finding.problem = .missing
                finding.suggestion = renamed(role, map: map, states: states, fingerprint: fingerprints[role.rawValue])
                return finding
            }
            if let problem = role.mismatch(of: state) {
                finding.problem = problem
            } else if state.isUnavailable {
                finding.problem = .unavailable
            } else if let limit = role.staleAfter, let at = state.freshestTimestamp, now.timeIntervalSince(at) > limit {
                finding.problem = .stale(age: now.timeIntervalSince(at))
            }
            return finding
        }
    }

    static func fingerprints(map: HomeChargerEntityMap, states: [HAEntityState]) -> [String: HomeEntityFingerprint] {
        let byID = Dictionary(states.map { ($0.entityID, $0) }, uniquingKeysWith: { first, _ in first })
        var result: [String: HomeEntityFingerprint] = [:]
        for role in HomeChargerEntityRole.allCases {
            guard let state = map[keyPath: role.keyPath].flatMap({ byID[$0] }) else { continue }
            result[role.rawValue] = HomeEntityFingerprint(name: state.friendlyName, deviceClass: state.deviceClass,
                                                          unit: state.unit, stateClass: state.stateClass)
        }
        return result
    }

    /// The single entity that fits a missing one, or `nil`. Two candidates are not a suggestion:
    /// a wrong switch would command another device.
    private static func renamed(_ role: HomeChargerEntityRole, map: HomeChargerEntityMap, states: [HAEntityState],
                                fingerprint: HomeEntityFingerprint?) -> String? {
        let mapped = Set(map.allEntityIDs)
        let candidates = states.filter { state in
            guard !mapped.contains(state.entityID), role.mismatch(of: state) == nil else { return false }
            guard let fingerprint else { return true }
            return (fingerprint.deviceClass == nil || state.deviceClass == fingerprint.deviceClass)
                && (fingerprint.stateClass == nil || state.stateClass == fingerprint.stateClass)
        }
        if let name = fingerprint?.name {
            let named = candidates.filter { $0.friendlyName == name }
            if !named.isEmpty { return named.count == 1 ? named[0].entityID : nil }
        }
        // No remembered name: only a candidate that shares the charger's id prefix counts.
        let objects = mapped.subtracting([map[keyPath: role.keyPath] ?? ""]).map(objectID)
        let prefixes = Set(objects.compactMap { $0.split(separator: "_").first.map { "\($0)_" } })
        guard prefixes.count == 1, let prefix = prefixes.first, prefix.count >= 3 else { return nil }
        let sharing = candidates.filter { objectID($0.entityID).hasPrefix(prefix) }
        return sharing.count == 1 ? sharing[0].entityID : nil
    }

    private static func objectID(_ entityID: String) -> String {
        entityID.split(separator: ".", maxSplits: 1).last.map(String.init) ?? entityID
    }
}

/// What the token was seen to be allowed, without sending any command.
struct HomeAssistantAccess: Equatable, Sendable {
    /// Only an administrator may render a template, and an administrator may control every entity.
    var isAdministrator: Bool
    var hasSwitchActions: Bool
    var hasNumberActions: Bool

    func explanations(needsNumber: Bool) -> [String] {
        var lines = [L10n.text("The token can read the charger's entities.")]
        lines.append(isAdministrator
            ? L10n.text("The token belongs to an administrator, who may control every entity.")
            : L10n.text("Home Assistant cannot say whether this token may control the charger without sending a command, so it is not tested."))
        if !hasSwitchActions { lines.append(L10n.text("Home Assistant offers no switch actions to this token.")) }
        if needsNumber && !hasNumberActions {
            lines.append(L10n.text("Home Assistant offers no number actions, so the current limit cannot be set."))
        }
        return lines
    }
}

struct HomeChargerMappingReport: Equatable, Sendable {
    var findings: [HomeChargerMappingFinding]
    var access: HomeAssistantAccess
    var states: [HAEntityState]
}
