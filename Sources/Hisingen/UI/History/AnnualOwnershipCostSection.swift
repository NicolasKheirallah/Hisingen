import SwiftUI

@MainActor
struct AnnualOwnershipCostSection: View {
    let history: HistoryWorkspace
    let vin: String
    let refresh: Int
    @Environment(\.preferencesStore) private var preferences
    @State private var years: [AnnualOwnershipCost] = []
    @State private var loading = true
    @State private var failed = false

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Annual Ownership Cost"))
                .hisType(.label, weight: .semibold)
                .accessibilityAddTraits(.isHeader)
            if loading {
                ProgressView().controlSize(.small)
            } else if failed {
                Text(L10n.text("History could not be read")).hisCaptionLeading()
            } else if years.isEmpty {
                Text(L10n.text("No history yet")).hisCaptionLeading()
            } else {
                ForEach(years) { year in yearDetails(year) }
            }
        }
        .task(id: "\(vin)|\(refresh)") {
            loading = true
            do {
                let result = try await history.annualOwnershipCosts(vin: vin)
                guard !Task.isCancelled else { return }
                years = result
                failed = false
            } catch {
                guard !Task.isCancelled else { return }
                years = []
                failed = true
            }
            loading = false
        }
    }

    private func yearDetails(_ year: AnnualOwnershipCost) -> some View {
        DisclosureGroup {
            VStack(alignment: .leading, spacing: 4) {
                if let km = year.distanceKm {
                    KVRow(L10n.text("Distance"), Format.distance(km: km, unit: preferences.distanceUnit))
                }
                if let kwh = year.chargingEnergyKwh {
                    KVRow(L10n.text("Charging"), Format.energyKwh(kwh))
                }
                ForEach(year.costs.keys.sorted(), id: \.self) { code in
                    ForEach(AnnualOwnershipCost.Kind.allCases, id: \.self) { kind in
                        if let amount = year.costs[code]?[kind] {
                            KVRow(kind.title, Format.currency(amount, symbol: code))
                        }
                    }
                }
                if year.missingCosts > 0 {
                    Text(L10n.text("Some amounts are missing a price or currency.")).hisCaptionLeading()
                }
            }
            .padding(.top, 4)
        } label: {
            let totals = year.costs.keys.sorted().compactMap { code in
                year.costs[code].map { Format.currency($0.values.reduce(0, +), symbol: code) }
            }
            KVRow(String(year.year), totals.joined(separator: " · "))
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
    }
}
