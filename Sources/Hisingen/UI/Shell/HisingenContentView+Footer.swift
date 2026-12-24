import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The panel's last row: which car, how old the data is, and the refresh.
extension HisingenContentView {
    var otherBrand: VehicleBrand { preferences.activeBrand == .polestar ? .volvo : .polestar }
    var otherBrandResumable: Bool { preferences.hasResumableSession(for: otherBrand) }


    func otherBrandMenuLabel() -> String {
        let name = preferences.lastVehicleLabel(for: otherBrand)
        let vin = preferences.vin(for: otherBrand)
        if !vin.isEmpty, let battery = fleet.snapshot(for: vin)?.energy.batteryPercentage {
            return L10n.format("Switch to %@ (%@)…", otherBrand.displayName, "\(name) · \(Format.percent(battery))")
        }
        return L10n.format("Switch to %@ (%@)…", otherBrand.displayName, name)
    }

    var vehicleSwitcher: some View {
        let entries = VehicleMenuEntry.entries(fleet: fleet, activeVin: activeVin, preferences: preferences)
        let listsOtherBrand = fleet.vehicles.contains { fleet.snapshot(for: $0)?.model.brand == otherBrand }
        return VehicleSwitcherMenu(
            entries: entries,
            currentTitle: (activeVin ?? cars.first?.vin).map {
                VehicleMenuEntry.name(vin: $0, fleet: fleet, preferences: preferences)
            } ?? preferences.activeBrand.displayName,
            otherBrand: otherBrandResumable && !listsOtherBrand
                ? (otherBrandMenuLabel(), { onSettingsChanged(.switchToBrand(otherBrand)) }) : nil,
            onSelect: onSelectCar,
            onManage: { select(.settings) }
        )
    }

    /// Now already draws the car chips above the figures. When they reach every car the footer menu
    /// would be a second switcher for the same job, so it steps aside; it stays on the other tabs,
    /// and wherever the garage holds cars or a signed-in brand the chips do not list.
    var stripCoversSwitching: Bool {
        currentTab == .vehicle
            && TabLayout.resolve(tabComposition, for: .vehicle).draws(.vehicleSwitcher)
            && cars.count > 1 && fleet.vehicles.count <= cars.count && !otherBrandResumable
    }

    var panelRefresh: PanelRefreshAction {
        PanelRefreshAction(
            blockedReason: PanelRefreshStatus(signInRequired: signInRequired, diagnostics: diagnostics).reason(at: Date()),
            isRefreshing: diagnostics?.refreshInProgress == true,
            perform: onRefresh
        )
    }

    var footerBar: some View {
        HStack(spacing: 8) {
            if (fleet.vehicles.count > 1 || otherBrandResumable) && !stripCoversSwitching {
                vehicleSwitcher
            }
            if currentTab != .vehicle || !TabLayout.resolve(tabComposition, for: .vehicle).draws(.vehicleHero),
               let fetchedAt = state?.freshness.fetchedAt, state?.hasOldData() == false {
                TimelineView(.periodic(from: fetchedAt, by: 60)) { context in
                    Text(L10n.format("Checked %@", Format.relativeAge(since: fetchedAt, now: context.date)))
                }
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .help(L10n.format("Checked %@", Format.dateTimeFormatter.string(from: fetchedAt)))
            }
            if diagnostics?.liveStreamConnected == true {
                HStack(spacing: 3) {
                    Image(systemName: "dot.radiowaves.left.and.right")
                    Text(L10n.text("Live"))
                }
                .hisType(.micro, weight: .semibold)
                .foregroundStyle(HisingenTheme.semanticGood)
                .help(L10n.text("Connected to the Polestar server stream. Battery and exterior changes are applied as the provider sends them; scheduled polling remains as a reliability fallback."))
                .accessibilityLabel(L10n.text("Live vehicle stream connected"))
            } else if diagnostics?.liveStreamNeedsAuthorization == true {
                // Parked, not backing off: no reconnect can succeed until the user signs in, so
                // this must not read as the "reconnecting" state beside it.
                Image(systemName: "person.badge.key")
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.semanticWarning)
                    .help(L10n.text("Sign in to Polestar first"))
                    .accessibilityLabel(L10n.text("Sign in to Polestar first"))
            } else if let retryAt = diagnostics?.liveStreamRetryAt {
                Image(systemName: "dot.radiowaves.left.and.right")
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .help(L10n.format("Live updates are paused. Trying again at %@. Regular refreshes continue.", Format.timeFormatter.string(from: retryAt)))
                    .accessibilityLabel(L10n.text("Live vehicle stream reconnecting"))
            }
            Spacer()
            if let updateVersion, preferences.features.contains(.updateChecks) {
                Button {
                    onOpenUpdate()
                } label: {
                    Text(L10n.format("Update to v%@", updateVersion))
                        .hisType(.label, weight: .medium)
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .transition(.hisPop)
            }
            // No idle "Check for Updates" glyph here: beside Refresh it read as a second refresh
            // button. Checking lives in the status item's menu and Settings → Updates; the
            // footer speaks only when an update is actually available.
            let status = PanelRefreshStatus(signInRequired: signInRequired, diagnostics: diagnostics)
            TimelineView(.explicit(status.updates)) { context in
                let reason = status.reason(at: context.date)
                Button {
                    NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
                    refreshRequest += 1
                    onRefresh()
                } label: {
                    RefreshGlyph(isRefreshing: diagnostics?.refreshInProgress == true, request: refreshRequest)
                        .hisType(.body, weight: .medium)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .frame(width: 28, height: 28)
                }
                .buttonStyle(.pressable)
                .help(reason ?? L10n.text("Refresh Telemetry (⌘R)"))
                .accessibilityLabel(L10n.text("Refresh Telemetry"))
                .keyboardShortcut("r", modifiers: .command)
                .accessibilityHint(reason ?? "")
                .disabled(reason != nil)
            }

        }
        .padding(.horizontal, HisingenTheme.sectionSpacing + HisingenTheme.cardPadding)
        .padding(.vertical, 5)
        .overlay(alignment: .top) { PanelRule() }
        .hisAnimation(Motion.stateChange, value: updateVersion)
        // The footer is the last focus section: it is the last row of the panel.
        .focusSection()
    }
}
