import Foundation
@testable import HisingenSupport

/// Home electricity terms from one local day onwards. The term in force at an instant is the latest
/// one that has started by then, so a session over a change is priced in two parts.
struct DatedElectricityContract: Codable, Equatable, Identifiable, Sendable {
    enum Kind: String, Codable, CaseIterable, Sendable {
        case fixed, market
    }

    var id = UUID().uuidString
    var effectiveFrom: Date
    var kind: Kind
    var currency: String
    var pricePerKwh: Double = 0
    var nightPricePerKwh: Double?
    var nightStartHour = 22
    var nightEndHour = 6
    var markupOrePerKwh: Double = 0
    var otherChargesOrePerKwh: Double = 0
    var includesVAT = true
    /// Nil for the home contract. Otherwise a public network's price plan, which applies to public
    /// sessions whose location name contains this.
    var network: String?
    /// A network subscription's fee per month, and the price per kWh without it.
    var monthlyFee: Double?
    var standardPricePerKwh: Double?

    /// The terms that belong to one session: home contracts at home, one network's plans away from
    /// it. The longest matching name wins, so "Ionity Passport" is not priced as "Ionity".
    static func applicable(
        place: ChargingSessionPlace, locationName: String?, among contracts: [DatedElectricityContract]
    ) -> [DatedElectricityContract] {
        guard place == .publicCharging else { return contracts.filter { $0.network == nil } }
        let name = locationName ?? ""
        let matching = contracts.compactMap(\.network)
            .filter { !$0.isEmpty && name.localizedCaseInsensitiveContains($0) }
        guard let network = matching.max(by: { $0.count < $1.count }) else { return [] }
        return contracts.filter { $0.network?.caseInsensitiveCompare(network) == .orderedSame }
    }

    func isNight(_ date: Date, calendar: Calendar) -> Bool {
        guard nightPricePerKwh != nil, nightStartHour != nightEndHour else { return false }
        let hour = calendar.component(.hour, from: date)
        return nightStartHour < nightEndHour
            ? hour >= nightStartHour && hour < nightEndHour
            : hour >= nightStartHour || hour < nightEndHour
    }

    static func inForce(at date: Date, among contracts: [DatedElectricityContract]) -> DatedElectricityContract? {
        contracts.filter { $0.effectiveFrom <= date }.max { $0.effectiveFrom < $1.effectiveFrom }
    }
}

enum ContractPricing {
    enum Outcome: Equatable, Sendable {
        case priced(amount: Double, currency: String)
        /// No term covers the whole session, so the stored figure stands.
        case notCovered
        /// A market term needs the session's spot cost and none has been read for it.
        case noMarketPrice
        case mixedCurrency
    }

    /// What one term, at day or night rate, contributed to a session.
    struct Part: Equatable, Sendable {
        let from: Date
        let energyKwh: Double
        let amount: Double
    }

    private struct Slice {
        let at: Date
        let weight: Double
    }

    /// The session's energy is spread over the recorded power readings, or evenly over time when
    /// there are none, and each part is priced under the term in force then.
    static func price(
        startedAt: Date, endedAt: Date, energyKwh: Double, spotCost: Double?,
        samples: [HistoricalChargingSample], contracts: [DatedElectricityContract], calendar: Calendar = .current
    ) -> Outcome {
        var unused: [Part] = []
        return price(startedAt: startedAt, endedAt: endedAt, energyKwh: energyKwh, spotCost: spotCost,
                     samples: samples, contracts: contracts, calendar: calendar, parts: &unused)
    }

    /// The same figure, also split by term and by day or night rate, in the order they applied.
    static func price(
        startedAt: Date, endedAt: Date, energyKwh: Double, spotCost: Double?,
        samples: [HistoricalChargingSample], contracts: [DatedElectricityContract], calendar: Calendar = .current,
        parts: inout [Part]
    ) -> Outcome {
        parts = []
        guard energyKwh > 0, endedAt > startedAt,
              DatedElectricityContract.inForce(at: startedAt, among: contracts) != nil else { return .notCovered }
        let slices = slices(startedAt: startedAt, endedAt: endedAt, samples: samples,
                            contracts: contracts, calendar: calendar)
        let total = slices.reduce(0) { $0 + $1.weight }
        guard total > 0 else { return .notCovered }
        var amount = 0.0
        var grouped: [String: Part] = [:]
        var currencies: Set<String> = []
        for slice in slices where slice.weight > 0 {
            guard let term = DatedElectricityContract.inForce(at: slice.at, among: contracts),
                  let currency = chargingCurrency(term.currency) else { return .notCovered }
            currencies.insert(currency)
            let share = slice.weight / total
            let before = amount
            var night = false
            switch term.kind {
            case .fixed:
                night = term.isNight(slice.at, calendar: calendar)
                let price = night
                    ? term.nightPricePerKwh ?? term.pricePerKwh : term.pricePerKwh
                amount += price * energyKwh * share
            case .market:
                guard let spotCost else { return .noMarketPrice }
                let adders = (term.markupOrePerKwh + term.otherChargesOrePerKwh) / 100
                let vat = term.includesVAT ? ElectricityRatePolicy.vatMultiplier : 1
                amount += (spotCost + energyKwh * adders) * vat * share
            }
            let key = "\(term.id)/\(night)"
            let earlier = grouped[key]
            grouped[key] = Part(from: min(earlier?.from ?? slice.at, slice.at),
                                energyKwh: (earlier?.energyKwh ?? 0) + energyKwh * share,
                                amount: (earlier?.amount ?? 0) + amount - before)
        }
        guard currencies.count == 1, let currency = currencies.first else { return .mixedCurrency }
        parts = grouped.values.sorted { $0.from < $1.from }
        return .priced(amount: amount, currency: currency)
    }

