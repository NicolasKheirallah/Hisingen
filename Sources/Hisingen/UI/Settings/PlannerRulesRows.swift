import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What the planner must respect besides price: when the car should be ready, the level it always
/// keeps, and whether charging may be split. The planner card and auto-start both follow it.
@MainActor
struct PlannerRulesRows: View {
    let binder: PreferenceBinder

    private var prefs: PreferencesStore { binder.preferences }
    private static let defaultReadyBy = 7 * 60

    @ViewBuilder
    var body: some View {
        SettingsToggleRow(
            L10n.text("Ready By"),
            detail: L10n.text("Finish charging before this time each day. If no cheap window finishes in time, charging starts as late as it can and still be done, even above your household cap."),
            isOn: Binding(
                get: { prefs.plannerReadyByMinute != nil },
                set: { on in change { $0.plannerReadyByMinute = on ? Self.defaultReadyBy : nil } })
        ) {
            if let minute = prefs.plannerReadyByMinute {
                ClockTimePicker(label: L10n.text("Ready By"), minuteOfDay: Binding(
                    get: { minute },
                    // The field can save once more while the switch that hides it is turned off.
                    set: { picked in if prefs.plannerReadyByMinute != nil { change { $0.plannerReadyByMinute = picked } } }))
            }
        }
        SettingsPickerRow(
            L10n.text("Minimum charge"),
            detail: L10n.text("Below this level the car charges at once, at any price. The rest waits for a cheap window."),
            selection: Binding(
                get: { prefs.plannerMinimumPercentage },
                set: { level in change { $0.plannerMinimumPercentage = level } }),
            options: [0, 20, 30, 40, 50, 60]) { $0 == 0 ? L10n.text("Off") : Format.percent(Double($0)) }
        SettingsToggleRow(
            L10n.text("Split Charging"),
            detail: L10n.text("Use up to three separate cheap windows of at least an hour each, when that costs less than one long window."),
            isOn: Binding(get: { prefs.plannerSplitsWindows }, set: { on in change { $0.plannerSplitsWindows = on } }))
    }

    private func change(_ edit: (PreferencesStore) -> Void) {
        edit(prefs)
        binder.bump()
        binder.notify(.features)
    }
}
