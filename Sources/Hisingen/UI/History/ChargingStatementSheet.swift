import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// History → Employer Charging Statement: one month of one car's charging, previewed, then saved.
@MainActor
struct ChargingStatementSheet: View {
    let history: HistoryWorkspace
    let preferences: PreferencesStore
    let vin: String

    @Environment(\.dismiss) private var dismiss
    @State private var months: [String] = []
    @State private var month = ""
    @State private var includesPublic = false
    @State private var statement = ChargingStatement()
    @State private var exportError: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Employer charging statement")).hisType(.heading, weight: .semibold)
            if months.isEmpty {
                note(L10n.text("No finished charging sessions are recorded for this car yet."))
            } else {
                Picker(L10n.text("Month"), selection: $month) {
                    ForEach(months, id: \.self) { Text(monthName($0)).tag($0) }
                }
                Toggle(L10n.text("Include public charging"), isOn: $includesPublic)
                    .toggleStyle(.checkbox)
                Divider().opacity(HisingenTheme.dividerOpacity)
                summary
            }
            if let exportError {
                Text(exportError).hisType(.micro, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
                    .fixedSize(horizontal: false, vertical: true)
            }
            note(L10n.text("Metered energy comes from the home charger. Estimated energy comes from the car and leaves out charging losses."))
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("Export CSV")) { export() }
                    .disabled(statement.rows.isEmpty)
            }
        }
        .padding(16)
        .frame(width: 400)
        .task {
            months = await history.chargingStatementMonths(vin: vin)
            // The newest complete month is the one usually claimed.
            let current = MonthlyVehicleTotals.monthKey(Date())
            month = months.first { $0 < current } ?? months.first ?? ""
        }
        .task(id: "\(month)-\(includesPublic)") {
            statement = ChargingStatement()
            guard !month.isEmpty else { return }
            let next = await history.chargingStatement(vin: vin, month: month, includesPublic: includesPublic)
            if !Task.isCancelled { statement = next }
        }
    }

    @ViewBuilder
    private var summary: some View {
        if statement.rows.isEmpty {
            note(L10n.text("No charging in this selection."))
        } else {
            KVRow(L10n.text("Sessions"), "\(statement.sessionCount)", symbol: "bolt")
            KVRow(L10n.text("Metered energy"), Format.energyKwh(statement.meteredKwh), symbol: "gauge")
            KVRow(L10n.text("Estimated energy"), Format.energyKwh(statement.estimatedKwh), symbol: "car")
            ForEach(statement.totals, id: \.currency) { total in
                KVRow(L10n.text("Amount"), Format.currency(total.amount, symbol: total.currency), symbol: "banknote")
            }
            if statement.unpricedKwh > 0 {
                note(L10n.format("%@ has no price and is not in the amount.", Format.energyKwh(statement.unpricedKwh)))
            }
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func monthName(_ key: String) -> String {
        let parts = key.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 2,
              let date = Calendar(identifier: .gregorian).date(from: DateComponents(year: parts[0], month: parts[1], day: 1))
        else { return key }
        return date.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale))
    }

    private func export() {
        exportError = nil
        FileExport.save(statement.csv(), type: .commaSeparatedText,
                        filename: "Hisingen-charging-statement-\(month)-\(preferences.exportVINComponent(vin)).csv", modal: true) { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }
}
