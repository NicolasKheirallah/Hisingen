import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct ChargingBenchmarkView: View {
    let sessions: [HistoricalChargingSession]
    let policy: ElectricityRatePolicy
    @State private var expanded = false

    var body: some View {
        DisclosureGroup(isExpanded: $expanded) {
            if expanded {
                let report = ChargingBenchmark(sessions: sessions, policy: policy)
                VStack(alignment: .leading, spacing: 10) {
                    ForEach(ChargingSessionPlace.allCases) { place in
                        Text(place.displayName).hisType(.body, weight: .semibold)
                            .accessibilityAddTraits(.isHeader)
                        if let group = report.samples[place] {
                            ForEach(ChargingBenchmark.Source.allCases, id: \.self) { source in
                                if let sample = group[source] {
                                    summary(source, sample)
                                }
                            }
                        } else {
                            Text(L10n.text("Data unavailable")).hisType(.label)
                        }
                    }
                }
                .padding(.vertical, 8)
            }
        } label: {
            Text(L10n.text("Home and public charging")).hisType(.body)
        }
    }

    private func summary(_ source: ChargingBenchmark.Source, _ sample: ChargingBenchmark.Sample) -> some View {
        let title = switch source {
        case .charger: L10n.text("Charger Energy")
        case .receipt: L10n.text("Entered by hand")
        case .vehicle: L10n.text("Estimated Energy")
        }
        return VStack(alignment: .leading, spacing: 4) {
            KVRow(title, Format.energyKwh(sample.energy))
            if let rate = sample.averageRate {
                KVRow(L10n.text("Estimated Cost"), Format.currency(sample.cost, symbol: sample.currency))
                KVRow(L10n.text("Price per kWh"), Format.currency(rate, symbol: sample.currency, decimals: 3))
            }
            Text(sample.mixedCurrencies ? L10n.text("Costs use different currencies.")
                 : L10n.format("%d of %d completed sessions priced", sample.pricedCount, sample.count))
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
        }
        .accessibilityElement(children: .combine)
    }
}
