import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsEuropeanSpotSection: View {
    let binder: PreferenceBinder
    @State private var token = ""
    @State private var error: String?
    @State private var zone: EuropeanSpotZone = .no1
    /// Whether the Keychain actually holds a token. The zone preference alone is not proof: it
    /// survives a failed write, and Erase All Data can remove the item behind this view's back.
    @State private var hasSavedToken = false
    @State private var isSaving = false

    private var preferences: PreferencesStore { binder.preferences }

    /// Static so the literals are validated once, outside the view body.
    private enum Links {
        static let instructions = URL(string: "https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token")!
        static let platform = URL(string: "https://transparency.entsoe.eu/")!
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Link(L10n.text("ENTSO-E Transparency Platform"), destination: Links.instructions)
                .hisType(.label, weight: .semibold)

            Picker(L10n.text("Price Zone"), selection: $zone) {
                ForEach(EuropeanSpotZone.allCases) { Text($0.rawValue).tag($0) }
            }
            .onChange(of: zone) { _, selected in
                guard hasSavedToken else { return }
                preferences.europeanSpotZone = selected
                binder.bump()
                binder.notify(.features)
            }

            if hasSavedToken {
                HStack {
                    Label(L10n.text("Key saved"), systemImage: "checkmark.seal")
                    Spacer()
                    Button(L10n.text("Remove")) { removeToken() }
                        .buttonStyle(.hisSecondary)
                }
            } else {
                HStack {
                    HisSecureField("ENTSO-E", text: $token)
                    Button(L10n.text("Save")) { Task { await saveToken() } }
                        .buttonStyle(.hisSecondary)
                        .disabled(isSaving || token.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
            }
            if let error { InlineValidationLabel(message: error) }
        }
        .task {
            zone = preferences.europeanSpotZone ?? .no1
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
        guard !trimmed.isEmpty, !isSaving else { return }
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
