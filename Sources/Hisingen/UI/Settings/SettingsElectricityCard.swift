import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Electricity. The country decides what is offered: Sweden unlocks market-linked
/// pricing (zone, contract, provider) and, as a sibling card, the charging planner; any other
/// country gets the typed-in rate and the optional night tariff. Charge costs everywhere in
/// the app read from what is set here. A country change goes out as a feature change so the
/// background planner starts or stops with it.
@MainActor
struct SettingsElectricityCard: View {
    let binder: PreferenceBinder
    var state: VehicleState? = nil
    var tibberZone: ElspotZone? = nil
    var gridTariff: GridTariff = .none

    private var preferences: PreferencesStore { binder.preferences }
    @State private var showsContracts = false

    /// A saved ENTSO-E connection stays reachable in every market, including Sweden, so its
    /// token can be removed or its zone changed without Erase All Data. Outside Sweden the
    /// section is always drawn, which is also the only way to add the first token.
    static func showsEuropeanSpotSection(_ preferences: PreferencesStore) -> Bool {
        preferences.europeanSpotZone != nil || !preferences.hasPriceSource
    }

    private var suggestedZone: ElspotZone? {
        guard let latitude = state?.location?.latitude else { return nil }
        let zone = ChargingPlannerSupport.suggestedZone(latitude: latitude)
        return zone == preferences.electricityPriceZone ? nil : zone
    }

    var body: some View {
        SettingsCard(L10n.text("Electricity Rate"), note: L10n.text("What charge costs are worked out from, everywhere in Hisingen.")) {
            SettingsPickerRow(
                L10n.text("Country"),
                detail: preferences.hasPriceSource ? L10n.text("Market prices, providers and the charging planner are available") : nil,
                selection: binder(\.marketCountry, .features), options: MarketCountry.allCases) { $0.title }
            if preferences.marketCountry.offersMarketPricing { priceZoneSection }
            if Self.showsEuropeanSpotSection(preferences) { SettingsEuropeanSpotSection(binder: binder) }
            SettingsElectricityRateSection(binder: binder, offersAutomatic: preferences.hasPriceSource, gridTariff: gridTariff)
            SettingsActionRow(
                title: L10n.text("Dated electricity contracts"),
                button: L10n.text("button.open")) { showsContracts = true }
            SettingsGridCarbonSection(binder: binder)
        }
        .hisAnimation(Motion.layout, value: preferences.marketCountry)
        .sheet(isPresented: $showsContracts) {
            ElectricityContractsSheet(
                binder: binder, history: HistoryWorkspace(database: .shared, preferences: preferences))
        }
    }

    @ViewBuilder
    private var priceZoneSection: some View {
        SettingsPickerRow(
            L10n.text("Price Zone"), detail: L10n.text("Used for spot prices and when Tibber prices are unavailable."),
            selection: binder(\.electricityPriceZone, .features), options: ElspotZone.allCases) { $0.title }
        if let tibberZone, tibberZone != preferences.electricityPriceZone {
            zoneSuggestion(tibberZone, message: L10n.format("Tibber puts this home in %@", tibberZone.title))
        }
        if let suggestedZone, suggestedZone != tibberZone {
            zoneSuggestion(suggestedZone, message: L10n.format("The vehicle's location suggests %@", suggestedZone.title))
        }
    }

    private func zoneSuggestion(_ zone: ElspotZone, message: String) -> some View {
        SettingsNotice(symbol: "location", title: message, tint: HisingenTheme.accent, button: L10n.text("Use")) {
            binder(\.electricityPriceZone, .features).wrappedValue = zone
        }
        .padding(.vertical, 6)
    }
}

@MainActor
struct SettingsElectricityWithSupplier: View {
    @ObservedObject var model: HomeChargingModel
    let binder: PreferenceBinder
    let state: VehicleState?

    var body: some View {
        SettingsElectricityCard(binder: binder, state: state, tibberZone: model.tibberHome?.elspotZone,
                                gridTariff: model.gridTariff)
    }
}
