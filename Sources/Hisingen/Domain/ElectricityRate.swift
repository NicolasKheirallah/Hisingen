import Foundation
@testable import HisingenSupport

/// Where the user buys electricity. Market-linked pricing (spot zones, retailers, the charging
/// planner) is built for the Swedish market, so it is offered only for Sweden; every other
/// country gets the typed-in rate.
enum MarketCountry: String, CaseIterable, Codable, Sendable, Identifiable {
    case sweden
    case other

    var id: String { rawValue }

    var title: String {
        switch self {
        case .sweden: return L10n.text("Sweden")
        case .other: return L10n.text("Other country")
        }
    }

    var offersMarketPricing: Bool { self == .sweden }
}

/// How the electricity rate behind every charge-cost figure is chosen.
enum ElectricityRateMode: String, CaseIterable, Codable, Sendable, Identifiable {
    /// One price per kWh the user types in (plus the optional night tariff).
    case fixed
    /// Hourly or quarterly spot price for the user's zone, plus their provider's markup.
    case automatic

    var id: String { rawValue }

    var title: String {
        switch self {
        case .fixed: return L10n.text("Fixed rate")
        case .automatic: return L10n.text("Automatic")
        }
    }
}

/// Swedish electricity retailers (elhandlare) a household might buy spot-price power from.
/// The provider names the contract in the UI; it carries no price. Markups (påslag) are
/// per contract and change often, so the app asks for the user's own figure instead of
/// shipping numbers that would go stale or be wrong for their agreement.
enum ElectricityProvider: String, CaseIterable, Codable, Sendable, Identifiable {
    case vattenfall
    case fortum
    case eon
    case tibber
    case bixia
    case greenely
    case goteborgEnergi
    case skelleftea
    case telge
    case jamtkraft
    case other

    var id: String { rawValue }

    /// Brand names are not translated; only the catch-all is.
    var title: String {
        switch self {
        case .vattenfall: return "Vattenfall"
        case .fortum: return "Fortum"
        case .eon: return "E.ON"
        case .tibber: return "Tibber"
        case .bixia: return "Bixia"
        case .greenely: return "Greenely"
        case .goteborgEnergi: return "Göteborg Energi"
        case .skelleftea: return "Skellefteå Kraft"
        case .telge: return "Telge Energi"
        case .jamtkraft: return "Jämtkraft"
        case .other: return L10n.text("Other provider")
        }
    }
}

/// How an automatic contract settles the spot price. Since 2025-10-01 the market publishes
/// 15-minute prices; a "timpris" contract bills the average of the four quarters in each hour,
/// a "kvartspris" contract bills each quarter as published.
enum ElectricityPriceContract: String, CaseIterable, Codable, Sendable, Identifiable {
    case quarterHour
    case hourly

    var id: String { rawValue }

    var title: String {
        switch self {
        case .quarterHour: return L10n.text("15-minute price")
        case .hourly: return L10n.text("Hourly price")
        }
    }

    /// The price series as this contract bills it. Quarter-hour keeps the published
    /// intervals. Hourly folds sub-hour slots into time-weighted hour averages; an hour the
    /// series only partly covers keeps its original slots rather than inventing an average.
    func settle(_ points: [ElectricityPricePoint], calendar: Calendar = MarketCalendar.stockholm) -> [ElectricityPricePoint] {
        guard self == .hourly else { return points }
        var buckets: [Date: [ElectricityPricePoint]] = [:]
        var passthrough: [ElectricityPricePoint] = []
        for point in points {
            let length = point.endDate.timeIntervalSince(point.startDate)
            guard length > 0, length < 3_600,
                  let hour = calendar.dateInterval(of: .hour, for: point.startDate),
                  point.endDate <= hour.end else {
                passthrough.append(point)
                continue
            }
            buckets[hour.start, default: []].append(point)
        }
        var settled = passthrough
        for (hourStart, slots) in buckets {
            let seconds = slots.reduce(0.0) { $0 + $1.endDate.timeIntervalSince($1.startDate) }
            guard seconds >= 3_600 - 1 else {
                settled += slots
                continue
            }
            let weighted = slots.reduce(0.0) { $0 + $1.sekPerKwh * $1.endDate.timeIntervalSince($1.startDate) }
            settled.append(ElectricityPricePoint(
                startDate: hourStart, endDate: hourStart.addingTimeInterval(3_600), sekPerKwh: weighted / seconds
            ))
        }
        return settled.sorted { $0.startDate < $1.startDate }
    }
}

