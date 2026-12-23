import Foundation
@testable import HisingenSupport

/// Every saved rule in one form, so checks read the same whatever starts the rule.
struct AutomationRule: Equatable, Identifiable, Sendable {
    enum Trigger: Equatable, Sendable {
        case schedule(ScheduledCommand)
        case location(LocationTrigger)
        case condition(ConditionTrigger)
    }

    let trigger: Trigger
    /// The commands the rule sends: one, or the steps of its routine.
    let commands: [RemoteCommand]
    let actionTitle: String

    var id: UUID {
        switch trigger {
        case .schedule(let rule): rule.id
        case .location(let rule): rule.id
        case .condition(let rule): rule.id
        }
    }

    var isEnabled: Bool {
        switch trigger {
        case .schedule(let rule): rule.isEnabled
        case .location(let rule): rule.isEnabled
        case .condition(let rule): rule.isEnabled
        }
    }

    var targetVIN: String? {
        switch trigger {
        case .schedule(let rule): rule.targetVIN
        case .location(let rule): rule.targetVIN
        case .condition(let rule): rule.targetVIN
        }
    }

    /// Rules whose routine was deleted, or whose command may not run unattended, are left out: they
    /// send nothing.
    static func all(schedules: [ScheduledCommand], locations: [LocationTrigger], conditions: [ConditionTrigger],
                    routines: [CommandRoutine], effects: [String: RuleEffect] = [:]) -> [AutomationRule] {
        func make(_ trigger: Trigger, _ command: RemoteCommand, _ routineID: UUID?) -> AutomationRule? {
            let rule = AutomationRule(trigger: trigger, commands: [], actionTitle: "")
            if let effect = effects[rule.id.uuidString] {
                return AutomationRule(trigger: trigger, commands: [], actionTitle: effect.title)
            }
            if let routineID {
                guard let routine = routines.first(where: { $0.id == routineID }), routine.runsUnattended else { return nil }
                return AutomationRule(trigger: trigger, commands: routine.steps, actionTitle: routine.name)
            }
            guard AutomationCommandPolicy.allows(command) else { return nil }
            return AutomationRule(trigger: trigger, commands: [command], actionTitle: command.title)
        }
        return schedules.compactMap { make(.schedule($0), $0.command, $0.routineID) }
            + locations.compactMap { make(.location($0), $0.command, $0.routineID) }
            + conditions.compactMap { make(.condition($0), $0.command, $0.routineID) }
    }

    /// "07:30: Lock", with the starting condition first.
    var title: String { L10n.format("%@: %@", triggerTitle, actionTitle) }

    private var triggerTitle: String {
        switch trigger {
        case .schedule(let rule): return rule.timeText()
        case .location(let rule): return rule.event == .arrival ? L10n.text("Arrive") : L10n.text("Leave")
        case .condition(let rule):
            if rule.event.watchesBattery { return "\(rule.event.title) \(Format.percent(Double(rule.batteryPercent)))" }
            if rule.event.watchesPrice {
                return "\(rule.event.title) \(rule.pricePerKwh.formatted(.number.locale(L10n.displayLocale).precision(.fractionLength(0...2))))"
            }
            return rule.event.title
        }
    }
}

extension ConditionTrigger.Event {
    var title: String {
        switch self {
        case .batteryBelow: return L10n.text("Battery falls below")
        case .batteryAbove: return L10n.text("Battery reaches")
        case .pluggedIn: return L10n.text("Cable is plugged in")
        case .unplugged: return L10n.text("Cable is unplugged")
        case .priceBelow: return L10n.text("Price falls below")
        case .priceAbove: return L10n.text("Price rises above")
        case .chargingStarted: return L10n.text("Charging starts")
        case .chargingStopped: return L10n.text("Charging stops")
        case .unlocked: return L10n.text("Car is unlocked")
        }
    }
}

extension RemoteCommand {
    /// Whether the two commands undo each other, such as starting and stopping a charge.
    func opposes(_ other: RemoteCommand) -> Bool {
        let pairs: [(String, String)] = [
            ("startClimate", "stopClimate"), ("startPreCleaning", "stopPreCleaning"),
            ("startChargingOverride", "stopChargingOverride"), ("lock", "unlock"),
            ("openWindows", "closeWindows"),
        ]
        let names = (automationName, other.automationName)
        return pairs.contains { $0 == names || ($0.1, $0.0) == names }
    }

    private var automationName: String {
        switch self {
        case .startClimate: "startClimate"
        case .stopClimate: "stopClimate"
        case .startPreCleaning: "startPreCleaning"
        case .stopPreCleaning: "stopPreCleaning"
        case .startChargingOverride: "startChargingOverride"
        case .stopChargingOverride: "stopChargingOverride"
        case .lock, .lockReducedGuard: "lock"
        case .unlock: "unlock"
        case .openWindows: "openWindows"
        case .closeWindows: "closeWindows"
        default: ""
        }
    }
}
