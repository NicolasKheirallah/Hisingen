import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What a rule does when it starts: a command or routine, or something that never reaches the car.
@MainActor
struct RuleActionPicker: View {
    let ruleID: UUID
    let command: RemoteCommand
    let routineID: UUID?
    let binder: PreferenceBinder
    /// Told what kind of start the webhook preview should show.
    let kind: String
    let select: (RemoteCommand, UUID?) -> Void

    private var preferences: PreferencesStore { binder.preferences }

    @ViewBuilder
    var body: some View {
        let effect = preferences.ruleEffect(for: ruleID)
        SettingsRow(L10n.text("Action"), isDependent: true) {
            HStack(spacing: 8) {
                if effect == nil {
                    automationActionMenu(command: command, routineID: routineID, routines: preferences.commandRoutines,
                                         chargeValues: preferences.automationAllowsChargeValues,
                                         allowChargeValues: { preferences.automationAllowsChargeValues = true; binder.bump() },
                                         select: select)
                }
                SettingsMenu(effect?.title ?? L10n.text("Or without the car")) {
                    Button(L10n.text("Send a command")) { set(nil) }
                    Button(L10n.text("Notify me")) { set(.notify) }
                    Button(L10n.text("Run a Shortcut")) { set(.shortcut(name: "")) }
                    Button(L10n.text("Send a webhook")) { set(.webhook(url: "")) }
                }
            }
        }
        if case .shortcut(let name) = effect {
            SettingsFieldRow(L10n.text("Shortcut name"),
                             detail: L10n.text("Runs the Shortcut with exactly this name. Its own commands are authorised as usual."),
                             width: 220, isDependent: true, value: name) { typed in
                // The field can save once more while the rule's action is being changed.
                if case .shortcut = preferences.ruleEffect(for: ruleID) { set(.shortcut(name: typed)) }
                return nil
            }
        }
        if case .webhook(let url) = effect {
            SettingsFieldRow(L10n.text("Send a webhook"),
                             detail: L10n.format("Sends this and nothing else: %@", String(
                                decoding: RuleEffect.webhookBody(ruleID: ruleID, kind: kind, at: Date()), as: UTF8.self)),
                             placeholder: "https://", width: 220, isDependent: true, value: url) { typed in
                guard typed.isEmpty || RuleEffect.webhookURL(typed) != nil else {
                    return L10n.text("The webhook address is not valid.")
                }
                if case .webhook = preferences.ruleEffect(for: ruleID) { set(.webhook(url: typed)) }
                return nil
            }
        }
        if effect != nil, let failure = preferences.ruleEffectFailure(for: ruleID) {
            InlineValidationLabel(message: L10n.format("Last delivery failed. %@", failure))
                .padding(.leading, SettingsMetrics.dependentInset)
                .padding(.vertical, 6)
        }
    }

    private func set(_ effect: RuleEffect?) {
        var all = preferences.ruleEffects
        all[ruleID.uuidString] = effect
        preferences.ruleEffects = all
        preferences.setRuleEffectFailure(nil, for: ruleID)
        binder.bump()
        binder.notify(.automation)
    }
}

/// What a rule's row is called: its effect when it has one, else the command or routine it sends.
@MainActor
func automationRuleTitle(_ id: UUID, command: RemoteCommand, routineID: UUID?, preferences: PreferencesStore) -> String {
    preferences.ruleEffect(for: id)?.title
        ?? automationActionTitle(command: command, routineID: routineID, routines: preferences.commandRoutines)
}
