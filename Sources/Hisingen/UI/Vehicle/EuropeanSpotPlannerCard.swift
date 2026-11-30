import SwiftUI

@MainActor
struct EuropeanSpotPlannerCard: View {
    let state: VehicleState
    let zone: EuropeanSpotZone
    let preferences: PreferencesStore

    @State private var prices: EuropeanSpotPrices?
    @State private var loadedZone: EuropeanSpotZone?
    @State private var loaded = false

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "chart.bar", title: L10n.text("Charging Planner"), color: HisingenTheme.semanticWarning)
                if let prices, loadedZone == zone {
                    let now = Date()
                    if let plan = plan(using: prices, now: now) {
                        let start = Format.shortTime(date: plan.start, timeZone: zone.calendar.timeZone)
                        let end = Format.shortTime(date: plan.end, timeZone: zone.calendar.timeZone)
                        KVRow(Format.shortDate(date: plan.start), "\(start)–\(end)")
                        KVRow(L10n.text("Price per kWh"), Format.currency(plan.averagePrice, symbol: prices.currency, decimals: 3))
                    }
                    if let current = ChargingPlanner.currentPrice(prices: prices.points, at: now) {
                        KVRow(L10n.text("Current price"), L10n.format("%@/kWh",
                              Format.currency(current, symbol: prices.currency, decimals: 3)))
                    }
                } else if loaded {
                    Text(L10n.text("Prices unavailable right now")).hisCaptionLeading()
                } else {
                    ProgressView().controlSize(.small)
                }
                Text(L10n.text("Spot prices exclude taxes and grid fees")).hisCaptionLeading()
                Link("ENTSO-E Transparency Platform · \(zone.rawValue)",
                     destination: URL(string: "https://transparency.entsoe.eu/")!)
                    .hisType(.caption)
            }
        }
        .task(id: "\(zone.rawValue)|\(Int(state.freshness.fetchedAt.timeIntervalSince1970 / 900))") {
            loaded = false
            let keychain = preferences.keychain
            let token = await Task.detached(priority: .utility) { try? keychain.readENTSOEToken() }.value
            var result: EuropeanSpotPrices?
            if let token { result = await ENTSOEDayAheadClient.shared.prices(zone: zone, token: token) }
            guard !Task.isCancelled else { return }
            prices = result
            loadedZone = zone
            loaded = true
        }
    }

    private func plan(using prices: EuropeanSpotPrices, now: Date) -> ChargingPlan? {
        let available = prices.points.filter { $0.endDate > now }
        guard let first = available.first, first.startDate <= now else { return nil }
        guard zip(available, available.dropFirst()).allSatisfy({ pair in pair.0.endDate == pair.1.startDate }) else { return nil }
        return ChargingPlanner.cheapestWindow(
            prices: available, now: now,
            energyKwh: ChargingPlannerSupport.neededEnergyKwh(
                batteryPercentage: state.energy.batteryPercentage, targetPercentage: state.energy.targetPercentage,
                usableCapacityKwh: state.configuredCapacityReference(
                    specification: preferences.vehicleSpecificationOverride(for: state.identity.vin)).kwh
            ),
            chargerPowerKw: ChargingPlannerSupport.powerKw(liveWatts: state.energy.powerWatts,
                                                           isCharging: state.isCharging,
                                                           configuredKw: preferences.electricityChargerPowerKw),
            granularity: first.endDate.timeIntervalSince(first.startDate)
        )
    }
}
