import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Where Settings opens the first time: what needs the reader, what they changed, and the pages
/// with the current answer beside each.
@MainActor
struct SettingsOverviewCard: View {
    let attention: [SettingsAttention]
    let fleet: FleetSnapshot
    let preferences: PreferencesStore
    let open: (SettingsDestination) -> Void
    let onUndo: (SettingsChangeHistory.Change) -> Void

    private static let shownChanges = 5

    var body: some View {
        VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
            if !attention.isEmpty {
                SettingsCard(L10n.text("Needs Your Attention")) {
                    ForEach(attention) { item in
                        SettingsNotice(symbol: item.kind == .update ? "arrow.down.circle" : item.kind == .otherMac ? "laptopcomputer" : "exclamationmark.triangle",
                                       title: item.title, detail: item.detail,
                                       tint: item.kind.isNews ? HisingenTheme.accent : HisingenTheme.semanticWarning,
                                       button: L10n.text("button.open")) { open(item.destination) }
                            .padding(.bottom, 8)
                    }
                }
            }
            SettingsCard(L10n.text("At a Glance")) {
                row(.garage, detail: garage)
                row(.notifications, detail: alerts)
                row(.automation, detail: automations)
                row(.electricity, detail: rate)
                row(.appearance, detail: preferences.appTheme.title)
                row(.backup, detail: backup)
            }
            recentChanges
        }
    }

    @ViewBuilder
    private var recentChanges: some View {
        let changes = preferences.settingsHistory.changes
        if !changes.isEmpty {
            SettingsCard(L10n.text("Recent Changes"), note: L10n.text("Since Hisingen started.")) {
                ForEach(changes.prefix(Self.shownChanges)) { change in
                    let canUndo = preferences.settingsHistory.canUndo(change)
                    SettingsRow(change.title, detail: L10n.format("%@ · %@", change.page.title, Format.shortTime(date: change.date)),
                                isAvailable: canUndo) {
                        Button(L10n.text("Undo")) { onUndo(change) }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(!canUndo)
                            .help(canUndo ? "" : L10n.text("This setting has been changed again since."))
                            .accessibilityLabel(L10n.format("Undo %@", change.title))
                    }
                }
            }
        }
    }

    private func row(_ target: SettingsDestination, detail: String) -> some View {
        NavigationRow(title: target.title, detail: detail) { open(target) }.settingsNavigationRow()
    }

    private var garage: String {
        let vins = fleet.vehicles(orderedBy: preferences.garageVehicleOrder)
        guard !vins.isEmpty else { return L10n.text("No vehicle yet") }
        return vins.prefix(3).map { automationVehicleTitle($0, fleet: fleet, preferences: preferences) }.joined(separator: ", ")
    }

    private var alerts: String {
        guard preferences.features.contains(.notifications) else { return L10n.text("Off") }
        return L10n.format("%d alerts on", AlertPreset.choosable.filter { preferences[keyPath: $0.isEnabled] }.count)
    }

    private var automations: String {
        let running = preferences.scheduledCommands.filter(\.isEnabled).count
            + preferences.locationTriggers.filter(\.isEnabled).count
            + preferences.conditionTriggers.filter(\.isEnabled).count
            + (preferences.calendarPreconditioningEnabled ? 1 : 0)
        return running == 0 ? L10n.text("None running") : L10n.format("%d on", running)
    }

    private var rate: String {
        if preferences.electricityRatePolicy.isAutomatic {
            return L10n.format("%@ · %@", ElectricityRateMode.automatic.title, preferences.electricityPriceZone.title)
        }
        return L10n.format("%@/kWh", Format.currency(preferences.electricityPricePerKwh, symbol: preferences.currencySymbol, decimals: 2))
    }

    private var backup: String {
        SettingsSync.lastWritten(in: preferences.d).map { L10n.format("Saved %@", Format.dateTimeFormatter.string(from: $0)) }
            ?? L10n.text("Settings are only on this Mac")
    }
}