/// How the charging planner reads a price. It is derived from the two settings Settings → Electricity
/// already holds, the rate mode and the contract, so the planner has no choice of its own to make.
enum PlannerPriceBasis: Sendable, Equatable {
    case quarterHour
    case hourly
    case fixed

    /// The shortest window the planner may propose, and the width of one bar in its chart. A
    /// 15-minute price can be used in quarter-hour lengths; an hourly price, and a flat rate, in
    /// whole hours.
    var granularity: TimeInterval {
        switch self {
        case .quarterHour: return 900
        case .hourly, .fixed: return 3_600
        }
    }

    /// What the planner's chart calls the resolution it is drawing.
    var chartCaption: String {
        switch self {
        case .quarterHour: return ElectricityPriceContract.quarterHour.title
        case .hourly: return ElectricityPriceContract.hourly.title
        case .fixed: return L10n.text("Fixed rate")
        }
    }

    init(mode: ElectricityRateMode, contract: ElectricityPriceContract) {
        if mode == .fixed {
            self = .fixed
        } else {
            self = contract == .quarterHour ? .quarterHour : .hourly
        }
    }
}

/// Everything needed to turn a stored spot cost into the figure on the user's bill. The
/// conversion is affine in the spot price, so history stores the raw market cost once and
/// every display re-derives the billed cost: changing the markup re-prices past sessions.
///
/// Retail price per kWh = (spot + markup + other charges) × VAT. Spot prices from
/// elprisetjustnu.se exclude VAT, energy tax and grid fees; the user supplies the markup
/// and whatever tax and grid fees they want counted, in öre/kWh as written on an invoice.
struct ElectricityRatePolicy: Equatable, Sendable {
    /// Swedish VAT on electricity, applied to the whole retail price including tax and grid fee.
    static let vatMultiplier = 1.25

    var mode: ElectricityRateMode
    var provider: ElectricityProvider
    var contract: ElectricityPriceContract
    var markupOrePerKwh: Double
    var otherChargesOrePerKwh: Double
    var includesVAT: Bool

    static let fixed = ElectricityRatePolicy(
        mode: .fixed, provider: .other, contract: .quarterHour, markupOrePerKwh: 0, otherChargesOrePerKwh: 0, includesVAT: true
    )

    var isAutomatic: Bool { mode == .automatic }

    /// Per-kWh amount added to the spot price, in SEK, before VAT.
    private var addersSek: Double { (markupOrePerKwh + otherChargesOrePerKwh) / 100 }
    private var vat: Double { includesVAT ? Self.vatMultiplier : 1 }

    /// SEK/kWh the user pays for energy drawn at a given spot price.
    func retailPrice(spotSekPerKwh: Double) -> Double {
        (spotSekPerKwh + addersSek) * vat
    }

    func retailPrice(for spot: ElectricityPricePoint, gridTariff: GridTariff) -> Double {
        retailPrice(spotSekPerKwh: spot.sekPerKwh)
            + gridTariff.averageFeePerKwh(from: spot.startDate, to: spot.endDate)
    }

    /// SEK for a session whose energy cost `spotCost` at raw spot prices.
    func retailCost(spotCost: Double, energyKwh: Double) -> Double {
        (spotCost + energyKwh * addersSek) * vat
    }

    /// What automatic figures are built from, for tooltips. Empty in fixed mode, which has no basis to name.
    var basisDescription: String {
        guard isAutomatic else { return "" }
        return L10n.format("spot price plus %@ markup", provider.title)
    }
}

