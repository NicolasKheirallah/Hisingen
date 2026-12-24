import Foundation
@testable import HisingenSupport

/// The charging a reader claims from an employer for one period. Energy is marked as metered by the
/// charger or estimated from the car, and every total is the sum of the rows as they are printed.
struct ChargingStatement: Equatable, Sendable {
    enum CostBasis: String, Sendable {
        case typed = "entered_by_hand"
        case receipt
        case charger = "charger_metered"
        case contract = "dated_contract"
        case recorded = "recorded_or_market_price"
        case currentPrice = "current_price_estimate"
    }

    struct Row: Equatable, Sendable {
        let sessionID: String
        let startedAt: Date
        let endedAt: Date
        let energyKwh: Double
        let metered: Bool
        /// Nil when the session has no price at all.
        let amount: Double?
        let currency: String?
        let basis: CostBasis?

        var pricePerKwh: Double? { amount.flatMap { energyKwh > 0 ? $0 / energyKwh : nil } }
    }

    struct Total: Equatable, Sendable {
        let currency: String
        let energyKwh: Double
        let amount: Double
    }

    var rows: [Row] = []

    var sessionCount: Int { Set(rows.map(\.sessionID)).count }
    var meteredKwh: Double { rows.filter(\.metered).reduce(0) { $0 + $1.energyKwh } }
    var estimatedKwh: Double { rows.filter { !$0.metered }.reduce(0) { $0 + $1.energyKwh } }
    var unpricedKwh: Double { rows.filter { $0.amount == nil }.reduce(0) { $0 + $1.energyKwh } }

    var totals: [Total] {
        let pricedRows = rows.filter { $0.amount != nil }
        let grouped = Dictionary(grouping: pricedRows) { $0.currency ?? "" }
        var totals: [Total] = []
        for (currency, groupedRows) in grouped {
            let energyKwh = groupedRows.reduce(0.0) { $0 + $1.energyKwh }
            let amount = groupedRows.reduce(0.0) { $0 + ($1.amount ?? 0) }
            totals.append(Total(currency: currency, energyKwh: energyKwh, amount: amount))
        }
        return totals.sorted { $0.currency < $1.currency }
    }

    /// `sessions` are the finished ones the reader chose to claim. A session priced under dated terms
    /// is listed once per rate that applied to it.
    static func build(
        sessions: [HistoricalChargingSession], contracts: [DatedElectricityContract],
        policy: ElectricityRatePolicy, fallbackPricePerKwh: Double, fallbackCurrency: String?,
        calendar: Calendar = .current, samples: (String) -> [HistoricalChargingSample]
    ) -> ChargingStatement {
        var statement = ChargingStatement()
        for session in sessions.sorted(by: { $0.startedAt < $1.startedAt }) {
            guard let endedAt = session.endedAt else { continue }
            let measured = session.wallbox.map(\.energyKwh).flatMap { $0 > 0 ? $0 : nil }
            let energy = measured ?? session.energyDeliveredKwh
            guard energy > 0 else { continue }
            let recorded = session.recordedCostAndCurrency(policy: policy, fallbackCurrency: fallbackCurrency)
            var basis: CostBasis?
            var cost = recorded
            if recorded != nil {
                basis = session.manualCost != nil ? .typed
                    : session.receiptCost != nil ? .receipt
                    : session.wallbox?.cost != nil ? .charger
                    : session.contractCost != nil ? .contract : .recorded
            } else if fallbackPricePerKwh > 0 {
                cost = session.resolvedCostAndCurrency(
                    policy: policy, fallbackPricePerKwh: fallbackPricePerKwh, fallbackCurrency: fallbackCurrency)
                basis = .currentPrice
            }

            func row(_ energy: Double, _ amount: Double?) -> Row {
                Row(sessionID: session.id, startedAt: session.startedAt, endedAt: endedAt, energyKwh: energy,
                    metered: measured != nil, amount: amount, currency: cost?.currency, basis: basis)
            }
            let amount = cost.map { cents($0.amount) }
            var parts: [ContractPricing.Part] = []
            if basis == .contract, let stored = session.contractCost {
                _ = ContractPricing.price(
                    startedAt: session.startedAt, endedAt: endedAt, energyKwh: session.billedEnergyKwh,
                    spotCost: session.billedSpotCost, samples: samples(session.id),
                    contracts: DatedElectricityContract.applicable(
                        place: session.place, locationName: session.locationName, among: contracts),
                    calendar: calendar, parts: &parts)
                // Terms edited since the price was stored would not add up to it.
                if abs(parts.reduce(0) { $0 + $1.amount } - stored) >= 0.005 { parts = [] }
            }
            guard parts.count > 1, let amount else {
                statement.rows.append(row(energy, amount))
                continue
            }
            var left = amount
            for (index, part) in parts.enumerated() {
                let share = index == parts.count - 1 ? cents(left) : cents(part.amount)
                left -= share
                statement.rows.append(row(part.energyKwh * energy / session.billedEnergyKwh, share))
            }
        }
        return statement
    }

    private static func cents(_ value: Double) -> Double { (value * 100).rounded() / 100 }

    func csv() -> String {
        func number(_ value: Double?, _ format: String = "%.2f") -> String {
            value.map { String(format: format, $0) } ?? ""
        }
        let lines = rows.map { row in
            [Format.iso8601.string(from: row.startedAt), Format.iso8601.string(from: row.endedAt),
             row.metered ? number(row.energyKwh, "%.3f") : "", row.metered ? "" : number(row.energyKwh, "%.3f"),
             number(row.pricePerKwh, "%.4f"), number(row.amount), CSV.field(row.currency ?? ""),
             row.basis?.rawValue ?? "unpriced"].joined(separator: ",")
        }
        let sums = totals.map { total in
            let claimed = rows.filter { $0.amount != nil && ($0.currency ?? "") == total.currency }
            return ["Total", "",
                    number(claimed.filter(\.metered).reduce(0) { $0 + $1.energyKwh }, "%.3f"),
                    number(claimed.filter { !$0.metered }.reduce(0) { $0 + $1.energyKwh }, "%.3f"),
                    "", number(total.amount), CSV.field(total.currency), ""].joined(separator: ",")
        }
        let header = "Start,End,Metered kWh,Estimated kWh,Price per kWh,Amount,Currency,Cost Basis"
        return ([header] + lines + sums).joined(separator: "\n")
    }
}
