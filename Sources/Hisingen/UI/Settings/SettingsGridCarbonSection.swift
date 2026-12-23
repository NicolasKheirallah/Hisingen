import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsGridCarbonSection: View {
    let binder: PreferenceBinder

    @State private var hasLiveCarbonKey = false
    @State private var keyDraft = ""
    @State private var keyError: String?
    private var preferences: PreferencesStore { binder.preferences }

    @ViewBuilder
    var body: some View {
        SettingsGroupHeading(L10n.text("Emissions"))
        SettingsFieldRow(
            L10n.text("Grid Carbon Intensity"), detail: L10n.text("For the emissions comparison in History"),
            placeholder: "120", unit: L10n.text("g CO₂/kWh"), width: 70,
            value: preferences.gridCarbonIntensityGramsPerKwh.formatted(
                .number.locale(L10n.displayLocale).grouping(.never).precision(.fractionLength(0...3)))
        ) { text in
            guard let value = NumberParsing.decimal(from: text), (1...1_200).contains(value) else {
                return L10n.text("Enter an intensity between 1 and 1,200 g CO₂/kWh.")
            }
            preferences.gridCarbonIntensityGramsPerKwh = value
            binder.bump()
            return nil
        }
        .onAppear { hasLiveCarbonKey = preferences.hasElectricityMapsKey }

        if ElectricityMapsClient.covers(market: preferences.marketCountry, europeanZone: preferences.europeanSpotZone) || hasLiveCarbonKey {
            SettingsRow(
                L10n.text("Live grid carbon"),
                detail: hasLiveCarbonKey
                    ? L10n.text("The live line appears only when Electricity Maps answers. The typed intensity above is still used for the emissions estimate.")
                    : L10n.text("Shows the carbon intensity now beside the charging plan. Without a key, no live line appears."),
                badge: hasLiveCarbonKey ? L10n.text("Key saved") : nil
            ) {
                if hasLiveCarbonKey {
                    Button(L10n.text("Remove"), action: removeKey).buttonStyle(.hisSecondary).controlSize(.small)
                }
            }
            if !hasLiveCarbonKey {
                SettingsRow(L10n.text("Key"), isDependent: true) {
                    HStack(spacing: 8) {
                        HisSecureField("", text: $keyDraft, label: L10n.text("Electricity Maps API key")).frame(width: 220)
                        Button(L10n.text("Save"), action: saveKey)
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(keyDraft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                    }
                }
                SettingsNote(L10n.text("Create a free token at electricitymaps.com. It is stored in the macOS Keychain and never exported."))
            }
            if let keyError { InlineValidationLabel(message: keyError) }
        }
    }

    private func removeKey() {
        do {
            try preferences.clearElectricityMapsKey()
            hasLiveCarbonKey = false
            keyDraft = ""
            keyError = nil
            binder.bump()
        } catch {
            keyError = CredentialEraseError().localizedDescription
        }
    }

    private func saveKey() {
        let key = keyDraft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !key.isEmpty else { return }
        do {
            try preferences.saveElectricityMapsKey(key)
            hasLiveCarbonKey = true
            keyDraft = ""
            keyError = nil
            binder.bump()
        } catch {
            keyError = error.localizedDescription
        }
    }
}
