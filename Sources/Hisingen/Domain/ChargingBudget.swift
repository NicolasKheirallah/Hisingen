import Foundation
@testable import HisingenSupport

/// This month's charging against the budget: what has a recorded price, what is estimated, and where
/// the month ends if the rest of the planned departures cost what the earlier ones did.
struct ChargingBudget: Equatable, Sendable {
    /// Sessions with a cost of their own.
    var known = 0.0
    /// Sessions priced only with the current rate.
    var estimated = 0.0
    /// Month-end figure. Nil until three departure days have passed with some charging behind them.
    var projected: Double?
    /// Set when the month holds another currency; the sums are then not shown.
    var mixedCurrency = false

    var spent: Double { known + estimated }

    enum Crossing: String, CaseIterable, Sendable {
        case spent, projected
    }

    func isOver(_ budget: Double, _ crossing: Crossing) -> Bool {
        guard budget > 0, !mixedCurrency else { return false }
        switch crossing {
        case .spent: return spent > budget
        case .projected: return (projected ?? 0) > budget
        }
    }

    /// `departureWeekdays` are those with a planned departure, 1 for Sunday; empty counts every day.
    static func month(
        sessions: [HistoricalChargingSession], policy: ElectricityRatePolicy, fallbackPricePerKwh: Double,
        currency: String, departureWeekdays: Set<Int>, now: Date, calendar: Calendar = .current
    ) -> ChargingBudget {
        var budget = ChargingBudget()
        guard let month = calendar.dateInterval(of: .month, for: now),
              let own = chargingCurrency(currency) else { return budget }
        for session in sessions where month.contains(session.startedAt) && session.endedAt != nil {
            let recorded = session.recordedCostAndCurrency(policy: policy, fallbackCurrency: currency)
            let cost = recorded ?? session.resolvedCostAndCurrency(
                policy: policy, fallbackPricePerKwh: fallbackPricePerKwh, fallbackCurrency: currency)
            guard cost.currency == own else {
                budget.mixedCurrency = true
                continue
            }
            if recorded != nil { budget.known += cost.amount } else { budget.estimated += cost.amount }
        }
        var elapsed = 0
        var remaining = 0
        var day = month.start
        while day < month.end, let next = calendar.date(byAdding: .day, value: 1, to: day) {
            if departureWeekdays.isEmpty || departureWeekdays.contains(calendar.component(.weekday, from: day)) {
                if day <= now { elapsed += 1 } else { remaining += 1 }
            }
            day = next
        }
        if !budget.mixedCurrency, elapsed >= 3, budget.spent > 0 {
            budget.projected = budget.spent + budget.spent / Double(elapsed) * Double(remaining)
        }
        return budget
    }
}
