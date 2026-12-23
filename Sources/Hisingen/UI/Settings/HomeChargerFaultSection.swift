import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Charger faults over time, grouped by charger and phase. Absent until one has been seen.
@MainActor
struct HomeChargerFaultSection: View {
    @ObservedObject var model: HomeChargingModel

    var body: some View {
        let groups = model.faultLog.groups
        if !groups.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("Charger faults")).hisType(.body, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                    .accessibilityAddTraits(.isHeader)
                ForEach(groups) { group in
                    VStack(alignment: .leading, spacing: 1) {
                        Text(group.chargerName).hisType(.body).foregroundStyle(HisingenTheme.ink)
                        Text(group.phaseText).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        Text(L10n.format("%@ recorded, latest %@", String(group.count),
                                         group.lastStartedAt.formatted(date: .abbreviated, time: .shortened)))
                            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        if group.isOngoing {
                            Text(L10n.text("Still reported")).hisType(.label)
                                .foregroundStyle(HisingenTheme.semanticWarning)
                        }
                    }
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityElement(children: .combine)
                }
                Text(L10n.text("Only faults seen while Hisingen was running are listed."))
                    .hisType(.micro).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}
