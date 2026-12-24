import SwiftUI
@testable import HisingenDomain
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
    @State private var charges = MarketCharges()

    private var preferences: PreferencesStore { binder.preferences }

    /// Static so the literals are validated once, outside the view body.
    private enum Links {
        static let instructions = URL(string: "https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token")!
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsPickerRow(
                L10n.text("Price Zone"), detail: L10n.text("Your bidding zone for European spot prices."),
                selection: Binding(get: { zone }, set: { choose($0) }),
                options: (hasSavedToken ? [] : [nil]) + EuropeanSpotZone.allCases.map(Optional.some)
            ) { $0?.title ?? L10n.text("Choose") }
            if let zone, zone.isOctopusAgile { agileRow(zone) } else { tokenRows }
            if let error { InlineValidationLabel(message: error).padding(.bottom, 6) }
            if hasSavedToken, let zone, !zone.isOctopusAgile { chargeRows(zone) }
        }
        .task {
            zone = preferences.europeanSpotZone
            if let zone { charges = preferences.marketCharges(for: zone) }
            do {
                hasSavedToken = try await Self.readToken(preferences.keychain) != nil
            } catch {
                self.error = error.localizedDescription
            }
        }
    }

    private func choose(_ selected: EuropeanSpotZone?) {
        zone = selected
        guard let selected else { return }
        charges = preferences.marketCharges(for: selected)
        // A zone that needs a token is saved with the token. Agile needs none, so it waits for the
        // reader's own button and is followed only while one Agile region is in use.
        let inUse = preferences.europeanSpotZone
        guard selected.isOctopusAgile ? inUse?.isOctopusAgile == true : hasSavedToken else { return }
        preferences.europeanSpotZone = selected
        binder.bump()
        binder.notify(.features)
    }

    @ViewBuilder
    private var tokenRows: some View {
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
    }

    private func agileRow(_ zone: EuropeanSpotZone) -> some View {
        let inUse = preferences.europeanSpotZone == zone
        return SettingsRow(
            inUse ? L10n.text("Using these prices") : "Octopus Agile",
            detail: L10n.text("Hisingen asks Octopus Energy for the half-hour unit rates of this region. No account or key is sent. The region letter ends the tariff code on your bill.")
        ) {
            Button(inUse ? L10n.text("Remove") : L10n.text("Use Octopus Agile prices")) { setAgile(inUse ? nil : zone) }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        }
    }

    private func setAgile(_ selected: EuropeanSpotZone?) {
        preferences.europeanSpotZone = selected
        binder.bump()
        binder.notify(.features)
        Task { await ENTSOEDayAheadClient.shared.reset() }
    }

    private func chargeRows(_ zone: EuropeanSpotZone) -> some View {
        DisclosureGroup(L10n.text("Taxes and fees")) {
            VStack(alignment: .leading, spacing: 0) {
                chargeField(L10n.text("Provider markup per kWh"), \.markup, zone)
                chargeField(L10n.text("Energy tax per kWh"), \.energyTax, zone)
                chargeField(L10n.text("Grid fee per kWh"), \.gridFee, zone)
                chargeField(L10n.text("VAT %"), \.vatPercent, zone)
                SettingsToggleRow(L10n.text("The grid fee already includes VAT"), isOn: Binding(
                    get: { charges.gridFeeIncludesVAT },
                    set: { charges.gridFeeIncludesVAT = $0; saveCharges(for: zone) }))
                SettingsNote(L10n.text("Amounts are in the currency of the price series. Leave out anything your supplier total already covers."))
                    .padding(.top, 6)
            }
            .padding(.top, 4)
            // Fields keep what is being typed, so another zone gets fields of its own.
            .id(zone)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body)
        .padding(.vertical, SettingsMetrics.rowPadding)
    }

    private func chargeField(_ title: String, _ path: WritableKeyPath<MarketCharges, Double>, _ zone: EuropeanSpotZone) -> some View {
        let value = charges[keyPath: path]
        return SettingsFieldRow(title, placeholder: "0",
                                value: value == 0 ? "" : String(format: "%g", locale: L10n.displayLocale, value)) { text in
            guard text.isEmpty || NumberParsing.decimal(from: text).map({ $0 >= 0 && $0 <= 1_000 }) == true else {
                return L10n.text("Enter a number.")
            }
            charges[keyPath: path] = NumberParsing.decimal(from: text) ?? 0
            saveCharges(for: zone)
            return nil
        }
    }

    private func saveCharges(for zone: EuropeanSpotZone) {
        preferences.setMarketCharges(charges, for: zone)
        binder.bump()
        binder.notify(.presentation)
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
        if preferences.europeanSpotZone?.isOctopusAgile != true { preferences.europeanSpotZone = nil }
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
