import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Tells the reader once when this month's charging passes the budget, and once when it is on course
/// to. The two are worded apart, so a projection is never read as money spent.
@MainActor
final class MonthlyBudgetController {
    private let preferences: PreferencesStore
    private let notifier: any RecurringReportNotifying
    private let status: @MainActor () async -> ChargingBudget?
    private let now: @Sendable () -> Date
    private let scheduler = AsyncTimerLoop(wait: AsyncTimerLoop.realWait)
    private var evaluating = false

    init(preferences: PreferencesStore, notifier: any RecurringReportNotifying,
         status: @escaping @MainActor () async -> ChargingBudget?, now: @escaping @Sendable () -> Date = { Date() }) {
        self.preferences = preferences
        self.notifier = notifier
        self.status = status
        self.now = now
    }

    func start() {
        guard !scheduler.isArmed else { return }
        scheduler.scheduleRepeating(after: RecurringReportController.tickInterval) { [weak self] in
            await self?.evaluate()
        }
        Task { @MainActor [weak self] in await self?.evaluate() }
    }

    func stop() { scheduler.cancel() }

    func evaluate() async {
        let budget = preferences.monthlyChargingBudget
        guard budget > 0, !evaluating else { return }
        evaluating = true
        defer { evaluating = false }
        guard let status = await status() else { return }
        let month = Calendar.current.dateComponents([.year, .month], from: now())
        let period = "\(month.year ?? 0)-\(month.month ?? 0)-\(budget)"
        var told = preferences.chargingBudgetAlerts.filter { $0.hasPrefix(period) }
        let amount = Format.currency(budget, symbol: preferences.currencySymbol)
        for crossing in ChargingBudget.Crossing.allCases where status.isOver(budget, crossing) {
            let key = "\(period)-\(crossing.rawValue)"
            // Once actual spending is over, a projection adds nothing.
            guard !told.contains(key), !(crossing == .projected && status.isOver(budget, .spent)) else { continue }
            told.append(key)
            switch crossing {
            case .spent:
                notifier.notifyReport(
                    title: L10n.text("Charging budget passed"),
                    body: L10n.format("This month's charging is %@, over the budget of %@.",
                                      Format.currency(status.spent, symbol: preferences.currencySymbol), amount))
            case .projected:
                notifier.notifyReport(
                    title: L10n.text("Charging budget at risk"),
                    body: L10n.format("This month is projected to reach %@, over the budget of %@. It is not spent yet.",
                                      Format.currency(status.projected ?? 0, symbol: preferences.currencySymbol), amount))
            }
        }
        preferences.chargingBudgetAlerts = told
    }
}
