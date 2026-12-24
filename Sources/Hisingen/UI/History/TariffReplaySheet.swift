import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// History → Compare Two Contracts: the same recorded home charging under two supplier contracts.
@MainActor
struct TariffReplaySheet: View {
    let history: HistoryWorkspace
    let preferences: PreferencesStore

    @Environment(\.dismiss) private var dismiss
    @State private var first = Draft()
    @State private var second = Draft()
    @State private var months = 1
    @State private var result: TariffReplay?
    @State private var isWorking = false

    private struct Draft {
        var kind = ReplayContract.Kind.fixed
        var price = ""
        var markup = "0"
        var fee = "0"
        var includesVAT = true

        var contract: ReplayContract? {
            func value(_ text: String, limit: Double) -> Double? {
                NumberParsing.decimal(from: text).flatMap { $0 >= 0 && $0 <= limit ? $0 : nil }
            }
            guard let fee = value(fee, limit: 100_000) else { return nil }
            var contract = ReplayContract(kind: kind, includesVAT: includesVAT, monthlyFee: fee)
            if kind == .fixed {
                guard let price = value(price, limit: 1_000) else { return nil }
                contract.pricePerKwh = price
            } else {
                guard let markup = value(markup, limit: 10_000) else { return nil }
                contract.markupOrePerKwh = markup
            }
            return contract
        }
    }

    private var marketOffered: Bool { preferences.marketCountry.offersMarketPricing }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Compare two contracts")).hisType(.heading, weight: .semibold)
            note(L10n.text("Replays the home charging of every car over complete months. Grid and power-peak fees are the same under either contract and are left out, as are tiered or discounted tariffs."))
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    form(L10n.text("First contract"), draft: $first)
                    PanelRule()
                    form(L10n.text("Second contract"), draft: $second)
                    PanelRule()
                    Picker(L10n.text("Period"), selection: $months) {
                        Text(L10n.text("Last month")).tag(1)
                        Text(L10n.text("Last 3 months")).tag(3)
                        Text(L10n.text("Last 12 months")).tag(12)
                    }
                    if let result { outcome(result) }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            HStack {
                if isWorking { ProgressView().controlSize(.small) }
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("Compare")) { compare() }
                    .disabled(isWorking || first.contract == nil || second.contract == nil)
            }
        }
        .padding(16)
        .frame(width: 420, height: 540)
    }

    private func form(_ title: String, draft: Binding<Draft>) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).hisType(.body, weight: .semibold)
            if marketOffered {
                Picker(L10n.text("Price type"), selection: draft.kind) {
                    Text(L10n.text("Fixed rate")).tag(ReplayContract.Kind.fixed)
                    Text(L10n.text("Hourly price")).tag(ReplayContract.Kind.hourly)
                    Text(L10n.text("15-minute price")).tag(ReplayContract.Kind.quarterHourly)
                }
            }
            if draft.wrappedValue.kind == .fixed {
                field(L10n.text("Price per kWh"), text: draft.price)
            } else {
                field(L10n.text("Provider markup in öre/kWh"), text: draft.markup)
                Toggle(L10n.text("Add 25% VAT"), isOn: draft.includesVAT)
            }
            field(L10n.text("Monthly fee"), text: draft.fee)
        }
    }

    private func field(_ title: String, text: Binding<String>) -> some View {
        HStack {
            Text(title).hisType(.body)
            Spacer()
            HisTextField("", text: text)
                .frame(width: 90)
                .multilineTextAlignment(.trailing)
                .controlSize(.small)
                .accessibilityLabel("\(title)")
        }
    }

    @ViewBuilder
    private func outcome(_ result: TariffReplay) -> some View {
        if result.coveredDays == 0 || result.energyKwh <= 0 {
            note(L10n.text("No home charging in this period could be priced under both contracts."))
        } else {
            KVRow(L10n.text("Energy"), Format.energyKwh(result.energyKwh))
            row(L10n.text("First contract"), result.first)
            row(L10n.text("Second contract"), result.second)
            let difference = result.second.total - result.first.total
            KVRow(difference >= 0 ? L10n.text("First is cheaper by") : L10n.text("Second is cheaper by"),
                  money(abs(difference)))
        }
        if !result.incompleteDays.isEmpty {
            note(L10n.format("Days left out of both for lack of a price: %d. Compared days: %d.",
                             result.incompleteDays.count, result.coveredDays))
        }
    }

    private func row(_ title: String, _ side: TariffReplay.Side) -> some View {
        KVRow(title, money(side.total),
              info: L10n.format("Energy %@, fees %@.", money(side.energyCost), money(side.fees)))
    }

    private func money(_ amount: Double) -> String {
        Format.currency(amount, symbol: preferences.currencySymbol)
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func compare() {
        guard let a = first.contract, let b = second.contract else { return }
        isWorking = true
        result = nil
        Task {
            result = await history.replayTariffs(a, b, months: months)
            isWorking = false
        }
    }
}
