import SwiftUI

@MainActor
struct SettingsEuropeanSpotSection: View {
    let binder: PreferenceBinder
    @State private var token = ""
    @State private var error: String?
    @State private var zone: EuropeanSpotZone = .no1

    private var preferences: PreferencesStore { binder.preferences }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Link("ENTSO-E Transparency Platform", destination: URL(
                string: "https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token"
            )!)
            .hisType(.label, weight: .semibold)

            Picker(L10n.text("Price Zone"), selection: $zone) {
                ForEach(EuropeanSpotZone.allCases) { Text($0.rawValue).tag($0) }
            }
            .onChange(of: zone) { _, selected in
                guard preferences.europeanSpotZone != nil else { return }
                preferences.europeanSpotZone = selected
                binder.bump()
                binder.notify(.features)
            }

            if preferences.europeanSpotZone != nil {
                HStack {
                    Label(L10n.text("Key saved"), systemImage: "checkmark.seal")
                    Spacer()
                    Button(L10n.text("Remove")) { removeToken() }
                        .buttonStyle(.hisSecondary)
                }
            } else {
                HStack {
                    HisSecureField("ENTSO-E", text: $token)
                    Button(L10n.text("Save")) { saveToken() }
                        .buttonStyle(.hisSecondary)
                        .disabled(token.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
            }
            if let error { InlineValidationLabel(message: error) }
        }
        .onAppear { zone = preferences.europeanSpotZone ?? .no1 }
    }

    private func saveToken() {
        do {
            try preferences.keychain.saveENTSOEToken(token.trimmingCharacters(in: .whitespacesAndNewlines))
            preferences.europeanSpotZone = zone
            token = ""
            error = nil
            binder.bump()
            binder.notify(.features)
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func removeToken() {
        do {
            try preferences.keychain.deleteENTSOEToken()
            preferences.europeanSpotZone = nil
            error = nil
            binder.bump()
            binder.notify(.features)
            Task { await ENTSOEDayAheadClient.shared.reset() }
        } catch {
            self.error = error.localizedDescription
        }
    }
}
