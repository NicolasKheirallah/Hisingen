import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Where a price series came from. The two are not the same quantity: a Tibber price is the
/// all-in price per kWh (energy, taxes, Tibber's markup), a market price is the bare spot price
/// that the rate policy still has to add markup and VAT to.
enum PlannerPriceOrigin: Equatable, Sendable {
    case tibber
    case elpriser
    case entsoe
}

/// A price series with the origin that decides how it is read.
struct PlannerPrices: Equatable, Sendable {
    var points: [ElectricityPricePoint]
    var origin: PlannerPriceOrigin
    var fetchedAt: Date?
    /// A Tibber token is saved, whether or not Tibber answered this time. With `origin == .elpriser`
    /// it means the market series is standing in for a provider that failed.
    var tibberConnected: Bool
    /// Why Tibber is not the source, in words for the reader, when it is connected and not.
    var tibberProblem: String?
    /// The reader's network fee is inside these prices.
    var includesNetworkFee: Bool = false
    /// Active grid tariff applied to market prices (kept separate from retail markup/VAT).
    var gridTariff: GridTariff = .none
    /// Untransformed market points before retail pricing or grid fees were applied.
    var rawMarketPoints: [ElectricityPricePoint]? = nil
    /// ISO currency code advertised by the price source (e.g. "SEK", "NOK", "EUR").
    var currency: String? = nil
    /// IANA time zone identifier of the price source (e.g. "Europe/Stockholm", "Europe/Oslo").
    var timeZoneIdentifier: String? = nil

    var isAllIn: Bool { origin == .tibber }

    var calendar: Calendar { plannerCalendar(timeZoneIdentifier: timeZoneIdentifier) }

    func currencySymbol(fallback: String) -> String {
        chargingCurrency(currency) ?? fallback
    }

    /// Tibber's level for the slot that covers `date`. `nil` for market prices and for a slot Tibber did not rate.
    func level(at date: Date) -> TibberPriceLevel? {
        guard origin == .tibber else { return nil }
        return points.first { $0.startDate <= date && date < $0.endDate }?.level
    }

    /// The level most of a window sits at: the average of its slots' positions on the five-step
    /// scale, rounded. `nil` unless every slot in the window carries a level.
    func level(from start: Date, to end: Date) -> TibberPriceLevel? {
        guard origin == .tibber, end > start else { return nil }
        let slots = points.filter { $0.startDate < end && $0.endDate > start }
        let ranks = slots.compactMap { $0.level?.rank }
        guard !slots.isEmpty, ranks.count == slots.count else { return nil }
        return TibberPriceLevel(rank: Int((Double(ranks.reduce(0, +)) / Double(ranks.count)).rounded()))
    }

    var isFallback: Bool { tibberConnected && origin == .elpriser }

    /// What a kWh costs the user right now. An all-in price is used as it is, because the rate
    /// policy's markup and VAT are already inside it; a market price gets the policy applied and
    /// any configured grid transfer fee added once without double-applying VAT.
    func currentRate(policy: ElectricityRatePolicy, at date: Date) -> Double? {
        currentBreakdown(policy: policy, tibberGridTariff: .none, at: date)?.total
    }

    /// ``currentRate(policy:at:)`` with its parts. `tibberGridTariff` is the reader's tariff, used to
    /// name the grid fee inside an all-in series that already carries it.
    func currentBreakdown(policy: ElectricityRatePolicy, tibberGridTariff: GridTariff, at date: Date) -> PricePerKwhBreakdown? {
        let basePoints = isAllIn ? points : (rawMarketPoints ?? points)
        let settled = policy.contract.settle(basePoints, calendar: calendar)
        guard let slot = settled.first(where: { $0.startDate <= date && date < $0.endDate }) else {
            return nil
        }
        if isAllIn {
            return .supplier(slot: slot, includedGridTariff: includesNetworkFee && tibberGridTariff.hasFee ? tibberGridTariff : nil)
        }
        return .market(spot: slot, policy: policy, gridTariff: gridTariff)
    }
}

extension PlannerPrices {
    /// The currency of ``readerPrice(policy:at:)``. Elpriser's prices are Swedish kronor.
    var readerCurrency: String { currency?.uppercased() ?? "SEK" }

