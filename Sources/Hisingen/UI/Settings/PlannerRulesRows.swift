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
            detail: prefs.plannerCapIsStrict && prefs.demandPlanCapKw > 0
                ? L10n.text("Finish charging before this time each day, as far as your household cap allows.")
                : L10n.text("Finish charging before this time each day. If no cheap window finishes in time, charging starts as late as it can and still be done, even above your household cap."),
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
        if prefs.plannerReadyByMinute != nil { departureRows }
        if prefs.demandPlanCapKw > 0 {
            SettingsPickerRow(
                L10n.text("When the Cap and Ready By Conflict"),
                detail: L10n.text("With the cap first, charging stays inside your household cap, also below your minimum charge, and the planner shows what will be missing."),
                selection: Binding(
                    get: { prefs.plannerCapIsStrict },
                    set: { strict in change { $0.plannerCapIsStrict = strict } }),
                options: [false, true]) { $0 ? L10n.text("Household cap first") : L10n.text("Ready By first") }
        }
        SettingsPickerRow(
            L10n.text("Below-zero Prices"),
            detail: L10n.text("While the total price is below zero, raise the car's charge limit to this and put it back afterwards. Needs Tibber and your network fee."),
            selection: Binding(
                get: { prefs.plannerNegativePriceTarget },
                set: { level in change { $0.plannerNegativePriceTarget = level } }),
            options: [0, 80, 90, 100]) { $0 == 0 ? L10n.text("Off") : Format.percent(Double($0)) }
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

    /// What only means something once the car has a time to be ready by.
    @ViewBuilder
    private var departureRows: some View {
        DisclosureGroup(L10n.text("Different times by weekday")) {
            VStack(spacing: 0) {
                ForEach(weekdays, id: \.self) { weekdayRow($0) }
            }
            .padding(.top, 4)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body)
        .padding(.leading, SettingsMetrics.dependentInset)
        .padding(.vertical, SettingsMetrics.rowPadding)
        SettingsToggleRow(
            L10n.text("Last Start Warning"),
            detail: L10n.text("Notifies you once when the last start that still meets Ready By is near. It changes no limit."),
            isDependent: true,
            isOn: Binding(get: { prefs.notifyPlannerLastStart }, set: { on in change { $0.notifyPlannerLastStart = on } }))
        SettingsToggleRow(
            L10n.text("Cold Mornings"),
            detail: L10n.text("When the forecast at departure is below freezing, finish close to it and show what that costs extra. Needs vehicle weather."),
            isDependent: true,
            isOn: Binding(get: { prefs.plannerFinishLateWhenCold }, set: { on in change { $0.plannerFinishLateWhenCold = on } }))
    }

    private var weekdays: [Int] {
        let first = Calendar.current.firstWeekday
        return (0..<7).map { (first - 1 + $0) % 7 + 1 }
    }

    private enum WeekdayChoice: Hashable { case daily, other, none }

    private func weekdayRow(_ weekday: Int) -> some View {
        var calendar = Calendar.current
        calendar.locale = L10n.displayLocale
        let name = calendar.standaloneWeekdaySymbols[weekday - 1]
        let minute = prefs.plannerWeekdayReadyBy[weekday]
        return SettingsRow(name) {
            HStack(spacing: 8) {
                if let minute, minute >= 0 {
                    ClockTimePicker(label: name, minuteOfDay: Binding(
                        get: { minute },
                        // The field can save once more while the choice that hides it is made.
                        set: { picked in
                            guard let current = prefs.plannerWeekdayReadyBy[weekday], current >= 0 else { return }
                            change { $0.plannerWeekdayReadyBy[weekday] = picked }
                        }))
                }
                SettingsMenuPicker(name, selection: Binding(
                    get: { minute.map { $0 < 0 ? .none : .other } ?? .daily },
                    set: { (choice: WeekdayChoice) in
                        change {
                            $0.plannerWeekdayReadyBy[weekday] = switch choice {
                            case .daily: nil
                            case .none: -1
                            case .other: $0.plannerReadyByMinute ?? Self.defaultReadyBy
                            }
                        }
                    }), options: [.daily, .other, .none]) { choice in
                    switch choice {
                    case .daily: L10n.text("Daily time")
                    case .other: L10n.text("Other time")
                    case .none: L10n.text("No departure")
                    }
                }
            }
        }
    }

    private func change(_ edit: (PreferencesStore) -> Void) {
        edit(prefs)
        binder.bump()
        binder.notify(.features)
    }
}
