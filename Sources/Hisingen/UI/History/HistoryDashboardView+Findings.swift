import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – how the period compares with the one before it, and what in it is worth a look.

extension HistoryDashboardView {
    /// "Distance +12% · Energy −4%", or nil when the log does not cover the period before.
    var periodComparisonText: String? {
        guard let previous = logDerived.previous else { return nil }
        let current = logDerived.current
        let parts = [
            LogPeriodTotals.change(current.distanceKm, from: previous.distanceKm)
                .map { "\(L10n.text("Distance")) \(Format.signedPercent($0))" },
            LogPeriodTotals.change(current.energyKwh, from: previous.energyKwh)
                .map { "\(L10n.text("Energy")) \(Format.signedPercent($0))" }
        ].compactMap { $0 }
        guard !parts.isEmpty else { return nil }
        return L10n.format("Compared with the period before: %@", parts.joined(separator: " · "))
    }

    @ViewBuilder
    var findingsSection: some View {
        if !logDerived.findings.isEmpty {
            PanelRule()
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("Worth a look"))
                    .hisType(.subhead, weight: .medium)
                    .foregroundStyle(HisingenTheme.ink)
                    .accessibilityAddTraits(.isHeader)
                ForEach(logDerived.findings) { finding in
                    NavigationRow(title: title(of: finding), detail: detail(of: finding)) { open(finding) }
                }
            }
        }
    }

    private func title(of finding: LogFinding) -> String {
        switch finding.kind {
        case .thirstyTrip(_, let date, let percent):
            L10n.format("The drive on %@ used %@ more than usual", Format.shortDate(date: date), Format.percent(percent))
        case .slowCharges(let count):
            L10n.format("Charges that peaked lower than usual: %@", Format.count(count))
        case .parkedLoss(let perDay):
            L10n.format("Parked, the car loses %@ a day", Format.percent(perDay, decimals: 1))
        case .slowLeak(let position, _):
            L10n.format("Possible slow leak: %@", position.displayName)
        }
    }

    private func detail(of finding: LogFinding) -> String {
        switch finding.kind {
        case .thirstyTrip: L10n.text("Compared with other drives of about the same length")
        case .slowCharges: L10n.text("Compared with earlier charges at the same place")
        case .parkedLoss: L10n.text("Counted only between readings with no drive or charge")
        case .slowLeak(_, let drop):
            L10n.format("Down %@ while the other tyres held still", Format.pressure(kilopascals: drop, unit: preferences.pressureUnit))
        }
    }

    private func open(_ finding: LogFinding) {
        guard case .thirstyTrip(let id, _, _) = finding.kind,
              let trip = aggregateTrips.first(where: { $0.id == id }) else {
            requestHistoryJump(finding.section)
            return
        }
        expandedTripIDs.insert(id)
        openDay(of: trip.endedAt, otherwise: finding.section)
    }

    /// Shows one day of the timeline, or the given section in a layout without it.
    func openDay(of date: Date, otherwise section: String) {
        guard usesPages, draws(.historyTimeline) else {
            requestHistoryJump(section)
            return
        }
        focusedDay = Calendar.current.startOfDay(for: date)
        timelineFilter = .all
        requestHistoryJump("timeline")
    }
}
