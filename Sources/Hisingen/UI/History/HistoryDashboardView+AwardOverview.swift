import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension HistoryDashboardView {
    var awardHistoryOverview: some View {
        let totalDistance = aggregateTrips.reduce(0) { $0 + $1.distanceKm }
        let drivingTime = aggregateTrips.reduce(0) { $0 + $1.duration }
        let energy = chargingSessions.reduce(0) { $0 + $1.energyDeliveredKwh }
        let cost = aggregateChargingCost()

        var facts: [String] = []
        if !aggregateTrips.isEmpty {
            facts.append(L10n.format("%d trips", aggregateTrips.count))
            facts.append(L10n.format("%@ driving", Format.shortDuration(minutes: Int(drivingTime / 60))))
        }
        if !showsChargingSummary, energy > 0, !aggregateTrips.isEmpty { facts.append(Format.energyKwh(energy)) }
        if !showsChargingSummary, let cost {
            facts.append("\(Format.currency(cost.amount, symbol: cost.currency)) \(L10n.text("(estimated)"))")
        }

        return VStack(alignment: .leading, spacing: 16) {
            HStack(alignment: .top, spacing: 10) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(L10n.text(period.rawValue))
                        .hisType(.subhead)
                        .foregroundStyle(HisingenTheme.inkMuted)
                    if !aggregateTrips.isEmpty || energy > 0 {
                        Text(aggregateTrips.isEmpty ? Format.energyKwh(energy)
                             : Format.distance(km: totalDistance, decimals: 0, unit: preferences.distanceUnit))
                            .hisType(.displayLarge)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.ink)
                            .fixedSize(horizontal: false, vertical: true)
                            .accessibilityAddTraits(.isHeader)
                    }
                    if aggregateTrips.isEmpty && energy > 0 {
                        Text(L10n.text("Estimated Energy"))
                            .hisType(.label)
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                    if !facts.isEmpty {
                        Text(facts.joined(separator: " · "))
                            .hisType(.label)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.inkMuted)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                Spacer(minLength: 0)
                if !showsHistoryExportHeader { exportMenu }
            }

            if state.powertrain.hasElectricRange || !chargingSessions.isEmpty {
                PanelRule()
                EnergyTrace(sessions: chargingSessions, window: activeRange,
                            style: preferences.chargeLevelChartStyle)
            }
            recordingCoverageSection
        }
        .padding(.horizontal, HisingenTheme.cardPadding)
        .padding(.vertical, 10)
    }
}
