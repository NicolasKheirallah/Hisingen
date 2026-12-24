import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// History → charging: what timing the charge saved against a simulated charge at plug-in.
@MainActor
struct ChargingSavingsSection: View {
    let history: HistoryWorkspace
    let vin: String
    let currencySymbol: String
    /// Changes when the sessions or their prices do.
    let refreshID: String

    @State private var summary = ChargingSavings.Summary()

    private static let listedMonths = 12

    var body: some View {
        Group {
            if let lifetime = summary.lifetime {
                VStack(alignment: .leading, spacing: 4) {
                    row(L10n.text("Saved vs charging at plug-in"), lifetime)
                    DisclosureGroup(L10n.text("By month and year")) {
                        VStack(alignment: .leading, spacing: 4) {
                            ForEach(summary.years) { row($0.id, $0) }
                            ForEach(summary.months.prefix(Self.listedMonths)) { row(monthName($0.id), $0) }
                        }
                        .padding(.top, 4)
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                    .hisType(.body, weight: .medium)
                    Text(L10n.text("Simulated: the same energy at the same power, starting when the cable went in. Home charger sessions priced at market rates, without grid tariff, up to last month."))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .task(id: refreshID) { summary = await history.chargingSavings(vin: vin) }
    }

    private func row(_ title: String, _ period: ChargingSavings.Period) -> some View {
        KVRow(title, Format.currency(period.saved, symbol: currencySymbol),
              info: L10n.format("%@ paid, %@ if charged at plug-in. %d of %d home sessions compared.",
                                Format.currency(period.actual, symbol: currencySymbol),
                                Format.currency(period.immediate, symbol: currencySymbol),
                                period.compared, period.homeSessions))
    }

    private func monthName(_ key: String) -> String {
        let parts = key.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 2,
              let date = Calendar(identifier: .gregorian).date(from: DateComponents(year: parts[0], month: parts[1], day: 1))
        else { return key }
        return date.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale))
    }
}