    /// Pieces that each lie on one side of every term change and every night boundary, weighted by
    /// the energy (or, without readings, the time) they cover.
    private static func slices(
        startedAt: Date, endedAt: Date, samples: [HistoricalChargingSample],
        contracts: [DatedElectricityContract], calendar: Calendar
    ) -> [Slice] {
        var boundaries = contracts.map(\.effectiveFrom)
        var hour = calendar.dateInterval(of: .hour, for: startedAt)?.end
        while let next = hour, next < endedAt {
            boundaries.append(next)
            hour = calendar.date(byAdding: .hour, value: 1, to: next)
        }
        boundaries = boundaries.filter { $0 > startedAt && $0 < endedAt }.sorted()

        func pieces(from: Date, to: Date, weight: (Date, Date) -> Double) -> [Slice] {
            var edges = [from] + boundaries.filter { $0 > from && $0 < to }
            edges.append(to)
            return zip(edges, edges.dropFirst()).map {
                Slice(at: $0.addingTimeInterval($1.timeIntervalSince($0) / 2), weight: weight($0, $1))
            }
        }

        let ordered = samples.sorted { $0.timestamp < $1.timestamp }
        let powered = zip(ordered, ordered.dropFirst()).flatMap { first, second -> [Slice] in
            let length = second.timestamp.timeIntervalSince(first.timestamp)
            guard length > 0, length <= HistoryInsights.chargingCurveGapThreshold,
                  let p0 = first.powerKw, let p1 = second.powerKw else { return [] }
            func power(_ date: Date) -> Double {
                max(0, p0 + (p1 - p0) * date.timeIntervalSince(first.timestamp) / length)
            }
            return pieces(from: first.timestamp, to: second.timestamp) {
                (power($0) + power($1)) / 2 * $1.timeIntervalSince($0)
            }
        }
        if powered.contains(where: { $0.weight > 0 }) { return powered }
        return pieces(from: startedAt, to: endedAt) { $1.timeIntervalSince($0) }
    }
}

/// What applying the dated terms would change, shown before anything is written.
struct ContractRepricingPreview: Equatable, Sendable {
    struct Change: Equatable, Sendable, Identifiable {
        let id: String
        let startedAt: Date
        let oldAmount: Double?
        let oldCurrency: String?
        let newAmount: Double?
        let newCurrency: String?
    }

    var changes: [Change] = []
    var unchanged = 0
    /// Sessions whose cost the reader typed or imported from a receipt, or the charger metered.
    var protected = 0
    var noMarketPrice = 0
    var mixedCurrency = 0

    /// Old and new sums of the changing sessions, per currency.
    var totals: [(currency: String, old: Double, new: Double)] {
        var sums: [String: (old: Double, new: Double)] = [:]
        for change in changes {
            if let amount = change.oldAmount, let currency = change.oldCurrency {
                sums[currency, default: (0, 0)].old += amount
            }
            if let amount = change.newAmount, let currency = change.newCurrency {
                sums[currency, default: (0, 0)].new += amount
            }
        }
        return sums.sorted { $0.key < $1.key }.map { ($0.key, $0.value.old, $0.value.new) }
    }

    static func build(
        sessions: [HistoricalChargingSession], contracts: [DatedElectricityContract],
        policy: ElectricityRatePolicy, fallbackCurrency: String?, calendar: Calendar = .current,
        samples: (String) -> [HistoricalChargingSample]
    ) -> ContractRepricingPreview {
        var preview = ContractRepricingPreview()
        for session in sessions {
            guard let endedAt = session.endedAt, session.energyDeliveredKwh > 0 else { continue }
            let terms = DatedElectricityContract.applicable(
                place: session.place, locationName: session.locationName, among: contracts)
            // A session no plan names is none of this preview's business unless it carries a dated price.
            if terms.isEmpty, session.contractCost == nil { continue }
            if session.costManuallyEdited || session.receiptCost != nil || session.wallbox?.cost != nil {
                preview.protected += 1
                continue
            }
            let outcome = ContractPricing.price(
                startedAt: session.startedAt, endedAt: endedAt, energyKwh: session.billedEnergyKwh,
                spotCost: session.billedSpotCost, samples: samples(session.id), contracts: terms, calendar: calendar)
            var new: (Double, String)?
            switch outcome {
            case .priced(let amount, let currency): new = (amount, currency)
            case .noMarketPrice: preview.noMarketPrice += 1
            case .mixedCurrency: preview.mixedCurrency += 1
            case .notCovered: break
            }
            // An unpriceable or uncovered session loses a dated price it no longer qualifies for.
            if new == nil, session.contractCost == nil { continue }
            if let new, let stored = session.contractCost, abs(stored - new.0) < 0.005,
               session.contractCurrency == new.1 {
                preview.unchanged += 1
                continue
            }
            let old = session.recordedCostAndCurrency(policy: policy, fallbackCurrency: fallbackCurrency)
            preview.changes.append(Change(
                id: session.id, startedAt: session.startedAt, oldAmount: old?.amount, oldCurrency: old?.currency,
                newAmount: new?.0, newCurrency: new?.1))
        }
        preview.changes.sort { $0.startedAt > $1.startedAt }
        return preview
    }
}
