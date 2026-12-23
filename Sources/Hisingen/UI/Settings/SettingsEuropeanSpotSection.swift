import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsEuropeanSpotSection: View {
    let binder: PreferenceBinder
    @State private var token = ""
    @State private var error: String?
    /// Nil until the reader picks one: a default would price another country's electricity.
    @State private var zone: EuropeanSpotZone?
    /// Whether the Keychain actually holds a token. The zone preference alone is not proof: it
    /// survives a failed write, and Erase All Data can remove the item behind this view's back.
    @State private var hasSavedToken = false
    @State private var isSaving = false

    private var preferences: PreferencesStore { binder.preferences }

    /// Static so the literals are validated once, outside the view body.
    private enum Links {
        static let instructions = URL(string: "https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token")!
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsPickerRow(
                L10n.text("Price Zone"), detail: L10n.text("Your bidding zone for European spot prices."),
                selection: Binding(get: { zone }, set: { selected in
                    zone = selected
                    guard hasSavedToken, let selected else { return }
                    preferences.europeanSpotZone = selected
                    binder.bump()
                    binder.notify(.features)
                }),
                options: (hasSavedToken ? [] : [nil]) + EuropeanSpotZone.allCases.map(Optional.some)
            ) { $0?.rawValue ?? L10n.text("Choose") }
            SettingsRow(L10n.text("ENTSO-E Transparency Platform"),
                        detail: hasSavedToken ? L10n.text("Key saved") : L10n.text("Spot prices need your own free token.")) {
                if hasSavedToken {
                    Button(L10n.text("Remove"), action: removeToken).buttonStyle(.hisSecondary).controlSize(.small)
                } else {
                    Link(L10n.text("Get a token"), destination: Links.instructions).hisType(.label)
                }
            }
            if !hasSavedToken {
                SettingsRow(L10n.text("Token"), isDependent: true) {
                    HStack(spacing: 8) {
                        HisSecureField("", text: $token, label: L10n.text("ENTSO-E token")).frame(width: 220)
                        Button(isSaving ? L10n.text("Checking…") : L10n.text("Save")) { Task { await saveToken() } }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(isSaving || zone == nil || token.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                    }
                }
            }
            if let error { InlineValidationLabel(message: error).padding(.bottom, 6) }
        }
        .task {
            zone = preferences.europeanSpotZone
            do {
                hasSavedToken = try await Self.readToken(preferences.keychain) != nil
            } catch {
                self.error = error.localizedDescription
            }
        }
    }

    /// A save checks the token once, so a mistyped or revoked one cannot report success and
    /// leave the planner waiting for prices it will never receive.
    private func saveToken() async {
        let trimmed = token.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let zone, !trimmed.isEmpty, !isSaving else { return }
        isSaving = true
        defer { isSaving = false }
        switch await ENTSOEDayAheadClient.shared.verify(zone: zone, token: trimmed) {
        case .rejected:
            error = L10n.text("ENTSO-E rejected this token. Check that the whole token was copied and that it is still active.")
        case .unavailable:
            error = L10n.text("ENTSO-E did not answer, so the token could not be checked. Nothing was saved; try again in a moment.")
        case .prices:
            do {
                try preferences.keychain.saveENTSOEToken(trimmed)
            } catch {
                self.error = error.localizedDescription
                return
            }
            preferences.europeanSpotZone = zone
            hasSavedToken = true
            token = ""
            error = nil
            binder.bump()
            binder.notify(.features)
            // The client keeps a zone's answer for up to 15 minutes. A corrected token must not
            // wait behind the previous one's answer.
            await ENTSOEDayAheadClient.shared.reset()
        }
    }

    private func removeToken() {
        do {
            try preferences.keychain.deleteENTSOEToken()
        } catch {
            self.error = error.localizedDescription
            return
        }
        preferences.europeanSpotZone = nil
        hasSavedToken = false
        error = nil
        binder.bump()
        binder.notify(.features)
        Task { await ENTSOEDayAheadClient.shared.reset() }
    }

    /// Keychain reads are synchronous and can block while macOS shows an Access Control prompt.
    /// A nonisolated `async` function runs on the concurrent executor, so the prompt waits on a
    /// pool thread instead of the main actor, and cancellation still propagates.
    private nonisolated static func readToken(_ keychain: KeychainStore) async throws -> String? {
        try keychain.readENTSOEToken()
    }
}
