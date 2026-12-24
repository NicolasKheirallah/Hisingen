import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – what the reader set a figure for: the monthly charging budget, the lease,
// a petrol car to compare with, and public charging plans.

extension HistoryDashboardView {
    /// The stored figures the card is drawn from, read together off the view.
    struct Limits {
        var budget: ChargingBudget?
        var lease: LeaseTerms?
        var plans: [SubscriptionComparison] = []
    }

    /// Read again after a load and when one of the sheets that edit them closes.
    var limitsKey: String {
        "\(state.identity.vin)_\(snapshotRevision)_\(showChargingBudget)_\(showLease)_\(showContracts)"
    }

    func loadLimits() async {
        let vin = state.identity.vin
        let budget = preferences.monthlyChargingBudget > 0 && state.powertrain.hasElectricRange ? await history.chargingBudget() : nil
        let plans = state.powertrain.hasElectricRange ? await history.subscriptionComparisons() : []
        guard !Task.isCancelled else { return }
        limits = Limits(budget: budget,
                        lease: history.database.ownershipRecords(LeaseTerms.self, kind: .lease, vin: vin).first,
                        plans: plans)
    }

    var limitsCard: some View {
        let lease = LeaseProgress(limits.lease, odometerKm: state.maintenance.odometerKm.map(Double.init))
        let isEmpty = limits.budget == nil && lease == nil && limits.plans.isEmpty
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 12) {
                HStack {
                    HistorySectionHeading(symbol: "target", title: L10n.text("Budget and Lease"), color: HisingenTheme.ink)
                    Spacer()
                    limitsMenu
                }
                if isEmpty {
                    Text(L10n.text("Set a monthly budget, your lease or a petrol car to compare with, and the result shows here."))
                        .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let budget = limits.budget { budgetRows(budget) }
                if let lease, let terms = limits.lease { leaseRows(lease, currencyCode: terms.currencyCode) }
                ForEach(limits.plans, id: \.network) { planRows($0) }
                comparisonRows
            }
        }
    }

    private var limitsMenu: some View {
        Menu(L10n.text("Edit")) {
            if state.powertrain.hasElectricRange {
                Button(L10n.text("Charging Budget…")) { showChargingBudget = true }
            }
            Button(L10n.text("Lease")) { showLease = true }
            if state.powertrain.hasElectricRange {
                Button(L10n.text("Dated electricity contracts")) { showContracts = true }
            }
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .hisType(.label)
    }

    /// Fuel beside electricity: a hybrid's own fill-ups, or a petrol car the reader describes.
    @ViewBuilder
    private var comparisonRows: some View {
        let price = effectiveLifetimePricePerKwh()
        if state.powertrain.hasCombustionEngine {
            let hybrid = HybridCosts.build(months: lifetime.months, fills: lifetime.fuelEntries, currency: preferences.currencySymbol)
            // A car that never plugs in has nothing to put beside its fuel.
            if hybrid.electricityKwh > 0 { HybridCostSection(preferences: preferences, costs: hybrid) }
        } else if let use = lifetime.comparableUse, price > 0 {
            PetrolComparisonSection(preferences: preferences, since: use.since, distanceKm: use.distanceKm,
                                    chargingCost: use.energyKwh * price)
        }
    }

    var leaseSheet: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("Lease mileage")).hisType(.heading, weight: .semibold).accessibilityAddTraits(.isHeader)
            LeaseRecordView(history: history, context: OwnershipContext(
                vin: state.identity.vin,
                latest: state.maintenance.odometerKm.map { OdometerReading(date: state.dataTimestamp, km: Double($0)) }))
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { showLease = false }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(16)
        .frame(width: 380)
    }

    var contractsSheet: some View {
        ElectricityContractsSheet(binder: PreferenceBinder(preferences: preferences, notify: { _ in }, bump: {}), history: history)
    }

    private func money(_ amount: Double, decimals: Int = 0) -> String {
        Format.currency(amount, symbol: preferences.currencySymbol, decimals: decimals)
    }

    // MARK: - Rows

    private func budgetRows(_ status: ChargingBudget) -> some View {
        let budget = preferences.monthlyChargingBudget
        return VStack(alignment: .leading, spacing: 6) {
            limitHeading(L10n.text("Charging this month"),
                         value: status.mixedCurrency ? "–" : L10n.format("%@ of %@", money(status.spent), money(budget)))
            if status.mixedCurrency {
                limitNote(L10n.text("This month has costs in more than one currency, so they are not added up."), warns: false)
            } else {
                limitBar(status.spent / budget, marker: nil, over: status.isOver(budget, .spent))
                if let projected = status.projected {
                    limitNote(L10n.format("At this pace the month ends at %@.", money(projected)), warns: status.isOver(budget, .projected))
                }
            }
            limitNote(L10n.text("All cars"), warns: false)
        }
    }

    private func leaseRows(_ lease: LeaseProgress, currencyCode: String) -> some View {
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
                KVRow(L10n.text("Cost of the excess"), TripExtra.format(cost, currencyCode: currencyCode), symbol: "creditcard", warning: true)
            }
        }
    }

    private func planRows(_ plan: SubscriptionComparison) -> some View {
        let network = preferences.privacyRedactionEnabled ? L10n.text("Charging plan") : plan.network
        func amount(_ value: Double) -> String { Format.currency(value, symbol: plan.currency) }
        return VStack(alignment: .leading, spacing: 6) {
            limitNote(plan.saved >= 0
                      ? L10n.format("%@: saved %@ over %d months.", network, amount(plan.saved), plan.months)
                      : L10n.format("%@: cost %@ more over %d months.", network, amount(-plan.saved), plan.months),
                      warns: plan.saved < 0)
            limitNote(L10n.format("%d sessions: %@ charging plus %@ fees, %@ at the standard price.", plan.sessions,
                                  amount(plan.chargingCost), amount(plan.fees), amount(plan.standardCost)), warns: false)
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
