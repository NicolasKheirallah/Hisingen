import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension HistoryDashboardView {
    /// The period in one figure and a sentence, at every width and for every kind of car.
    var logOverview: some View {
        let totalDistance = aggregateTrips.reduce(0) { $0 + $1.distanceKm }
        let energy = chargingSessions.reduce(0) { $0 + $1.energyDeliveredKwh }
        let cost = aggregateChargingCost()

        var facts: [String] = []
        if !aggregateTrips.isEmpty {
            let observed = aggregateTrips.observed
            if !observed.isEmpty {
                facts.append(L10n.format("%d trips", observed.count))
                facts.append(L10n.format("%@ driving", Format.shortDuration(minutes: Int(observed.drivingTime / 60))))
            }
            let unrecorded = aggregateTrips.unrecordedKm
            if unrecorded > 0 {
                facts.append(L10n.format("%@ while nothing was recorded",
                                         Format.distance(km: unrecorded, decimals: 0, unit: preferences.distanceUnit)))
            }
        }
        if !showsChargingSummary, energy > 0, !aggregateTrips.isEmpty { facts.append(Format.energyKwh(energy)) }
        if !showsChargingSummary, !chargingSessions.isEmpty, let cost {
            facts.append("\(Format.currency(cost.amount, symbol: cost.currency)) \(L10n.text("(estimated)"))")
        }

        return VStack(alignment: .leading, spacing: 16) {
            HStack(alignment: .top, spacing: 10) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(periodTitle)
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
                    if let periodComparisonText {
                        Text(periodComparisonText)
                            .hisType(.label)
                            .monospacedDigit()
                            .foregroundStyle(HisingenTheme.inkMuted)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                Spacer(minLength: 0)
                if state.powertrain.hasCombustionEngine && !draws(.historyRecentFills) {
                    Button(L10n.text("Add Fuel")) { showFuelSheet = true }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                        .help(L10n.text("Log a fill-up so fuel spend is included in cost estimates"))
                }
                if !showsHistoryExportHeader { exportButton }
            }

            if state.powertrain.hasElectricRange || !chargingSessions.isEmpty {
                PanelRule()
                EnergyTrace(sessions: chargingSessions, window: activeRange,
                            style: preferences.chargeLevelChartStyle)
            }
            recordingCoverageSection
            findingsSection
            overviewOutlook(hasTotal: cost != nil)
        }
        .padding(.horizontal, HisingenTheme.cardPadding)
        .padding(.vertical, 10)
    }

    /// What does not depend on the period: the next service and what a distance has cost so far.
    @ViewBuilder
    private func overviewOutlook(hasTotal: Bool) -> some View {
        let service = HistoryInsights.projectService(
            currentOdometerKm: state.maintenance.odometerKm.map(Double.init),
            distanceToServiceKm: state.maintenance.service.distanceToServiceKm,
            daysToService: state.maintenance.service.daysToService,
            odometerPoints: allTimeOdometerPoints)
        let price = effectiveLifetimePricePerKwh()
        let perKm = lifetime.comparableUse.flatMap {
            HistoryInsights.costPerKm(electricSpend: $0.energyKwh * price, distanceKm: $0.distanceKm, fuelCost: $0.fuelCost)
        }
        let showsCost = perKm != nil && price > 0
        let showsMixed = !hasTotal && !chargingSessions.isEmpty && !hasChargingCostWithUnknownCurrency
        if service?.projectedDate != nil || showsCost || showsMixed {
            VStack(alignment: .leading, spacing: 4) {
                if let date = service?.projectedDate {
                    overviewLine(L10n.format("Next service projected around %@", Format.dateFormatter.string(from: date)))
                }
                if showsCost, let perKm {
                    let isMetric = preferences.distanceUnit == .kilometers
                    overviewLine(L10n.format("Lifetime charging cost ≈ %@ per %@",
                                             Format.currency(isMetric ? perKm : perKm / UnitConversion.milesPerKilometer,
                                                             symbol: preferences.currencySymbol, decimals: 3),
                                             isMetric ? "km" : "mi"))
                }
                if showsMixed {
                    overviewLine(L10n.text("Charging cost spans multiple currencies, so it is not totalled here. See the per-location breakdown below."))
                }
            }
        }
    }

    private func overviewLine(_ text: String) -> some View {
        Text(text)
            .hisType(.label)
            .monospacedDigit()
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }
}
