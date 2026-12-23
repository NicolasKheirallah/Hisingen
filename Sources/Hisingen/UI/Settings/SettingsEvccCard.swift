import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings, Electricity: an optional read-only view of one evcc loadpoint. It reads while the card
/// is on screen and keeps the last answer, labelled as such, when evcc stops answering.
@MainActor
struct SettingsEvccCard: View {
    let preferences: PreferencesStore
    var client = EvccClient()

    @State private var address = ""
    @State private var saved = ""
    @State private var reading: (point: EvccLoadpoint, at: Date)?
    @State private var failure: EvccClient.Failure?

    private static let interval: Duration = .seconds(30)

    var body: some View {
        SettingsConnectedServiceCard(
            title: "evcc",
            symbol: "ev.charger",
            detail: "Optional. Reads the first charging point of your own evcc on the local network. Hisingen never changes anything in evcc."
        ) {
            if saved.isEmpty { setup } else { connected }
        }
        .onAppear { saved = preferences.evccAddress }
        .task(id: saved) { await poll() }
    }

    private var setup: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                HisTextField("evcc.local:7070", text: $address)
                    .accessibilityLabel(L10n.text("evcc address"))
                Button(L10n.text("Save")) { save() }
                    .buttonStyle(.hisSecondary)
                    .disabled(address.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
            if let failure { InlineValidationLabel(message: Self.message(failure)) }
        }
    }

    private var connected: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let reading {
                if !reading.point.title.isEmpty { KVRow(L10n.text("Charging point"), reading.point.title) }
                KVRow(L10n.text("Status"), Self.status(reading.point))
                KVRow(L10n.text("Power"), Format.powerKw(reading.point.chargePowerW / 1_000))
                KVRow(L10n.text("This session"), Format.energyKwh(reading.point.chargedEnergyWh / 1_000))
                if let soc = reading.point.vehicleSoc { KVRow(L10n.text("Battery"), "\(Int(soc.rounded()))%") }
                if !reading.point.mode.isEmpty { KVRow(L10n.text("evcc mode"), reading.point.mode) }
                Text(failure == nil
                     ? L10n.format("Read at %@", Format.shortTime(date: reading.at))
                     : L10n.format("Last known, read at %@", Format.shortTime(date: reading.at)))
                    .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                if reading.point.mode != "off", preferences.plannerAutoStartEnabled {
                    Text(L10n.text("evcc and Hisingen's auto-start can both control charging. Keep only one of them on."))
                        .hisType(.label).foregroundStyle(HisingenTheme.ink)
                        .padding(9)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .hisNotice(HisingenTheme.semanticWarning)
                }
            } else if failure == nil {
                ProgressView().controlSize(.small)
            }
            if let failure { InlineValidationLabel(message: Self.message(failure)) }
            Button(L10n.text("Remove")) {
                preferences.evccAddress = ""
                saved = ""
                reading = nil
                failure = nil
            }
            .buttonStyle(.hisSecondary)
        }
    }

    private func save() {
        switch EvccClient.stateURL(address) {
        case .failure(let problem): failure = problem
        case .success:
            failure = nil
            let value = address.trimmingCharacters(in: .whitespacesAndNewlines)
            preferences.evccAddress = value
            saved = value
            address = ""
        }
    }

    private func poll() async {
        let target = saved
        guard !target.isEmpty else { return }
        while !Task.isCancelled {
            let result = await client.loadpoint(address: target)
            guard !Task.isCancelled, target == saved else { return }
            switch result {
            case .success(let point):
                reading = (point, Date())
                failure = nil
            case .failure(let problem):
                failure = problem
            }
            try? await Task.sleep(for: Self.interval)
        }
    }

    private static func status(_ point: EvccLoadpoint) -> String {
        if point.charging { return L10n.text("Charging") }
        return point.connected ? L10n.text("Plugged in") : L10n.text("Not plugged in")
    }

    private static func message(_ failure: EvccClient.Failure) -> String {
        switch failure {
        case .address: L10n.text("Enter the address of your evcc, such as evcc.local:7070.")
        case .notLocal: L10n.text("Only an evcc on your own network can be read.")
        case .unreachable: L10n.text("evcc did not answer.")
        case .signInRequired: L10n.text("evcc asks for a sign-in, which Hisingen does not support.")
        case .unreadable: L10n.text("The answer from evcc could not be read.")
        }
    }
}
