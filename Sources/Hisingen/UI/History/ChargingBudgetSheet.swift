import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// History → Charging Budget: the month's budget, what is spent and where the month is heading.
@MainActor
struct ChargingBudgetSheet: View {
    let history: HistoryWorkspace
    let preferences: PreferencesStore

    @Environment(\.dismiss) private var dismiss
    @State private var text = ""
    @State private var budget = 0.0
    @State private var status: ChargingBudget?

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("Charging budget")).hisType(.heading, weight: .semibold)
            HStack {
                Text(L10n.text("Budget per month")).hisType(.body)
                Spacer()
                HisTextField(L10n.text("None"), text: Binding(get: { text }, set: { value in
                    text = value
                    budget = NumberParsing.decimal(from: value).flatMap { $0 > 0 && $0 <= 10_000_000 ? $0 : nil } ?? 0
                    preferences.monthlyChargingBudget = budget
                }))
                .frame(width: 100)
                .multilineTextAlignment(.trailing)
                .controlSize(.small)
                .accessibilityLabel(L10n.text("Budget per month"))
            }
            if let status { rows(status) }
            note(L10n.text("All cars, this month. The projection assumes the remaining planned departures cost what the earlier ones did. Hisingen tells you once when the budget is passed, and once when the projection passes it."))
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(16)
        .frame(width: 380)
        .task {
            budget = preferences.monthlyChargingBudget
            text = budget > 0 ? String(format: "%g", locale: L10n.displayLocale, budget) : ""
            status = await history.chargingBudget()
        }
    }

    @ViewBuilder
    private func rows(_ status: ChargingBudget) -> some View {
        if status.mixedCurrency {
            note(L10n.text("This month has costs in more than one currency, so they are not added up."))
        } else {
            KVRow(L10n.text("Recorded cost"), money(status.known))
            if status.estimated > 0 { KVRow(L10n.text("Estimated from the current rate"), money(status.estimated)) }
            if budget > 0 {
                KVRow(status.spent > budget ? L10n.text("Over budget by") : L10n.text("Left of the budget"),
                      money(abs(budget - status.spent)), warning: status.isOver(budget, .spent))
            }
            KVRow(L10n.text("Projected month end"),
                  status.projected.map(money) ?? L10n.text("Too early to say"),
                  warning: status.isOver(budget, .projected))
        }
    }

    private func money(_ amount: Double) -> String {
        Format.currency(amount, symbol: preferences.currencySymbol)
    }

    private func note(_ value: String) -> some View {
        Text(value).hisType(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
