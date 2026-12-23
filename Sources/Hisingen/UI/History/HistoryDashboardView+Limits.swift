import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – what the reader set a figure for: the monthly charging budget, the lease,
// a petrol car to compare with, and public charging plans.

extension HistoryDashboardView {
    var limitsCard: some View {
        let budget = budgetStatus
        let lease = LeaseProgress(logSettings.lease, odometerKm: state.maintenance.odometerKm.map(Double.init))
        let petrol = petrolComparison
        let plans = chargingPlanResults
        let isEmpty = budget == nil && lease == nil && petrol == nil && plans.isEmpty
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 12) {
                HStack {
                    HistorySectionHeading(symbol: "target", title: L10n.text("Budget and Lease"), color: HisingenTheme.ink)
                    Spacer()
                    Button(L10n.text("Log Setup…")) { showLogSetup = true }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                }
                if isEmpty {
                    Text(L10n.text("Set a monthly budget, your lease or a petrol car to compare with, and the result shows here."))
                        .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let budget { budgetRows(budget) }
                if let lease {
                    if budget != nil { PanelRule() }
                    leaseRows(lease)
                }
                if let petrol {
                    if budget != nil || lease != nil { PanelRule() }
                    petrolRows(petrol)
                }
                if !plans.isEmpty {
                    if budget != nil || lease != nil || petrol != nil { PanelRule() }
                    ForEach(plans) { planRows($0) }
                }
            }
        }
    }

    // MARK: - Figures

    private var budgetStatus: BudgetStatus? {
        guard let month = Calendar.current.dateInterval(of: .month, for: Date()) else { return nil }
        let currency = chargingCurrency(preferences.currencySymbol)
        // Sessions in another currency are left out: adding them would be a made-up sum.
        let spent = snapshot.reportSessions.reduce(0.0) { sum, session in
            guard month.contains(session.startedAt), session.id != sessionPendingDeletion?.id else { return sum }
            let price = session.resolvedCostAndCurrency(
                policy: preferences.electricityRatePolicy, fallbackPricePerKwh: preferences.electricityPricePerKwh,
                fallbackCurrency: preferences.currencySymbol)
            return price.currency == currency ? sum + price.amount : sum
        }
        return BudgetStatus(budget: logSettings.monthlyBudget, spent: spent)
    }

    /// The page this card is on has no period of its own, so these run from New Year.
    private var thisYear: YearReview? {
        logDerived.years.first { $0.year == Calendar.current.component(.year, from: Date()) }
    }

    private var petrolComparison: PetrolComparison? {
        guard state.powertrain.hasElectricRange, !state.powertrain.hasCombustionEngine, let thisYear else { return nil }
        let distance = thisYear.distanceKm
        let cost = thisYear.averageConsumption.flatMap {
            HistoryInsights.costPer100Km(consumptionKwhPer100Km: $0,
                                         pricePerKwh: logDerived.paidPriceThisYear ?? effectiveLifetimePricePerKwh())
        }.map { $0 * distance / 100 }
        return PetrolComparison(distanceKm: distance, electricCost: cost, pricePerLitre: logSettings.petrolPricePerLitre,
                                litresPer100Km: logSettings.petrolLitresPer100Km)
    }

    private var chargingPlanResults: [PublicChargingPlanResult] {
        guard !logSettings.chargingPlans.isEmpty else { return [] }
        guard let year = Calendar.current.dateInterval(of: .year, for: Date()) else { return [] }
        // Fees before the log began have no charges to set against them.
        let first = max(year.start, snapshot.recordedSince ?? year.start)
        return PublicChargingPlanResult.build(logSettings.chargingPlans,
                                              sessions: snapshot.reportSessions.filter { year.contains($0.startedAt) },
                                              days: Date().timeIntervalSince(first) / 86_400)
    }

    private func money(_ amount: Double, decimals: Int = 0) -> String {
        Format.currency(amount, symbol: preferences.currencySymbol, decimals: decimals)
    }

    // MARK: - Rows

    private func budgetRows(_ status: BudgetStatus) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            limitHeading(L10n.text("Charging this month"), value: L10n.format("%@ of %@", money(status.spent), money(status.budget)))
            limitBar(status.fractionUsed, marker: nil, over: status.isOver)
            if let forecast = status.forecast {
                limitNote(L10n.format("At this pace the month ends at %@.", money(forecast)), warns: status.headsOver)
            }
        }
    }

    private func leaseRows(_ lease: LeaseProgress) -> some View {
        let unit = preferences.distanceUnit
        func distance(_ km: Double) -> String { Format.distance(km: km, decimals: 0, unit: unit, grouped: true) }
        return VStack(alignment: .leading, spacing: 6) {
            limitHeading(L10n.text("Lease distance"), value: L10n.format("%@ of %@", distance(lease.drivenKm), distance(lease.allowedKm)))
            limitBar(lease.drivenKm / lease.allowedKm, marker: lease.expectedKm / lease.allowedKm, over: lease.aheadKm > 0)
            limitNote(lease.aheadKm > 0
                      ? L10n.format("%@ more than an even pace allows by today.", distance(lease.aheadKm))
                      : L10n.format("%@ less than an even pace allows by today.", distance(-lease.aheadKm)),
                      warns: lease.aheadKm > 0)
            if let perDay = lease.kmPerDayLeft {
                KVRow(L10n.text("Left to drive per day"), distance(perDay), symbol: "road.lanes")
            }
            if let projected = lease.projectedKm {
                KVRow(L10n.text("At the end, at this pace"), distance(projected), symbol: "flag.checkered")
            }
            if let cost = lease.excessCost {
                KVRow(L10n.text("Cost of the excess"), money(cost), symbol: "creditcard", warning: true)
            }
        }
    }

    private func petrolRows(_ petrol: PetrolComparison) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            limitHeading(L10n.text("Compared with petrol"), value: L10n.text("This Year"))
            KVRow(L10n.text("Electricity for the distance driven"), money(petrol.electricCost), symbol: "bolt")
            KVRow(L10n.text("Petrol for the same distance"), money(petrol.petrolCost), symbol: "fuelpump")
            KVRow(petrol.saved >= 0 ? L10n.text("Saved") : L10n.text("Extra cost"), money(abs(petrol.saved)), symbol: "equal")
        }
    }

    private func planRows(_ result: PublicChargingPlanResult) -> some View {
        let network = preferences.privacyRedactionEnabled ? L10n.text("Charging plan") : result.plan.network
        return VStack(alignment: .leading, spacing: 6) {
            limitHeading(network, value: Format.energyKwh(result.energyKwh))
            if let saved = result.saved {
                limitNote(saved >= 0
                          ? L10n.format("Saved %@ this year, after its fee.", money(saved))
                          : L10n.format("Cost %@ more than it saved this year.", money(-saved)),
                          warns: saved < 0)
            }
            if let breakEven = result.breakEvenKwhPerMonth, breakEven > 0 {
                KVRow(L10n.text("Pays for itself from"), L10n.format("%@ a month", Format.energyKwh(breakEven, decimals: 0)), symbol: "scalemass")
            }
        }
    }

    // MARK: - Parts

    private func limitHeading(_ title: String, value: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(title).hisType(.body, weight: .semibold).foregroundStyle(HisingenTheme.ink)
            Spacer(minLength: 8)
            Text(value).hisType(.body).monospacedDigit().foregroundStyle(HisingenTheme.ink)
        }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isHeader)
    }

    private func limitNote(_ text: String, warns: Bool) -> some View {
        Text(text)
            .hisType(.label)
            .foregroundStyle(warns ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    /// How much is used, with a tick where an even pace would be. The figures beside it say the same.
    private func limitBar(_ fraction: Double, marker: Double?, over: Bool) -> some View {
        GeometryReader { geometry in
            let width = geometry.size.width
            ZStack(alignment: .leading) {
                Rectangle().fill(HisingenTheme.hairline)
                Rectangle()
                    .fill(over ? HisingenTheme.semanticWarning : HisingenTheme.chartInfo)
                    .frame(width: width * min(max(fraction, 0), 1))
                if let marker {
                    Rectangle().fill(HisingenTheme.ink)
                        .frame(width: 2)
                        .offset(x: max(0, min(width * marker, width - 2)))
                }
            }
        }
        .frame(height: 6)
        .accessibilityHidden(true)
    }
}
