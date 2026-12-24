import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsChargingPlannerCard: View {
    let binder: PreferenceBinder
    var onOpenAutomation: (() -> Void)?

    private var prefs: PreferencesStore { binder.preferences }

    private var powerChoices: [Double] {
        let presets = [3.7, 7.4, 11.0, 22.0]
        let current = prefs.electricityChargerPowerKw
        return presets.contains(current) ? presets : (presets + [current]).sorted()
    }

    var body: some View {
        SettingsCard(L10n.text("Charging Planner")) {
            SettingsFeatureToggleRow(
                binder: binder, feature: .smartChargingPlanner, title: "Smart charging planner",
                detail: "Show the cheapest charging window to your charge limit")
            if prefs.features.contains(.smartChargingPlanner) {
                SettingsPickerRow(L10n.text("Charging Power"), detail: L10n.text("Used to estimate how many charging hours are needed"),
                                  selection: binder(\.electricityChargerPowerKw), options: powerChoices) { Format.powerKw($0) }
                PlannerRulesRows(binder: binder)
                SettingsSolarArrayRows(binder: binder)
                if prefs.canConfigureChargingPlanner, let onOpenAutomation {
                    NavigationRow(title: L10n.text("Open Plan Automations"), action: onOpenAutomation).settingsNavigationRow()
                }
            }
        }
        .hisAnimation(Motion.layout, value: prefs.features.contains(.smartChargingPlanner))
    }
}

@MainActor
struct PlannerAutoStartControl: View {
    let binder: PreferenceBinder
    /// Whether the car takes start commands from Hisingen, where the caller knows.
    var carAcceptsStart: Bool?

    @Environment(\.homeCharging) private var homeCharging

    @State private var showAutoStartConfirmation = false

    private var prefs: PreferencesStore { binder.preferences }

    private var vin: String { prefs.plannerTargetVIN ?? prefs.vin }

    private var homeAssistantRunsPlan: Bool { homeCharging?.ownsPlan(for: vin) == true }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsToggleRow(
                L10n.text("Auto-Start Charging in the Window"),
                detail: homeAssistantRunsPlan
                    ? nil : L10n.text("This Mac must be awake with Hisingen open when each window starts and ends."),
                info: L10n.text("When the planned window opens, Hisingen sends the same start-charging command as the Controls tab, only while the vehicle is plugged in and below its charge limit. Requires the Charging Controls feature."),
                isOn: Binding(
                    get: { prefs.plannerAutoStartEnabled },
                    set: { enabled in
                        if enabled { showAutoStartConfirmation = true } else { setAutoStart(false) }
                    }))
            if let homeCharging, !vin.isEmpty {
                PlannerExecutorRow(binder: binder, model: homeCharging, vin: vin, carAcceptsStart: carAcceptsStart)
                if prefs.plannerAutoStartEnabled {
                    PlannerSendToHomeRow(model: homeCharging, vin: vin)
                }
            }
            if prefs.plannerAutoStartEnabled, !homeAssistantRunsPlan, prefs.plannerExecutor(for: vin) == .vehicle {
                SettingsNote(L10n.text("At the end, Hisingen asks the car to resume its schedule. Charging may continue."))
                    .padding(.vertical, 6)
            }
            if let homeCharging, !vin.isEmpty {
                PlannerResultList(ledger: homeCharging.database.chargingPlans, vin: vin,
                                  chargers: homeCharging.pairings)
            }
            SettingsToggleRow(
                L10n.text("Keep the Mac Awake for the Window"),
                detail: prefs.plannerAutoStartEnabled
                    ? L10n.text("Off by default. Keeps this Mac awake while a window is waiting or running; it cannot wake a sleeping Mac.")
                    : L10n.text("Turn on Auto-Start Charging in the Window to use this."),
                info: L10n.text("Holds a sleep assertion until the planned window ends, so Hisingen can send the start and stop commands. It cannot wake a Mac that is already asleep."),
                isDependent: true, isAvailable: prefs.plannerAutoStartEnabled,
                isOn: binder(\.plannerKeepAwakeEnabled))
        }
        .confirmationDialog(
            L10n.text("Allow automatic charging commands?"),
            isPresented: $showAutoStartConfirmation,
            titleVisibility: .visible
        ) {
            Button(L10n.text("Allow Auto-Start")) { setAutoStart(true) }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Hisingen will send a start-charging command without another prompt when the planned cheap-price window opens, but only while the vehicle is plugged in and below its charge limit."))
        }
    }

    private func setAutoStart(_ isOn: Bool) {
        prefs.plannerAutoStartEnabled = isOn
        binder.bump()
        binder.notify(.features)
    }
}
