import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Electricity → "Electricity Rate". One switch decides where every
/// charge-cost figure comes from: a rate typed in (with the optional night tariff), or the
/// market spot price for the user's zone plus their provider's markup. Automatic mode asks
/// for the contract type (15-minute or hourly settlement), the provider, and the markup and
/// other per-kWh charges in öre as written on their price list; the app ships no provider
/// prices because those are per contract and change often.
@MainActor
struct SettingsElectricityRateSection: View {
    let binder: PreferenceBinder
    /// False outside Sweden: the market-linked mode is Swedish, so only the typed-in rate shows.
    var offersAutomatic = true
    /// The tariff entered under Grid Tariff, or `.none`. Shown in the worked price, and what decides
    /// whether the other-charges row still has a grid fee to ask for.
    var gridTariff: GridTariff = .none

    @State private var priceLookup: PriceLookup = .loading
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private enum PriceLookup: Equatable {
        case loading
        case unavailable
        /// The per-kWh price the settings produce, and which source it came from.
        case rate(PricePerKwhBreakdown, origin: PlannerPriceOrigin, tibberUnavailable: Bool)
    }

    private var preferences: PreferencesStore { binder.preferences }
    private var policy: ElectricityRatePolicy { preferences.electricityRatePolicy }

    private var lookupID: String {
        [preferences.electricityRateMode.rawValue, preferences.electricityPriceZone.rawValue,
         preferences.electricityPriceContract.rawValue, "\(gridTariff)",
         "\(preferences.electricityMarkupOrePerKwh)", "\(preferences.electricityOtherChargesOrePerKwh)",
         "\(preferences.electricityIncludesVAT)"].joined(separator: "|")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if offersAutomatic {
                SettingsPickerRow(L10n.text("Rate"), detail: L10n.text("For charge cost estimates"),
                                  selection: modeBinding, options: ElectricityRateMode.allCases) { $0.title }
            }
            Group { if policy.isAutomatic { automaticRows } else { fixedRows } }
                .transition(.hisDrop)
        }
        .hisAnimation(Motion.layout, value: preferences.electricityRateMode)
        .hisAnimation(Motion.layout, value: preferences.nightTariffEnabled)
        .task(id: lookupID) { await loadCurrentPrice() }
    }

    // MARK: - Mode

    /// Automatic prices are in SEK, so choosing it also sets the currency the rest of the app
    /// shows; the typed-in rate stays available as the fallback for uncovered sessions.
    private var modeBinding: Binding<ElectricityRateMode> {
        Binding(
            get: { preferences.electricityRateMode },
            set: { newMode in
                guard newMode != preferences.electricityRateMode else { return }
                preferences.electricityRateMode = newMode
                if newMode == .automatic {
                    preferences.currencySymbol = "kr"
                }
                binder.bump()
                binder.notify(.presentation)
            }
        )
    }

    // MARK: - Automatic

    @ViewBuilder
    private var automaticRows: some View {
        currentPriceRow
        SettingsPickerRow(L10n.text("Contract"), detail: L10n.text("How your contract settles the market price"),
                          selection: binder(\.electricityPriceContract, .presentation), options: ElectricityPriceContract.allCases) { $0.title }
        SettingsPickerRow(L10n.text("Provider"), detail: L10n.text("Your electricity retailer"),
                          selection: binder(\.electricityProvider, .presentation), options: ElectricityProvider.allCases) { $0.title }
        oreRow(
            "Provider markup",
            detail: preferences.electricityProvider == .other
                ? L10n.text("Påslag from your price list, excluding VAT")
                : L10n.format("Find the påslag on your %@ price list or invoice", preferences.electricityProvider.title),
            \.electricityMarkupOrePerKwh)
        oreRow(
            gridTariff.hasFee ? "Energy tax" : "Tax and grid fee",
            detail: gridTariff.hasFee
                ? L10n.text("Energy tax per kWh, excluding VAT. Your grid fee comes from Grid Tariff, so leave it out here.")
                : L10n.text("Optional: energy tax and grid fee per kWh, excluding VAT"),
            \.electricityOtherChargesOrePerKwh)
        SettingsToggleRow(L10n.text("Add 25% VAT"), detail: L10n.text("Spot prices exclude VAT; households pay it on the total"),
                          isOn: binder(\.electricityIncludesVAT, .presentation))
        rateField("Rate without market prices", detail: "Used for sessions the market prices do not cover", \.electricityPricePerKwh,
                  problem: "Enter a rate between 0.01 and 1,000.")
        SettingsNote(L10n.text("Market prices from elprisetjustnu.se. A changed contract type applies to sessions priced from now on; earlier ones keep their settlement."))
            .padding(.top, 10)
    }

    /// What the settings produce right now, so a wrong markup shows up as a wrong number
    /// before it shows up in History.
    private var currentPriceRow: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                Text(L10n.text("What you pay now"))
                    .hisType(.body)
                Spacer()
                switch priceLookup {
                case .loading:
                    Text(L10n.text("Fetching prices…"))
                        .hisType(.label)
                        .foregroundStyle(.secondary)
                case .unavailable:
                    Text(L10n.text("Market prices unavailable"))
                        .hisType(.label)
                        .foregroundStyle(.secondary)
                case .rate(let breakdown, _, _):
                    let price = L10n.format("%@/kWh", amount(breakdown.total))
                    Text(price)
                        .hisType(.body, weight: .bold)
                        .hisTelemetryValue(price, reduceMotion: reduceMotion)
                }
            }
            if case .rate(let breakdown, _, _) = priceLookup, breakdown.lines.count > 1 {
                ForEach(breakdown.lines, id: \.part.title) { line in
                    HStack(spacing: 8) {
                        Text(line.part.title)
                        Spacer(minLength: 8)
                        Text(amount(line.amount)).monospacedDigit()
                    }
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            if let basis = priceBasis {
                Text(basis)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(12)
        .background(HisingenTheme.palette.studioFill)
        .padding(.vertical, 8)
        .accessibilityElement(children: .combine)
    }

    private func amount(_ value: Double) -> String {
        Format.currency(value, symbol: preferences.currencySymbol, decimals: 2)
    }

    /// Says where the figure above comes from, because with Tibber connected the markup fields below
    /// do not move it.
    private var priceBasis: String? {
        guard case .rate(_, let origin, let tibberUnavailable) = priceLookup else { return nil }
        if origin == .tibber {
            return L10n.text("From Tibber, taxes included. The markup below applies to market prices only.")
        }
        return tibberUnavailable ? L10n.text("Tibber is unavailable. Market price plus your markup.") : nil
    }

    private func loadCurrentPrice() async {
        guard preferences.electricityRateMode == .automatic else { return }
        priceLookup = .loading
        let prices = await PlannerPriceProvider.shared.resolve(zone: preferences.electricityPriceZone)
        guard !Task.isCancelled else { return }
        if let breakdown = prices.currentBreakdown(policy: policy, tibberGridTariff: gridTariff, at: Date()) {
            priceLookup = .rate(breakdown, origin: prices.origin, tibberUnavailable: prices.isFallback)
        } else {
            priceLookup = .unavailable
        }
    }

    // MARK: - Fixed

    @ViewBuilder
    private var fixedRows: some View {
        rateField("Price per kWh", detail: "Typed-in rate for every session", \.electricityPricePerKwh,
                  problem: "Enter a rate between 0.01 and 1,000.")
        SettingsFieldRow(L10n.text("Currency symbol"), placeholder: "kr", width: 60, value: preferences.currencySymbol) { text in
            guard SettingsValidation.isValidCurrencySymbol(text) else {
                return L10n.text("Enter a currency symbol or code using 1–8 characters.")
            }
            preferences.currencySymbol = text
            changed()
            return nil
        }
        SettingsToggleRow(L10n.text("Night tariff"), detail: L10n.text("Splits session cost by when energy actually flowed"),
                          isOn: binder(\.nightTariffEnabled, .presentation))
        if preferences.nightTariffEnabled {
            rateField("Night rate", detail: nil, \.nightElectricityPricePerKwh,
                      problem: "Enter a night rate between 0.01 and 1,000.", isDependent: true)
            SettingsRow(L10n.text("Night hours"), isDependent: true) {
                HStack(spacing: 6) {
                    SettingsMenuPicker(L10n.text("Night starts"), selection: binder(\.nightTariffStartHour, .presentation),
                                       options: Array(0...23)) { Format.clockTime(hour: $0) }
                    Text(L10n.text("to")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    SettingsMenuPicker(L10n.text("Night ends"), selection: binder(\.nightTariffEndHour, .presentation),
                                       options: Array(0...23)) { Format.clockTime(hour: $0) }
                }
            }
        }
    }

    // MARK: - Rows

    private func changed() {
        binder.bump()
        binder.notify(.presentation)
    }

    private func rateField(_ title: String, detail: String?, _ path: ReferenceWritableKeyPath<PreferencesStore, Double>,
                           problem: String, isDependent: Bool = false) -> some View {
        SettingsFieldRow(
            L10n.text(title), detail: detail.map { L10n.text($0) }, placeholder: "2.00",
            unit: L10n.format("%@/kWh", preferences.currencySymbol), width: 70, isDependent: isDependent,
            value: Format.number(preferences[keyPath: path], decimals: 2)
        ) { text in
            guard let price = NumberParsing.decimal(from: text), (0.01...1_000).contains(price) else { return L10n.text(problem) }
            preferences[keyPath: path] = price
            changed()
            return nil
        }
    }

    private func oreRow(_ title: String, detail: String, _ path: ReferenceWritableKeyPath<PreferencesStore, Double>) -> some View {
        let value = preferences[keyPath: path]
        return SettingsFieldRow(
            L10n.text(title), detail: detail, placeholder: "0", unit: L10n.text("öre/kWh"), width: 70,
            value: Format.number(value, decimals: value == value.rounded() ? 0 : 1)
        ) { text in
            guard SettingsValidation.isValidOre(text), let ore = NumberParsing.decimal(from: text) else {
                return L10n.text("Enter an amount between 0 and 1,000 öre.")
            }
            preferences[keyPath: path] = ore
            changed()
            return nil
        }
    }
}
