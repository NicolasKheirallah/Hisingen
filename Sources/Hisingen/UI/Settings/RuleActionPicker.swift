import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What a rule does when it starts: a command or routine, or something that never reaches the car.
struct RuleActionPicker: View {
    let ruleID: UUID
    let command: RemoteCommand
    let routineID: UUID?
    let binder: PreferenceBinder
    /// Told what kind of start the webhook preview should show.
    let kind: String
    let select: (RemoteCommand, UUID?) -> Void

    private var preferences: PreferencesStore { binder.preferences }

    var body: some View {
        let effect = preferences.ruleEffect(for: ruleID)
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                if effect == nil {
                    automationActionMenu(command: command, routineID: routineID, routines: preferences.commandRoutines,
                                         chargeValues: preferences.automationAllowsChargeValues,
                                         allowChargeValues: { preferences.automationAllowsChargeValues = true; binder.bump() },
                                         select: select)
                }
                Menu(effect?.title ?? L10n.text("Or without the car")) {
                    Button(L10n.text("Send a command")) { set(nil) }
                    Button(L10n.text("Notify me")) { set(.notify) }
                    Button(L10n.text("Run a Shortcut")) { set(.shortcut(name: "")) }
                    Button(L10n.text("Send a webhook")) { set(.webhook(url: "")) }
                }
                .menuStyle(.borderlessButton)
                .controlSize(.small)
                .fixedSize()
            }
            if case .shortcut(let name) = effect {
                field(L10n.text("Shortcut name"), text: name) { set(.shortcut(name: $0)) }
                note(L10n.text("Runs the Shortcut with exactly this name. Its own commands are authorised as usual."))
            }
            if case .webhook(let url) = effect {
                field("https://", text: url) { set(.webhook(url: $0)) }
                note(L10n.format("Sends this and nothing else: %@",
                                 String(decoding: RuleEffect.webhookBody(ruleID: ruleID, kind: kind, at: Date()), as: UTF8.self)))
                if !url.isEmpty, RuleEffect.webhookURL(url) == nil {
                    note(L10n.text("The webhook address is not valid."))
                }
            }
            if effect != nil, let failure = preferences.ruleEffectFailure(for: ruleID) {
                Text(L10n.format("Last delivery failed. %@", failure))
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.semanticWarning)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func field(_ placeholder: String, text: String, commit: @escaping (String) -> Void) -> some View {
        HisTextField(placeholder, text: Binding(get: { text }, set: commit))
            .controlSize(.small)
            .frame(maxWidth: 280)
            .accessibilityLabel(placeholder)
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(HisingenTheme.inkMuted).fixedSize(horizontal: false, vertical: true)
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
