import Foundation
@testable import HisingenSupport

/// One network subscription over the complete months it has run: what was paid, fees included,
/// against the same sessions at the price without it.
struct SubscriptionComparison: Equatable, Sendable {
    var network = ""
    var currency = ""
    var months = 0
    var sessions = 0
    /// Sessions of the network left out for lack of a typed, receipt or plan cost in this currency.
    var excluded = 0
    var chargingCost = 0.0
    var fees = 0.0
    var standardCost = 0.0

    var saved: Double { standardCost - chargingCost - fees }

    /// `nil` until the plan has a fee, a standard price and one complete month behind it. A month with
    /// no charging still costs its fee.
    static func build(
        network: String, contracts: [DatedElectricityContract], sessions: [HistoricalChargingSession],
        policy: ElectricityRatePolicy, fallbackCurrency: String?, now: Date = Date(), calendar: Calendar = .current
    ) -> SubscriptionComparison? {
        let versions = contracts
            .filter { $0.network?.caseInsensitiveCompare(network) == .orderedSame }
            .sorted { $0.effectiveFrom < $1.effectiveFrom }
        guard let first = versions.first(where: { $0.monthlyFee != nil && $0.standardPricePerKwh != nil }),
              let currency = chargingCurrency(first.currency),
              let startMonth = calendar.dateInterval(of: .month, for: first.effectiveFrom),
              let currentMonth = calendar.dateInterval(of: .month, for: now),
              // A plan taken mid-month is compared from the next full month.
              var month = startMonth.start == calendar.startOfDay(for: first.effectiveFrom)
                  ? startMonth.start : startMonth.end as Date?
        else { return nil }
        var result = SubscriptionComparison(network: network, currency: currency)
        let own = sessions.filter { session in
            session.place == .publicCharging && session.endedAt != nil && session.energyDeliveredKwh > 0
                && DatedElectricityContract.applicable(
                    place: session.place, locationName: session.locationName, among: contracts)
                    .contains { $0.network?.caseInsensitiveCompare(network) == .orderedSame }
        }
        while month < currentMonth.start, result.months < 120,
              let interval = calendar.dateInterval(of: .month, for: month) {
            month = interval.end
            guard let term = DatedElectricityContract.inForce(at: interval.start, among: versions),
                  let fee = term.monthlyFee, let standard = term.standardPricePerKwh,
                  chargingCurrency(term.currency) == currency else { continue }
            result.months += 1
            result.fees += fee
            for session in own where session.startedAt >= interval.start && session.startedAt < interval.end {
                let observed = session.costManuallyEdited || session.receiptCost != nil || session.contractCost != nil
                    ? session.recordedCostAndCurrency(policy: policy, fallbackCurrency: fallbackCurrency) : nil
                guard let observed, observed.currency == currency else {
                    result.excluded += 1
                    continue
                }
                result.sessions += 1
                result.chargingCost += observed.amount
                result.standardCost += standard * (session.receiptEnergyKwh ?? session.billedEnergyKwh)
            }
        }
        return result.months > 0 ? result : nil
    }
}