/// The cost a session resolves to before any fallback is applied. Automatic mode prices from the
/// market cost when the session has one. Otherwise the stored cost wins, then the session's own
/// tariff. `nil` means the session has no price of its own.
private func ownSessionCost(
    policy: ElectricityRatePolicy,
    place: ChargingSessionPlace,
    isManuallyEdited: Bool,
    spotCost: Double?,
    energyKwh: Double,
    storedCost: Double?,
    tariffPricePerKwh: Double?
) -> Double? {
    if place == .home, !isManuallyEdited, policy.isAutomatic, let spotCost {
        return policy.retailCost(spotCost: spotCost, energyKwh: energyKwh)
    }
    if let storedCost { return storedCost }
    return tariffPricePerKwh.map { $0 * energyKwh }
}

struct ResolvedChargingCost: Equatable, Sendable {
    let amount: Double
    let currency: String?
    var usedFallback = false
}

/// One identity for a session's money, so a stored cost and the price series it is compared with
/// agree. Price sources report ISO codes while the rest of the app shows symbols
/// (`preferences.currencySymbol`). This is the only place that mapping lives.
func chargingCurrency(_ currency: String?) -> String? {
    guard let cleaned = currency?.trimmingCharacters(in: .whitespacesAndNewlines),
          !cleaned.isEmpty else { return nil }
    switch cleaned.uppercased() {
    case "SEK": return "kr"
    case "NOK": return "NOK"
    case "DKK": return "DKK"
    case "EUR": return "€"
    case "GBP": return "£"
    default: return cleaned
    }
}

/// Whether a session's cost and its price series can be compared. A Norwegian or Danish reader's
/// sessions carry the bare `kr` from Settings while Tibber reports `NOK` or `DKK` for the same home.
func isSameSessionCurrency(session: String?, series: String?) -> Bool {
    guard let session = chargingCurrency(session), let series = chargingCurrency(series) else { return false }
    return session == series || (session.lowercased() == "kr" && ["NOK", "DKK"].contains(series))
}

extension HistoricalChargingSession {
    var manualCost: Double? {
        guard costManuallyEdited else { return nil }
        return estimatedCost ?? tariffPricePerKwh.map { $0 * energyDeliveredKwh }
    }

    /// The session's cost under the active policy. Automatic mode prices from the stored
    /// market cost for home sessions unless manually overridden; a session the spot series never
    /// covered keeps the fixed-rate figure, which `usedFallback` reports so totals can say how
    /// many sessions were not market-priced.
    func resolvedCost(policy: ElectricityRatePolicy, fallbackPricePerKwh: Double) -> (amount: Double, usedFallback: Bool) {
        let resolved = resolvedCostAndCurrency(
            policy: policy, fallbackPricePerKwh: fallbackPricePerKwh, fallbackCurrency: nil)
        return (resolved.amount, resolved.usedFallback)
    }

    func recordedCostAndCurrency(policy: ElectricityRatePolicy, fallbackCurrency: String?) -> ResolvedChargingCost? {
        let ownCurrency = chargingCurrency(currencySymbol) ?? chargingCurrency(fallbackCurrency)
        if let manual = manualCost {
            return ResolvedChargingCost(amount: manual, currency: ownCurrency)
        }
        if let receiptCost { return ResolvedChargingCost(amount: receiptCost, currency: chargingCurrency(receiptCurrency)) }
        // The charger's metered cost is the wall-side figure the bill sees, so it outranks every
        // battery-side estimate unless the user explicitly overrode the session cost.
        if let measured = wallbox?.cost {
            return ResolvedChargingCost(amount: measured, currency: chargingCurrency(wallbox?.currency))
        }
        if wallbox != nil, energyDeliveredKwh <= 0 { return nil }
        if let contractCost { return ResolvedChargingCost(amount: contractCost, currency: chargingCurrency(contractCurrency)) }
        if let own = ownSessionCost(policy: policy, place: place, isManuallyEdited: costManuallyEdited,
                                    spotCost: spotEstimatedCost, energyKwh: energyDeliveredKwh,
                                    storedCost: estimatedCost, tariffPricePerKwh: tariffPricePerKwh) {
            return ResolvedChargingCost(amount: own, currency: ownCurrency)
        }
        return nil
    }

