import Foundation
@testable import HisingenDomain

extension PreferencesStore {
    /// The reader's scheduled actions, in the order they were created. A value that fails to
    /// decode reads as none, so a damaged entry cannot take the settings card or the scheduler
    /// down with it.
    static let scheduledCommandsKey = "scheduled_commands_v1"
    /// Which occurrence of each schedule already fired: schedule id → occurrence key. Persisted
    /// because a relaunch a minute after a send must not send it again.
    static let scheduledCommandFiredKey = "scheduled_command_fired_v1"
    /// The reader's arrival and departure triggers.
    static let locationTriggersKey = "location_triggers_v1"

    static let conditionTriggersKey = "condition_triggers_v1"

    static let automationPauseKey = "automation_pause_v1"
    static let vehicleAutomationPausesKey = "vehicle_automation_pauses_v1"

    /// An ended pause is kept for a day: an occurrence that fell inside it must stay skipped when
    /// the Mac wakes after it ended.
    var automationPauses: AutomationPauses {
        get {
            AutomationPauses(
                all: d.data(forKey: Self.automationPauseKey).flatMap { try? JSONDecoder().decode(AutomationPause.self, from: $0) },
                vehicles: (d.dictionary(forKey: Self.vehicleAutomationPausesKey) ?? [:]).compactMapValues {
                    ($0 as? Data).flatMap { try? JSONDecoder().decode(AutomationPause.self, from: $0) }
                })
        }
        set {
            let cutoff = Date().addingTimeInterval(-86_400)
            d.set(newValue.all.flatMap { $0.until > cutoff ? try? JSONEncoder().encode($0) : nil }, forKey: Self.automationPauseKey)
            let vehicles = newValue.vehicles.filter { $0.value.until > cutoff }.compactMapValues { try? JSONEncoder().encode($0) }
            d.set(vehicles.isEmpty ? nil : vehicles, forKey: Self.vehicleAutomationPausesKey)
        }
    }

    var scheduledCommands: [ScheduledCommand] {
        get {
            guard let data = d.data(forKey: Self.scheduledCommandsKey),
                  let decoded = try? JSONDecoder().decode([ScheduledCommand].self, from: data) else {
                return []
            }
            return decoded.map(\.sanitized)
        }
        set {
            guard let data = try? JSONEncoder().encode(newValue) else { return }
            d.set(data, forKey: Self.scheduledCommandsKey)
        }
    }

    var locationTriggers: [LocationTrigger] {
        get {
            guard let data = d.data(forKey: Self.locationTriggersKey),
                  let decoded = try? JSONDecoder().decode([LocationTrigger].self, from: data) else {
                return []
            }
            return decoded
        }
        set {
            guard let data = try? JSONEncoder().encode(newValue) else { return }
            d.set(data, forKey: Self.locationTriggersKey)
        }
    }

    /// The reader's battery, plug and price triggers.
    var conditionTriggers: [ConditionTrigger] {
        get { d.data(forKey: Self.conditionTriggersKey).flatMap { try? JSONDecoder().decode([ConditionTrigger].self, from: $0) } ?? [] }
        set {
            guard let data = try? JSONEncoder().encode(newValue) else { return }
            d.set(data, forKey: Self.conditionTriggersKey)
        }
    }

    static let ruleEffectsKey = "automation_rule_effects_v1"

    /// The effect each rule has instead of a command, keyed by rule id.
    var ruleEffects: [String: RuleEffect] {
        get { d.data(forKey: Self.ruleEffectsKey).flatMap { try? JSONDecoder().decode([String: RuleEffect].self, from: $0) } ?? [:] }
        set { d.set(try? JSONEncoder().encode(newValue), forKey: Self.ruleEffectsKey) }
    }

    /// Drops the effect of a rule that no longer exists. A webhook address can be a secret.
    func pruneRuleEffects() {
        let rules = Set((scheduledCommands.map(\.id) + locationTriggers.map(\.id) + conditionTriggers.map(\.id))
            .map(\.uuidString))
        let kept = ruleEffects.filter { rules.contains($0.key) }
        if kept.count != ruleEffects.count { ruleEffects = kept }
    }

    func eraseRuleEffects() {
        d.removeObject(forKey: Self.ruleEffectsKey)
        d.removeObject(forKey: "automation_rule_effect_failures_v1")
    }

    func ruleEffect(for id: UUID) -> RuleEffect? { ruleEffects[id.uuidString] }

    func ruleEffectFailure(for id: UUID) -> String? {
        (d.dictionary(forKey: "automation_rule_effect_failures_v1") as? [String: String])?[id.uuidString]
    }

    func setRuleEffectFailure(_ reason: String?, for id: UUID) {
        var all = d.dictionary(forKey: "automation_rule_effect_failures_v1") as? [String: String] ?? [:]
        all[id.uuidString] = reason
        d.set(all, forKey: "automation_rule_effect_failures_v1")
    }

    /// Whether rules may set a charge target or charging current. Off until the reader allows it.
    var automationAllowsChargeValues: Bool {
        get { d.bool(forKey: "automation_charge_values_v1") }
        set { d.set(newValue, forKey: "automation_charge_values_v1") }
    }

    static let conditionTriggerBlocksKey = "condition_trigger_blocks_v1"

    /// Why a trigger with requirements last stayed quiet because a reading was missing or old.
    func conditionTriggerBlock(for id: UUID) -> String? {
        (d.dictionary(forKey: Self.conditionTriggerBlocksKey) as? [String: String])?[id.uuidString]
    }

    func setConditionTriggerBlock(_ reason: String?, for id: UUID) {
        var all = d.dictionary(forKey: Self.conditionTriggerBlocksKey) as? [String: String] ?? [:]
        all[id.uuidString] = reason
        d.set(all, forKey: Self.conditionTriggerBlocksKey)
    }

    func scheduledCommandFiredOccurrence(for id: UUID) -> String? {
        let all: [String: String]? = map(Self.scheduledCommandFiredKey)
        return all?[id.uuidString]
    }

    func setScheduledCommandFiredOccurrence(_ key: String?, for id: UUID) {
        var all: [String: String] = map(Self.scheduledCommandFiredKey) ?? [:]
        if let key { all[id.uuidString] = key } else { all.removeValue(forKey: id.uuidString) }
        d.set(all, forKey: Self.scheduledCommandFiredKey)
    }

    /// Drops ledger rows whose schedule no longer exists, so deleting a schedule does not leave
    /// its last occurrence on disk forever.
    func pruneScheduledCommandFiredOccurrences(keeping ids: Set<UUID>) {
        let all: [String: String] = map(Self.scheduledCommandFiredKey) ?? [:]
        let known = Set(ids.map(\.uuidString))
        let remaining = all.filter { known.contains($0.key) }
        guard remaining.count != all.count else { return }
        if remaining.isEmpty {
            d.removeObject(forKey: Self.scheduledCommandFiredKey)
        } else {
            d.set(remaining, forKey: Self.scheduledCommandFiredKey)
        }
    }
}
