import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct EuropeanSpotPlannerCard<SolarSection: View>: View {
    let state: VehicleState
    let zone: EuropeanSpotZone
    let preferences: PreferencesStore
    var scenarioDeparture: Binding<Date>?
    let solar: DepartureScenario.SolarInput?
    @ViewBuilder let solarSection: (ChargingPlan?) -> SolarSection

    @State private var prices: EuropeanSpotPrices?
    @State private var loadedZone: EuropeanSpotZone?
    @State private var loaded = false
    /// Set when the Keychain is waiting for the owner to approve access. That is not a missing
    /// token, and each retry can block its thread on the pending prompt, so the card asks once.
    @State private var consentMessage: String?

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
                    let recommendation = plan(using: prices, now: now)
                    if let plan = recommendation {
                        KVRow(L10n.text("Cost"), Format.currency(plan.energyKwh * plan.averagePrice, symbol: plan.currency))
                        let times = plan.chargingWindows.map {
                            "\(Format.shortTime(date: $0.start, timeZone: zone.calendar.timeZone))–\(Format.shortTime(date: $0.end, timeZone: zone.calendar.timeZone))"
                        }.joined(separator: ", ")
                        let day = plan.start.formatted(Date.FormatStyle(date: .abbreviated, time: .omitted, timeZone: zone.calendar.timeZone).locale(L10n.displayLocale))
                        KVRow(day, times)
                        KVRow(L10n.text("Price per kWh"), Format.currency(plan.averagePrice, symbol: plan.currency, decimals: 3))
                    }
                    if let current = ChargingPlanner.currentPrice(prices: prices.points, at: now) {
                        KVRow(L10n.text("Current price"), L10n.format("%@/kWh",
                              Format.currency(current, symbol: prices.currency, decimals: 3)))
                    }
                    if let first = prices.points.first {
                        let step = first.endDate.timeIntervalSince(first.startDate)
                        PriceCurveView(points: prices.points, plan: recommendation, currencySymbol: prices.currency,
                                       granularity: step, caption: step == 900 ? L10n.text("15-minute price") : L10n.text("Hourly price"),
                                       now: now, calendar: zone.calendar)
                    }
                } else if loaded {
                    Text(L10n.text("Prices unavailable right now")).hisCaptionLeading()
                } else {
                    ProgressView().controlSize(.small)
                }
                solarSection(loadedZone == zone ? prices.flatMap { plan(using: $0, now: Date()) } : nil)
                if let scenarioDeparture {
                    DepartureScenarioView(state: state, departure: scenarioDeparture,
                                          prices: loadedZone == zone ? prices?.points ?? [] : [],
                                          currency: prices?.currency ?? preferences.currencySymbol, solar: solar)
                }
                Text(L10n.text("Spot prices exclude taxes and grid fees")).hisCaptionLeading()
                Link(L10n.format("ENTSO-E Transparency Platform · %@", zone.rawValue), destination: EuropeanSpotAccess.platform)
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
                token = try await EuropeanSpotAccess.readToken(keychain)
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

    private func plan(using prices: EuropeanSpotPrices, now: Date) -> ChargingPlan? {
        let available = prices.points.filter { $0.endDate > now }
        guard let first = available.first, first.startDate <= now else { return nil }
        guard zip(available, available.dropFirst()).allSatisfy({ pair in pair.0.endDate == pair.1.startDate }) else { return nil }
        let capacity = state.configuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: state.identity.vin)).kwh
        return ChargingPlanner.smartPlan(
            prices: available, now: now,
            energyKwh: ChargingPlannerSupport.neededEnergyKwh(
                batteryPercentage: state.energy.batteryPercentage, targetPercentage: state.energy.targetPercentage,
                usableCapacityKwh: capacity
            ),
            minimumEnergyKwh: preferences.plannerMinimumEnergyKwh(for: state, capacityKwh: capacity),
            chargerPowerKw: ChargingPlannerSupport.powerKw(liveWatts: state.energy.powerWatts,
                                                           isCharging: state.isCharging,
                                                           configuredKw: preferences.electricityChargerPowerKw),
            rules: preferences.chargingPlanRules(now: now),
            granularity: first.endDate.timeIntervalSince(first.startDate),
            currency: prices.currency
        )?.plan
    }
}

private enum EuropeanSpotAccess {
    static let platform = URL(string: "https://transparency.entsoe.eu/")!

    /// Keychain reads are synchronous and can block while macOS shows an Access Control prompt.
    /// A nonisolated `async` function runs on the concurrent executor, so the prompt waits on a
    /// pool thread instead of the main actor, and cancellation still propagates.
    nonisolated static func readToken(_ keychain: KeychainStore) async throws -> String? {
        try keychain.readENTSOEToken()
    }
}
