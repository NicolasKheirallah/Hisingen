import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Menu Bar & Panel → Menu Bar: what the item shows, previewed with the reader's own car.
@MainActor
struct SettingsMenuBarCard: View {
    let state: VehicleState?
    let binder: PreferenceBinder

    private var preferences: PreferencesStore { binder.preferences }

    var body: some View {
        SettingsCard(L10n.text("Menu Bar")) {
            preview
            SettingsPickerRow(L10n.text("Menu bar display"), selection: binder(\.menuBarStyle, .presentation),
                              options: MenuBarStyle.allCases) { $0.title }
            if preferences.menuBarStyle == .custom { builder.transition(.hisDrop) }
            SettingsToggleRow(L10n.text("Color the menu bar icon"),
                              detail: L10n.text("Color icon green while charging and orange below 20%"),
                              isOn: binder(\.tintMenuBarIcon, .presentation))
        }
        .hisAnimation(Motion.layout, value: preferences.menuBarStyle)
    }

    // MARK: Builder

    private var builder: some View {
        VStack(alignment: .leading, spacing: 0) {
            list(L10n.text("While parked"), id: "idle", \.idle, offered: MenuBarItem.allCases.filter { !$0.needsCharging })
            list(L10n.text("While charging"), id: "charging", \.charging, offered: MenuBarItem.allCases)
            SettingsToggleRow(L10n.text("Show the lock"), detail: L10n.text("In front of the text, when the car reports it."),
                              isOn: Binding(get: { preferences.menuBarLayout.showsLock }, set: { value in change { $0.showsLock = value } }))
        }
    }

    private func list(_ title: String, id: String, _ path: WritableKeyPath<MenuBarLayout, [MenuBarItem]>,
                      offered: [MenuBarItem]) -> some View {
        let items = preferences.menuBarLayout[keyPath: path]
        let rest = offered.filter { !items.contains($0) }
        return VStack(alignment: .leading, spacing: 0) {
            SettingsRow(title, detail: items.isEmpty ? L10n.text("Only the icon.") : nil) {
                SettingsMenu(L10n.text("Add"), name: L10n.format("%@: %@", title, L10n.text("Add"))) {
                    ForEach(rest, id: \.self) { item in
                        Button(Self.title(item)) { change { $0[keyPath: path].append(item) } }
                    }
                }
                .disabled(rest.isEmpty)
            }
            SettingsReorderList(id: id, items: items, title: Self.title, onRemove: { item in
                change { $0[keyPath: path].removeAll { $0 == item } }
            }, onReorder: { updated in change { $0[keyPath: path] = updated } })
                .padding(.leading, SettingsMetrics.dependentInset)
        }
    }

    private func change(_ edit: (inout MenuBarLayout) -> Void) {
        var layout = preferences.menuBarLayout
        edit(&layout)
        preferences.menuBarLayout = layout
        binder.bump()
        binder.notify(.presentation)
    }

    static func title(_ item: MenuBarItem) -> String {
        switch item {
        case .battery: L10n.text("Battery")
        case .range: L10n.text("Range")
        case .chargeLimit: L10n.text("Charge Limit")
        case .timeLeft: L10n.text("Time left")
        case .power: L10n.text("Charging power")
        }
    }

    // MARK: Preview

    /// The three moments the item looks different in. Battery and range are the car's own while
    /// parked when it has reported them.
    private var preview: some View {
        HStack(alignment: .top, spacing: 8) {
            moment(L10n.text("Parked"), Self.sample(state, battery: state?.energy.batteryPercentage ?? 72,
                                                    rangeKm: state?.energy.rangeKm ?? 310, charging: false))
            moment(L10n.text("Charging"), Self.sample(state, battery: 82, rangeKm: 348, charging: true))
            moment(L10n.text("Low battery"), Self.sample(state, battery: 14, rangeKm: 58, charging: false))
        }
        .padding(.vertical, 8)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.text("Preview"))
    }

    private func moment(_ title: String, _ sample: VehicleState) -> some View {
        let text = Format.barTitle(for: sample, style: preferences.menuBarStyle, unit: preferences.distanceUnit,
                                   layout: preferences.menuBarLayout)
        let isLow = sample.batteryLevel == .low || (sample.energy.batteryPercentage ?? 100) < 20
        let tint = sample.isCharging ? HisingenTheme.semanticGood : isLow ? HisingenTheme.semanticWarning : HisingenTheme.ink
        return VStack(alignment: .leading, spacing: 6) {
            Text(title).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            HStack(spacing: 4) {
                Image(nsImage: MenuBarGlyphImageProvider.shared.image(
                    for: sample.isCharging ? .charging : .normal, level: sample.energy.batteryPercentage))
                    .renderingMode(.template)
                    .foregroundStyle(preferences.tintMenuBarIcon ? tint : HisingenTheme.ink)
                if Format.barShowsLock(style: preferences.menuBarStyle, layout: preferences.menuBarLayout),
                   let lock = Format.lockStatusSymbol(for: sample) {
                    HisSymbol(lock).hisType(.label)
                }
                Text(text).hisType(.label, weight: .medium).monospacedDigit().lineLimit(1).minimumScaleFactor(0.8)
            }
            .foregroundStyle(HisingenTheme.ink)
            .padding(.horizontal, 10)
            .frame(maxWidth: .infinity, minHeight: 30, alignment: .leading)
            .background(HisingenTheme.palette.studioFill)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue(text)
    }

    static func sample(_ state: VehicleState?, battery: Double, rangeKm: Int, charging: Bool) -> VehicleState {
        VehicleState(
            energy: EnergyAndChargingSnapshot(
                batteryPercentage: battery, rangeKm: rangeKm, chargingState: charging ? .charging : .idle,
                estimatedTimeToFullMinutes: charging ? 102 : nil, targetPercentage: state?.energy.targetPercentage ?? 90,
                powerWatts: charging ? 7_200 : nil, currentAmps: charging ? 16 : nil, voltageVolts: charging ? 230 : nil,
                type: .ac, connection: charging ? .connected : .disconnected),
            identity: VehicleIdentitySnapshot(availability: .available, modelName: state?.identity.modelName, modelYear: nil, vin: ""),
            maintenance: MaintenanceAndHealthSnapshot(odometerKm: nil),
            freshness: SnapshotFreshness(fetchedAt: Date(), vehicleReportedAt: Date()),
            exteriorStatus: ExteriorSnapshot(openings: [], isLocked: true, alarmTriggered: false))
    }
}
