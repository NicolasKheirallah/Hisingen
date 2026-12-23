import SwiftUI
@testable import HisingenDomain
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
    @State private var charges = MarketCharges()
    @State private var chargeTexts = ["", "", "", ""]

    private var preferences: PreferencesStore { binder.preferences }

    /// Static so the literals are validated once, outside the view body.
    private enum Links {
        static let instructions = URL(string: "https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token")!
        static let platform = URL(string: "https://transparency.entsoe.eu/")!
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if !zone.isOctopusAgile {
                Link(L10n.text("ENTSO-E Transparency Platform"), destination: Links.instructions)
                    .hisType(.label, weight: .semibold)
            }

            Picker(L10n.text("Price Zone"), selection: $zone) {
                ForEach(EuropeanSpotZone.allCases) { Text($0.title).tag($0) }
            }
            .onChange(of: zone) { _, selected in
                loadCharges(selected)
                // A zone that needs a token is saved with the token. Agile needs none, so it waits
                // for the reader's own button and is followed only while one Agile region is in use.
                let inUse = preferences.europeanSpotZone
                guard selected.isOctopusAgile ? inUse?.isOctopusAgile == true : hasSavedToken else { return }
                preferences.europeanSpotZone = selected
                binder.bump()
                binder.notify(.features)
            }

            if zone.isOctopusAgile {
                agileRows
            } else if hasSavedToken {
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

            if hasSavedToken, !zone.isOctopusAgile {
                DisclosureGroup(L10n.text("Taxes and fees")) {
                    VStack(alignment: .leading, spacing: 6) {
                        chargeField(L10n.text("Provider markup per kWh"), 0)
                        chargeField(L10n.text("Energy tax per kWh"), 1)
                        chargeField(L10n.text("Grid fee per kWh"), 2)
                        chargeField(L10n.text("VAT %"), 3)
                        Toggle(L10n.text("The grid fee already includes VAT"), isOn: Binding(
                            get: { charges.gridFeeIncludesVAT },
                            set: { charges.gridFeeIncludesVAT = $0; saveCharges() }))
                        Text(L10n.text("Amounts are in the currency of the price series. Leave out anything your supplier total already covers."))
                            .hisType(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .padding(.top, 4)
                }
                .disclosureGroupStyle(WholeRowDisclosureStyle())
                .hisType(.body, weight: .medium)
            }
        }
        .task {
            zone = preferences.europeanSpotZone ?? .no1
            loadCharges(zone)
            do {
                hasSavedToken = try await Self.readToken(preferences.keychain) != nil
            } catch {
                self.error = error.localizedDescription
            }
        }
    }

    private var agileRows: some View {
        VStack(alignment: .leading, spacing: 6) {
            if preferences.europeanSpotZone == zone {
                HStack {
                    Label(L10n.text("Using these prices"), systemImage: "checkmark.seal")
                    Spacer()
                    Button(L10n.text("Remove")) { setAgile(nil) }
                        .buttonStyle(.hisSecondary)
                }
            } else {
                Button(L10n.text("Use Octopus Agile prices")) { setAgile(zone) }
                    .buttonStyle(.hisSecondary)
            }
            Text(L10n.text("Hisingen asks Octopus Energy for the half-hour unit rates of this region. No account or key is sent. The region letter ends the tariff code on your bill."))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func setAgile(_ selected: EuropeanSpotZone?) {
        preferences.europeanSpotZone = selected
        binder.bump()
        binder.notify(.features)
        Task { await ENTSOEDayAheadClient.shared.reset() }
    }

    private func chargeField(_ title: String, _ index: Int) -> some View {
        HStack {
            Text(title).hisType(.body)
            Spacer()
            HisTextField("0", text: Binding(get: { chargeTexts[index] }, set: { chargeTexts[index] = $0; saveCharges() }))
                .frame(width: 90)
                .multilineTextAlignment(.trailing)
                .controlSize(.small)
                .accessibilityLabel(title)
        }
    }

    private func loadCharges(_ zone: EuropeanSpotZone) {
        charges = preferences.marketCharges(for: zone)
        chargeTexts = [charges.markup, charges.energyTax, charges.gridFee, charges.vatPercent].map {
            $0 == 0 ? "" : String(format: "%g", locale: L10n.displayLocale, $0)
        }
    }

    /// An empty or unreadable field counts as nothing.
    private func saveCharges() {
        let values = chargeTexts.map { text in
            NumberParsing.decimal(from: text).flatMap { $0 >= 0 && $0 <= 1_000 ? $0 : nil } ?? 0
        }
        charges.markup = values[0]
        charges.energyTax = values[1]
        charges.gridFee = values[2]
        charges.vatPercent = values[3]
        preferences.setMarketCharges(charges, for: zone)
        binder.bump()
        binder.notify(.presentation)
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
