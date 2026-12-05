import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct EuropeanSpotPlannerCard: View {
    let state: VehicleState
    let zone: EuropeanSpotZone
    let preferences: PreferencesStore

    @State private var prices: EuropeanSpotPrices?
    @State private var loadedZone: EuropeanSpotZone?
    @State private var loaded = false
    /// Set when the Keychain is waiting for the owner to approve access. That is not a missing
    /// token, and each retry can block its thread on the pending prompt, so the card asks once.
    @State private var consentMessage: String?

    /// Static so the literal is validated once, outside the view body.
    private enum Links {
        static let platform = URL(string: "https://transparency.entsoe.eu/")!
    }

    private var refreshKey: String {
        "\(zone.rawValue)|\(Int(state.freshness.fetchedAt.timeIntervalSince1970 / 900))"
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "chart.bar", title: L10n.text("Charging Planner"), color: HisingenTheme.semanticWarning)
                if let consentMessage {
                    Text(consentMessage).hisCaptionLeading()
                } else if let prices, loadedZone == zone {
                    let now = Date()
                    if let plan = plan(using: prices, now: now) {
                        let start = Format.shortTime(date: plan.start, timeZone: zone.calendar.timeZone)
                        let end = Format.shortTime(date: plan.end, timeZone: zone.calendar.timeZone)
                        KVRow(Format.shortDate(date: plan.start), "\(start)–\(end)")
                        KVRow(L10n.text("Price per kWh"), Format.currency(plan.averagePrice, symbol: plan.currency, decimals: 3))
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
                Link(L10n.format("ENTSO-E Transparency Platform · %@", zone.rawValue), destination: Links.platform)
                    .hisType(.caption)
            }
        }
        .task(id: refreshKey) {
            // A pending consent is not a missing token, and asking again would raise the prompt
            // again. Nothing changes until the view is rebuilt.
            guard consentMessage == nil else { return }
            loaded = false
            let keychain = preferences.keychain
            let token: String?
            do {
                token = try await Self.readToken(keychain)
            } catch {
                guard !Task.isCancelled else { return }
                loaded = true
                if KeychainError.isInteractionRequired(error) {
                    consentMessage = error.localizedDescription
                } else {
                    prices = nil
                }
                return
            }
            guard !Task.isCancelled else { return }
            var result: EuropeanSpotPrices?
            if let token, !token.isEmpty {
                result = await ENTSOEDayAheadClient.shared.prices(zone: zone, token: token)
            }
            guard !Task.isCancelled else { return }
            prices = result
            loadedZone = zone
            loaded = true
        }
    }

    /// Keychain reads are synchronous and can block while macOS shows an Access Control prompt.
    /// A nonisolated `async` function runs on the concurrent executor, so the prompt waits on a
    /// pool thread instead of the main actor, and cancellation still propagates.
    private nonisolated static func readToken(_ keychain: KeychainStore) async throws -> String? {
        try keychain.readENTSOEToken()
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
            granularity: first.endDate.timeIntervalSince(first.startDate),
            currency: prices.currency
        )
    }
}