    func resolvedCostAndCurrency(policy: ElectricityRatePolicy, fallbackPricePerKwh: Double,
                                 fallbackCurrency: String?) -> ResolvedChargingCost {
        if let recorded = recordedCostAndCurrency(policy: policy, fallbackCurrency: fallbackCurrency) {
            return recorded
        }
        let amount = wallbox != nil && energyDeliveredKwh <= 0 ? 0 : fallbackPricePerKwh * energyDeliveredKwh
        return ResolvedChargingCost(amount: amount, currency: chargingCurrency(fallbackCurrency), usedFallback: true)
    }
}

extension ChargingSession {
    var manualCost: Double? {
        guard costManuallyEdited else { return nil }
        return cost ?? tariffPricePerKwh.map { $0 * kwhDelivered }
    }

    /// Same contract as `HistoricalChargingSession.resolvedCost`, for the in-memory session
    /// the charging card and CSV export read. Returns nil only when no price is known at all.
    func resolvedCost(policy: ElectricityRatePolicy, fallbackPricePerKwh: Double?) -> Double? {
        resolvedCostAndCurrency(policy: policy, fallbackPricePerKwh: fallbackPricePerKwh, fallbackCurrency: nil)?.amount
    }

    func resolvedCostAndCurrency(policy: ElectricityRatePolicy, fallbackPricePerKwh: Double?,
                                 fallbackCurrency: String?) -> ResolvedChargingCost? {
        let ownCurrency = chargingCurrency(currencySymbol) ?? chargingCurrency(fallbackCurrency)
        if let manual = manualCost { return ResolvedChargingCost(amount: manual, currency: ownCurrency) }
        if let receiptCost { return ResolvedChargingCost(amount: receiptCost, currency: chargingCurrency(receiptCurrency)) }
        if let measured = wallbox?.cost {
            return ResolvedChargingCost(amount: measured, currency: chargingCurrency(wallbox?.currency))
        }
        // Charger-only session whose cost could not be completed: no price rather than a zero.
        if wallbox != nil, !hasBatteryReading { return nil }
        if let contractCost { return ResolvedChargingCost(amount: contractCost, currency: chargingCurrency(contractCurrency)) }
        if let own = ownSessionCost(policy: policy, place: place, isManuallyEdited: costManuallyEdited,
                                    spotCost: spotCost, energyKwh: kwhDelivered,
                                    storedCost: cost, tariffPricePerKwh: tariffPricePerKwh) {
            return ResolvedChargingCost(amount: own, currency: ownCurrency)
        }
        return fallbackPricePerKwh.map {
            ResolvedChargingCost(amount: $0 * kwhDelivered, currency: chargingCurrency(fallbackCurrency), usedFallback: true)
        }
    }
}

extension ElectricityPriceContract {
    /// The same folding for an all-in series such as Tibber's: hourly contracts bill the hour's
    /// time-weighted average, quarter-hour contracts keep the slots as published.
    func settle(_ points: [HomePricePoint], calendar: Calendar = MarketCalendar.stockholm) -> [HomePricePoint] {
        guard self == .hourly else { return points }
        let folded = settle(points.map { ElectricityPricePoint(startDate: $0.start, endDate: $0.end, sekPerKwh: $0.pricePerKwh) },
                            calendar: calendar)
        return folded.map { slot in
            var settled = HomePricePoint(start: slot.startDate, end: slot.endDate, pricePerKwh: slot.sekPerKwh)
            // Averaged only when every quarter inside carries it; otherwise the tariff stands in.
            let inside = points.filter { $0.start >= slot.startDate && $0.end <= slot.endDate }
            let seconds = inside.reduce(0.0) { $0 + $1.end.timeIntervalSince($1.start) }
            if seconds > 0, inside.allSatisfy({ $0.gridPerKwh != nil }) {
                settled.gridPerKwh = inside.reduce(0.0) { $0 + ($1.gridPerKwh ?? 0) * $1.end.timeIntervalSince($1.start) } / seconds
            }
            return settled
        }
    }
}
