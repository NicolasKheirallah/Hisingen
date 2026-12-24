import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// History → charging: wall energy against battery energy for matched home sessions.
struct ChargingLossSection: View {
    let summary: ChargingLossSummary

    var body: some View {
        if summary.measured.sessions + summary.estimated.sessions + summary.rejected > 0 {
            VStack(alignment: .leading, spacing: 4) {
                if summary.measured.sessions > 0 {
                    row(L10n.text("Charging losses"), summary.measured,
                        basis: L10n.text("Battery energy is added up from the power the car reported."))
                }
                if summary.estimated.sessions > 0 {
                    row(L10n.text("Charging losses (estimated)"), summary.estimated,
                        basis: L10n.text("Battery energy is estimated from the change in battery level."))
                }
                if summary.rejected > 0 {
                    Text(L10n.format("Sessions left out because the counters do not match: %d", summary.rejected))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }

    private func row(_ title: String, _ total: ChargingLossSummary.Total, basis: String) -> some View {
        KVRow(title, L10n.format("%@ (%@)", Format.energyKwh(total.lossKwh), Format.percent(total.share * 100)),
              info: L10n.format("Sessions: %d. Charger delivered %@, battery received %@.", total.sessions,
                                Format.energyKwh(total.wallKwh), Format.energyKwh(total.batteryKwh)) + " " + basis)
    }
}
