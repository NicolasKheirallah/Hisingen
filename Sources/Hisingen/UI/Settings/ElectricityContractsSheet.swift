import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Electricity → Dated contracts. Terms are saved as entered; recorded sessions change
/// only after the reader has seen the preview and applies it.
@MainActor
struct ElectricityContractsSheet: View {
    let binder: PreferenceBinder
    let history: HistoryWorkspace

    @Environment(\.dismiss) private var dismiss
    @State private var contracts: [DatedElectricityContract] = []
    @State private var effectiveFrom = Calendar.current.startOfDay(for: Date())
    @State private var kind = DatedElectricityContract.Kind.fixed
    @State private var priceText = ""
    @State private var nightText = ""
    @State private var nightStart = 22
    @State private var nightEnd = 6
    @State private var markupText = "0"
    @State private var otherText = "0"
    @State private var includesVAT = true
    @State private var currency = ""
    @State private var isPublicPlan = false
    @State private var network = ""
    @State private var feeText = ""
    @State private var standardText = ""
    @State private var subscriptions: [SubscriptionComparison] = []
    @State private var preview: ContractRepricingPreview?
    @State private var pricedCount = 0
    @State private var isWorking = false
    @State private var message: String?

    private static let listedChanges = 50

    private var draft: DatedElectricityContract? {
        var contract = DatedElectricityContract(
            effectiveFrom: Calendar.current.startOfDay(for: effectiveFrom), kind: kind, currency: currency)
        if isPublicPlan {
            let name = network.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !name.isEmpty else { return nil }
            contract.network = name
            if !feeText.isEmpty || !standardText.isEmpty {
                // Both or neither: a fee without the price it saves on compares nothing.
                guard let fee = NumberParsing.decimal(from: feeText), fee >= 0, fee <= 100_000,
                      SettingsValidation.isValidElectricityPrice(standardText),
                      let standard = NumberParsing.decimal(from: standardText) else { return nil }
                contract.monthlyFee = fee
                contract.standardPricePerKwh = standard
            }
            // A network sells at its own price; the home market settings say nothing about it.
            contract.kind = .fixed
        }
        switch contract.kind {
        case .fixed:
            guard SettingsValidation.isValidElectricityPrice(priceText),
                  let price = NumberParsing.decimal(from: priceText),
                  SettingsValidation.isValidCurrencySymbol(currency) else { return nil }
            contract.pricePerKwh = price
            if !nightText.isEmpty {
                guard SettingsValidation.isValidElectricityPrice(nightText),
                      let night = NumberParsing.decimal(from: nightText) else { return nil }
                contract.nightPricePerKwh = night
                contract.nightStartHour = nightStart
                contract.nightEndHour = nightEnd
            }
        case .market:
            guard SettingsValidation.isValidOre(markupText), SettingsValidation.isValidOre(otherText),
                  let markup = NumberParsing.decimal(from: markupText),
                  let other = NumberParsing.decimal(from: otherText) else { return nil }
            contract.currency = "kr"
            contract.markupOrePerKwh = markup
            contract.otherChargesOrePerKwh = other
            contract.includesVAT = includesVAT
        }
        return contract
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Dated electricity contracts"))
                .hisType(.heading, weight: .semibold)
            Text(L10n.text("Each contract applies from its first day until the next one starts. A charge that runs past midnight into a new contract is priced in two parts."))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    contractList
                    PanelRule()
                    form
                    PanelRule()
                    if !subscriptions.isEmpty {
                        subscriptionRows
                        PanelRule()
                    }
                    repricing
                }
            }
            HStack {
                if isWorking { ProgressView().controlSize(.small) }
                Spacer()
                Button(L10n.text("Done")) { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(16)
        .frame(width: 420, height: 520)
        .onAppear {
            currency = binder.preferences.currencySymbol
            reload()
        }
        .task(id: "\(contracts.map(\.id).joined())-\(pricedCount)") {
            subscriptions = await history.subscriptionComparisons()
        }
    }

    @ViewBuilder
    private var contractList: some View {
        if contracts.isEmpty {
            Text(L10n.text("No dated contracts yet. Add your previous contract and the new one."))
                .hisType(.label)
                .foregroundStyle(.secondary)
        }
        ForEach(contracts) { contract in
            HStack(spacing: 8) {
                VStack(alignment: .leading, spacing: 2) {
                    let from = L10n.format("From %@", Format.dateFormatter.string(from: contract.effectiveFrom))
                    Text(contract.network.map { "\($0) · \(from)" } ?? from)
                        .hisType(.body, weight: .medium)
                    Text(summary(contract))
                        .hisType(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Button(L10n.text("Remove")) {
                    history.deleteElectricityContract(id: contract.id)
                    reload()
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .accessibilityLabel(L10n.format("Remove the contract from %@",
                                                Format.dateFormatter.string(from: contract.effectiveFrom)))
            }
        }
    }

    private func summary(_ contract: DatedElectricityContract) -> String {
        switch contract.kind {
        case .fixed:
            var text = L10n.format("%@/kWh", Format.currency(contract.pricePerKwh, symbol: contract.currency, decimals: 2))
            if let night = contract.nightPricePerKwh {
                text += " · " + L10n.format("night %@/kWh",
                                            Format.currency(night, symbol: contract.currency, decimals: 2))
            }
            return text
        case .market:
            return L10n.format("Market price, %@ öre markup, %@ öre other charges",
                               String(format: "%.1f", locale: L10n.displayLocale, contract.markupOrePerKwh),
                               String(format: "%.1f", locale: L10n.displayLocale, contract.otherChargesOrePerKwh))
        }
    }

    private var form: some View {
        VStack(alignment: .leading, spacing: 8) {
            Picker(L10n.text("Applies to"), selection: $isPublicPlan) {
                Text(L10n.text("Home")).tag(false)
                Text(L10n.text("Public network")).tag(true)
            }
            .pickerStyle(.segmented)
            if isPublicPlan {
                field(L10n.text("Network name"), text: $network)
                Text(L10n.text("Applies to public sessions whose location name contains this name."))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            DatePicker(L10n.text("Starts on"), selection: $effectiveFrom, displayedComponents: .date)
            if !isPublicPlan {
                Picker(L10n.text("Price type"), selection: $kind) {
                    Text(L10n.text("Fixed rate")).tag(DatedElectricityContract.Kind.fixed)
                    Text(L10n.text("Market price")).tag(DatedElectricityContract.Kind.market)
                }
                .pickerStyle(.segmented)
            }
            if isPublicPlan || kind == .fixed {
                field(L10n.text("Price per kWh"), text: $priceText)
                field(L10n.text("Night rate"), text: $nightText, prompt: L10n.text("Optional"))
                if !nightText.isEmpty {
                    HStack {
                        Stepper(L10n.format("From %@", Format.clockTime(hour: nightStart)), value: $nightStart, in: 0...23)
                        Stepper(L10n.format("Until %@", Format.clockTime(hour: nightEnd)), value: $nightEnd, in: 0...23)
                    }
                }
                field(L10n.text("Currency"), text: $currency)
                if isPublicPlan {
                    field(L10n.text("Monthly fee"), text: $feeText, prompt: L10n.text("Optional"))
                    field(L10n.text("Price per kWh without subscription"), text: $standardText, prompt: L10n.text("Optional"))
                }
            } else {
                field(L10n.text("Provider markup in öre/kWh"), text: $markupText)
                field(L10n.text("Other charges in öre/kWh"), text: $otherText)
                Toggle(L10n.text("Add 25% VAT"), isOn: $includesVAT)
            }
            Button(L10n.text("Add contract")) {
                guard let draft else { return }
                // One term per starting day and network: a second entry replaces the first.
                for existing in contracts where existing.effectiveFrom == draft.effectiveFrom
                    && existing.network?.lowercased() == draft.network?.lowercased() {
                    history.deleteElectricityContract(id: existing.id)
                }
                if !history.saveElectricityContract(draft) {
                    message = L10n.text("The contract could not be saved.")
                }
                reload()
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .disabled(draft == nil)
        }
    }

    private func field(_ title: String, text: Binding<String>, prompt: String = "") -> some View {
        HStack {
            Text(title).hisType(.body)
            Spacer()
            HisTextField(prompt, text: text)
                .frame(width: 90)
                .multilineTextAlignment(.trailing)
                .controlSize(.small)
                .accessibilityLabel(title)
        }
    }

    private var subscriptionRows: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(L10n.text("Is the subscription worth it?")).hisType(.body, weight: .medium)
            ForEach(subscriptions, id: \.network) { item in
                let amount = Format.currency(abs(item.saved), symbol: item.currency)
                Text(item.saved >= 0
                     ? L10n.format("%@: saved %@ over %d months.", item.network, amount, item.months)
                     : L10n.format("%@: cost %@ more over %d months.", item.network, amount, item.months))
                Text(L10n.format("%d sessions: %@ charging plus %@ fees, %@ at the standard price.", item.sessions,
                                 Format.currency(item.chargingCost, symbol: item.currency),
                                 Format.currency(item.fees, symbol: item.currency),
                                 Format.currency(item.standardCost, symbol: item.currency)))
                    .foregroundStyle(.secondary)
                if item.excluded > 0 {
                    Text(L10n.format("Left out for lack of a cost: %d", item.excluded)).foregroundStyle(.secondary)
                }
            }
            Text(L10n.text("The standard price is applied to the energy recorded for each session."))
                .foregroundStyle(.secondary)
        }
        .hisType(.caption)
        .fixedSize(horizontal: false, vertical: true)
    }

    private var repricing: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Button(L10n.text("Preview repricing")) { loadPreview() }
                    .disabled(isWorking)
                if pricedCount > 0 {
                    Button(L10n.text("Show recorded prices again")) {
                        _ = history.restoreRecordedPrices()
                        preview = nil
                        reload()
                        binder.notify(.presentation)
                    }
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            if pricedCount > 0 {
                Text(L10n.format("Sessions showing a contract price: %d", pricedCount))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            if let preview { previewRows(preview) }
            if let message {
                Text(message)
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder
    private func previewRows(_ preview: ContractRepricingPreview) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(L10n.format("Sessions that would change: %d", preview.changes.count))
                .hisType(.body, weight: .medium)
            ForEach(preview.totals, id: \.currency) { total in
                Text(L10n.format("Total for them: %@ now, %@ after",
                                 Format.currency(total.old, symbol: total.currency),
                                 Format.currency(total.new, symbol: total.currency)))
            }
            if preview.protected > 0 {
                Text(L10n.format("Left alone because of a typed, receipt or charger cost: %d", preview.protected))
            }
            if preview.noMarketPrice > 0 {
                Text(L10n.format("No market price on record: %d", preview.noMarketPrice))
            }
            if preview.mixedCurrency > 0 {
                Text(L10n.format("Spanning contracts in different currencies: %d", preview.mixedCurrency))
            }
            ForEach(preview.changes.prefix(Self.listedChanges)) { change in
                HStack {
                    Text(Format.dateFormatter.string(from: change.startedAt))
                    Spacer()
                    Text(money(change.oldAmount, change.oldCurrency))
                    Image(systemName: "arrow.right").accessibilityLabel(L10n.text("becomes"))
                    Text(change.newAmount == nil
                         ? L10n.text("recorded price") : money(change.newAmount, change.newCurrency))
                }
                .monospacedDigit()
                .accessibilityElement(children: .combine)
            }
            if preview.changes.count > Self.listedChanges {
                Text(L10n.format("And %d more.", preview.changes.count - Self.listedChanges))
            }
        }
        .hisType(.caption)
        if !preview.changes.isEmpty {
            Button(L10n.text("Apply these prices")) {
                if history.applyContractRepricing(preview) {
                    message = L10n.text("Applied. Recorded costs are kept and can be shown again.")
                    binder.notify(.presentation)
                } else {
                    message = L10n.text("The prices could not be saved.")
                }
                self.preview = nil
                reload()
            }
            .buttonStyle(.hisProminent)
            .controlSize(.small)
        }
    }

    private func money(_ amount: Double?, _ currency: String?) -> String {
        guard let amount else { return L10n.text("no price") }
        return Format.currency(amount, symbol: currency)
    }

    private func reload() {
        contracts = history.electricityContracts()
        pricedCount = history.contractPricedSessionCount
        preview = nil
    }

    private func loadPreview() {
        isWorking = true
        message = nil
        Task {
            preview = await history.contractRepricingPreview()
            isWorking = false
        }
    }
}