    /// The reader's price at `date`. ENTSO-E prices are used as published, because the rate policy's
    /// charges are in kronor.
    func readerPrice(policy: ElectricityRatePolicy, at date: Date) -> Double? {
        if origin == .entsoe { return ChargingPlanner.currentPrice(prices: points, at: date) }
        return currentBreakdown(policy: policy, tibberGridTariff: .none, at: date)?.total
    }
}

private func plannerCalendar(timeZoneIdentifier: String?) -> Calendar {
    var calendar = ElectricityPriceService.stockholmCalendar
    if let timeZoneIdentifier, let timeZone = TimeZone(identifier: timeZoneIdentifier) {
        calendar.timeZone = timeZone
    }
    return calendar
}

/// The price series the charging planner and the cost estimates read: the connected provider
/// (Tibber) first, Elpriser (elprisetjustnu.se) when no provider is connected or it cannot answer.
///
/// Tibber is rate-limited and its prices change once a day, so one fetch covers today and
/// tomorrow and is reused until the cache stops reaching the day it should. A failed or incomplete
/// fetch is retried at most every `retryInterval`, and the series that served the last good answer
/// keeps serving while it still reaches an hour ahead.
actor PlannerPriceProvider: ChargingPlannerPriceSource {
    static let shared = PlannerPriceProvider()

    typealias TibberFetch = @Sendable (Date, Date) async throws -> [HomePricePoint]

    /// A connected Tibber home. `homeID` tells the provider when the reader switched homes or
    /// accounts, so a cache from the old one is never read as the new one.
    struct TibberSource: Sendable {
        var homeID: String
        /// The reader's network fee, which Tibber's price leaves out, in kronor per kWh.
        var networkFeeSekPerKwh: Double = 0
        /// The grid tariff, which wins over `networkFeeSekPerKwh` when set: the fee then follows the clock.
        var gridTariff: GridTariff?
        var currency: String? = nil
        var timeZoneIdentifier: String? = nil
        var fetch: TibberFetch

        var tariff: GridTariff { gridTariff ?? .flat(orePerKwh: max(0, networkFeeSekPerKwh) * 100) }
    }

    static let retryInterval: TimeInterval = 15 * 60
    /// A series that does not reach this far ahead cannot hold even the shortest (one hour) plan.
    static let minimumUsableHorizon: TimeInterval = 3_600

    private let spot: any ChargingPlannerPriceSource
    private let now: @Sendable () -> Date
    private let logger = AppLog.logger("elpriser")

    struct EuropeanSource: Sendable {
        let zone: EuropeanSpotZone
        let fetch: @Sendable () async -> EuropeanSpotPrices?
    }

    private let europeanSource = OSAllocatedUnfairLock<@Sendable () async -> EuropeanSource?>(initialState: { nil })

    nonisolated func setEuropeanSource(_ source: @escaping @Sendable () async -> EuropeanSource?) {
        europeanSource.withLock { $0 = source }
    }

    private let tibberSource = OSAllocatedUnfairLock<@Sendable () async -> TibberSource?>(initialState: { nil })
    private let marketPricingSource = OSAllocatedUnfairLock<@Sendable () async -> MarketPricing?>(initialState: { nil })
    private var cachedHomeID: String?
    private var tibberGeneration = 0
    private var tibberCache: [ElectricityPricePoint] = []
    private var tibberFetchedAt: Date?
    private var lastAttempt: Date?
    private var tibberProblem: String?
    private var refreshTask: Task<Void, Never>?
    private var lastResolved: PlannerPrices?

    init(spot: any ChargingPlannerPriceSource = ElectricityPriceService.shared,
         now: @escaping @Sendable () -> Date = { Date() }) {
        self.spot = spot
        self.now = now
    }

    /// The composition root says where the connected provider's prices come from. Evaluated on
    /// every resolve, so connecting or disconnecting Tibber takes effect without a relaunch.
    /// Synchronous, so it is in place before the first planner pass can ask.
    nonisolated func setTibberSource(_ source: @escaping @Sendable () async -> TibberSource?) {
        tibberSource.withLock { $0 = source }
    }

    struct MarketPricing: Sendable {
        let tariff: GridTariff
        let policy: ElectricityRatePolicy
    }

    nonisolated func setMarketPricingSource(_ source: @escaping @Sendable () async -> MarketPricing?) {
        marketPricingSource.withLock { $0 = source }
    }

    // MARK: - Public surface

    func resolve(zone: ElspotZone) async -> PlannerPrices {
        let current = now()
        let european = europeanSource.withLock { $0 }
        if let source = await european() {
            forgetTibber()
            let result = await source.fetch()
            let loaded = await ENTSOEDayAheadClient.shared.fetchedAt(for: source.zone)
            let currentZone = await european()?.zone
            return remember(PlannerPrices(
                points: currentZone == source.zone && !Task.isCancelled ? result?.points ?? [] : [],
                origin: .entsoe, fetchedAt: loaded, tibberConnected: false,
                currency: result?.currency, timeZoneIdentifier: source.zone.calendar.timeZone.identifier
            ))
        }
        let provide = tibberSource.withLock { $0 }
        guard let source = await provide() else {
            forgetTibber()
            return remember(await marketSeries(zone: zone, tibberConnected: false))
        }
        if cachedHomeID != source.homeID {
            forgetTibber()
            cachedHomeID = source.homeID
        }
        let generation = tibberGeneration
        await refreshTibberIfNeeded(source, at: current, generation: generation)
        guard generation == tibberGeneration else {
            return PlannerPrices(points: [], origin: .tibber, fetchedAt: nil, tibberConnected: true)
        }
        let usable = Self.reachesAhead(tibberCache, from: current)
        if usable {
            let tariff = source.tariff
            let points = tibberCache.map { slot -> ElectricityPricePoint in
                guard slot.gridSekPerKwh != nil || tariff.hasFee else { return slot }
                var priced = slot
                priced.sekPerKwh += slot.gridSekPerKwh ?? tariff.averageFeePerKwh(from: slot.startDate, to: slot.endDate)
                return priced
            }
            return remember(PlannerPrices(points: points, origin: .tibber, fetchedAt: tibberFetchedAt,
                                          tibberConnected: true, tibberProblem: nil,
                                          includesNetworkFee: tariff.hasFee || points.contains { $0.gridSekPerKwh != nil },
                                          gridTariff: tariff,
                                          rawMarketPoints: nil,
                                          currency: source.currency,
                                          timeZoneIdentifier: source.timeZoneIdentifier))
        }
        let reason = tibberProblem ?? L10n.text("Tibber has no prices for the coming hours yet.")
        if let currency = source.currency, currency.uppercased() != "SEK" {
            // Elpriser's Swedish prices cannot stand in for this home's tariff.
            return remember(PlannerPrices(
                points: [], origin: .tibber, fetchedAt: nil, tibberConnected: true,
                tibberProblem: reason, currency: currency, timeZoneIdentifier: source.timeZoneIdentifier
            ))
        }
        return remember(await marketSeries(zone: zone, tibberConnected: true, problem: reason))
    }

    func prices(for zone: ElspotZone) async -> [ElectricityPricePoint] {
        await resolve(zone: zone).points
    }

    func fetchedAt(for zone: ElspotZone) async -> Date? {
        if let lastResolved { return lastResolved.fetchedAt }
        return await spot.fetchedAt(for: zone)
    }

    /// The bare market series, whatever the planner is reading. Historic cost backfill stores raw
    /// spot costs and applies the rate policy on display, so an all-in price must never reach it.
    func marketPrices(for zone: ElspotZone) async -> [ElectricityPricePoint] {
        await spot.prices(for: zone)
    }

    // MARK: - Tibber

    static func reachesAhead(_ points: [ElectricityPricePoint], from date: Date) -> Bool {
        guard let horizon = ChargingPlanner.dataHorizonEnd(prices: points) else { return false }
        return horizon >= date.addingTimeInterval(minimumUsableHorizon)
    }

    private func needsRefresh(at date: Date, calendar: Calendar) -> Bool {
        let complete = ElectricityPriceService.isCacheFresh(
            ElectricityPriceService.CachedPrices(zone: .se3, points: tibberCache, fetchedAt: tibberFetchedAt ?? date),
            after: date, calendar: calendar)
        guard !complete else { return false }
        guard let lastAttempt else { return true }
        return date.timeIntervalSince(lastAttempt) >= Self.retryInterval
    }

    private func refreshTibberIfNeeded(_ source: TibberSource, at date: Date, generation: Int) async {
        if let refreshTask {
            await refreshTask.value
            return
        }
        let calendar = plannerCalendar(timeZoneIdentifier: source.timeZoneIdentifier)
        guard needsRefresh(at: date, calendar: calendar) else { return }
        let task = Task { [self] in await fetchTibber(source, at: date, calendar: calendar, generation: generation) }
        refreshTask = task
        await task.value
        if generation == tibberGeneration { refreshTask = nil }
    }

    private func fetchTibber(_ source: TibberSource, at date: Date, calendar: Calendar, generation: Int) async {
        guard generation == tibberGeneration else { return }
        lastAttempt = date
        let start = calendar.startOfDay(for: date)
        let end = calendar.date(byAdding: .day, value: 2, to: start) ?? date.addingTimeInterval(2 * 86_400)
        do {
            let fetched = try await source.fetch(start, end)
            guard generation == tibberGeneration else { return }
            let points = fetched
                .filter { $0.pricePerKwh.isFinite && $0.end > $0.start }
                .map { ElectricityPricePoint(startDate: $0.start, endDate: $0.end, sekPerKwh: $0.pricePerKwh, level: $0.level,
                                             gridSekPerKwh: $0.gridPerKwh) }
                .sorted { $0.startDate < $1.startDate }
            guard !points.isEmpty else {
                logger.notice("Tibber returned no prices; the market series stands in")
                tibberProblem = L10n.text("Tibber returned no prices.")
                return
            }
            tibberCache = points
            tibberFetchedAt = date
            tibberProblem = nil
        } catch is CancellationError {
            if generation == tibberGeneration { lastAttempt = nil }
        } catch {
            guard generation == tibberGeneration else { return }
            logger.error("Tibber price fetch failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
            tibberProblem = (error as? DirectChargerError)?.errorDescription ?? error.localizedDescription
        }
    }

    private func forgetTibber() {
        tibberGeneration &+= 1
        refreshTask?.cancel()
        refreshTask = nil
        cachedHomeID = nil
        tibberCache = []
        tibberFetchedAt = nil
        lastAttempt = nil
        tibberProblem = nil
    }

    // MARK: - Market fallback

    private func marketSeries(zone: ElspotZone, tibberConnected: Bool, problem: String? = nil) async -> PlannerPrices {
        await marketSeries(await spot.prices(for: zone), zone: zone, tibberConnected: tibberConnected, problem: problem)
    }

    /// The reader's prices already on this Mac. Never asks a price service.
    func storedPrices(zone: ElspotZone) async -> PlannerPrices {
        if let lastResolved, lastResolved.origin != .elpriser { return lastResolved }
        return await marketSeries(await spot.storedPoints(for: zone), zone: zone, tibberConnected: false)
    }

    private func marketSeries(_ raw: [ElectricityPricePoint], zone: ElspotZone, tibberConnected: Bool,
                              problem: String? = nil) async -> PlannerPrices {
        let pricing = await marketPricingSource.withLock { $0 }()
        let tariff = pricing?.tariff ?? .none
        let points: [ElectricityPricePoint]
        if let policy = pricing?.policy, policy.isAutomatic {
            points = policy.contract.settle(raw).map { slot in
                var point = slot
                point.sekPerKwh = policy.retailPrice(for: slot, gridTariff: tariff)
                return point
            }
        } else {
            points = raw
        }
        return PlannerPrices(
            points: points,
            origin: .elpriser,
            fetchedAt: await spot.fetchedAt(for: zone),
            tibberConnected: tibberConnected,
            tibberProblem: problem,
            includesNetworkFee: pricing?.policy.isAutomatic == true && tariff.hasFee,
            gridTariff: tariff,
            rawMarketPoints: pricing?.policy.isAutomatic == true ? raw : nil,
            currency: "SEK",
            timeZoneIdentifier: ElectricityPriceService.stockholmCalendar.timeZone.identifier
        )
    }

    private func remember(_ prices: PlannerPrices) -> PlannerPrices {
        lastResolved = prices
        return prices
    }
}
