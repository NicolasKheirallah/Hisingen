import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings, Electricity: parking-style fees a charger or a charging location charges when a car
/// stays plugged in after the charge has finished. Rates are the reader's own, typed from their
/// charger's price list, so no default number is suggested.
@MainActor
struct SettingsChargingFeesCard: View {
    let binder: PreferenceBinder
    var pairings: [HomeChargingPairing]

    @State private var scope: ChargingOverstayRule.Scope = .charger
    @State private var chargerID = ""
    @State private var locationName = ""
    @State private var graceMinutes = 10
    @State private var amountText = ""
    @State private var unit: ChargingOverstayRule.Unit = .perHour
    @State private var currency = ""
    @State private var isAdding = false

    private var preferences: PreferencesStore { binder.preferences }
    private var rules: [ChargingOverstayRule] { preferences.chargingOverstayRules }

    private var amount: Double? {
        let cleaned = amountText.replacingOccurrences(of: ",", with: ".").trimmingCharacters(in: .whitespaces)
        guard let value = Double(cleaned), value.isFinite, value > 0 else { return nil }
        return value
    }

    private var target: String {
        switch scope {
        case .charger: return chargerID
        case .location: return locationName.trimmingCharacters(in: .whitespacesAndNewlines)
        }
    }

    private var canAdd: Bool { !target.isEmpty && amount != nil }

    var body: some View {
        SettingsCard(
            L10n.text("Idle and Overstay Fees"),
            note: L10n.text("Charge a fee when a car stays plugged in after charging finishes. Hisingen shows it on a session only where the paired charger recorded the session running past the charge's end."),
            accessory: {
                if !isAdding {
                    Button(L10n.text("Add Rule")) { isAdding = true }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                }
            }, content: {
                ForEach(rules) { rule in
                    SettingsActionRow(
                        title: scopeLabel(rule), detail: L10n.format("%@ after %d min grace", rule.rateText, rule.graceMinutes),
                        button: L10n.text("Remove"), isDestructive: true) {
                        preferences.removeChargingOverstayRule(id: rule.id)
                        binder.bump()
                    }
                }
                if isAdding { addForm.transition(.hisDrop) }
            })
        .hisAnimation(Motion.layout, value: isAdding)
        .onAppear {
            if currency.isEmpty { currency = preferences.currencySymbol }
            if chargerID.isEmpty { chargerID = pairings.first?.chargerID ?? "" }
        }
    }

    @ViewBuilder
    private var addForm: some View {
        SettingsPickerRow(L10n.text("Rule applies to"), selection: $scope, options: [.charger, .location]) {
            $0 == .charger ? L10n.text("Charger") : L10n.text("Location")
        }
        if scope == .charger {
            SettingsRow(L10n.text("Charger"), detail: pairings.isEmpty ? L10n.text("Pair a charger first.") : nil) {
                if !pairings.isEmpty {
                    SettingsMenuPicker(L10n.text("Charger"), selection: $chargerID, options: pairings.map(\.chargerID)) { id in
                        let name = pairings.first { $0.chargerID == id }?.chargerName ?? ""
                        return name.isEmpty ? id : name
                    }
                }
            }
        } else {
            SettingsRow(L10n.text("Location name")) {
                HisTextField("", text: $locationName, label: L10n.text("Location name")).frame(width: 190)
            }
        }
        SettingsPickerRow(L10n.text("Grace period"), selection: $graceMinutes, options: [0, 5, 10, 15, 20, 30, 45, 60]) {
            L10n.format("%d min", $0)
        }
        SettingsRow(L10n.text("Fee")) {
            HStack(spacing: 6) {
                HisTextField("0", text: $amountText, label: L10n.text("Fee")).frame(width: 64).multilineTextAlignment(.trailing)
                HisTextField("kr", text: $currency, label: L10n.text("Currency")).frame(width: 48)
                SettingsMenuPicker(L10n.text("Fee unit"), selection: $unit, options: ChargingOverstayRule.Unit.allCases) { $0.displayName }
            }
        }
        HStack(spacing: 8) {
            Spacer()
            Button(L10n.text("Cancel")) { isAdding = false }.buttonStyle(.hisSecondary)
            Button(L10n.text("Add Rule"), action: add).buttonStyle(.hisProminent).disabled(!canAdd)
        }
        .controlSize(.small)
        .padding(.top, 10)
    }

    private func add() {
        guard let amount, !target.isEmpty else { return }
        let symbol = currency.trimmingCharacters(in: .whitespacesAndNewlines)
        preferences.addChargingOverstayRule(ChargingOverstayRule(
            scope: scope, target: target, graceMinutes: graceMinutes,
            amount: amount, unit: unit,
            currencySymbol: symbol.isEmpty ? preferences.currencySymbol : symbol
        ))
        amountText = ""
        locationName = ""
        isAdding = false
        binder.bump()
    }

    private func scopeLabel(_ rule: ChargingOverstayRule) -> String {
        switch rule.scope {
        case .charger:
            let name = pairings.first { $0.chargerID == rule.target }?.chargerName ?? ""
            return name.isEmpty ? rule.target : name
        case .location:
            return rule.target
        }
    }
}
