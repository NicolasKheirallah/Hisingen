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

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            row(L10n.text("Ready By"),
                detail: prefs.plannerCapIsStrict && prefs.demandPlanCapKw > 0
                ? L10n.text("Finish charging before this time each day, as far as your household cap allows.")
                : L10n.text("Finish charging before this time each day. If no cheap window finishes in time, charging starts as late as it can and still be done, even above your household cap.")) {
                HStack(spacing: 8) {
                    if let minute = prefs.plannerReadyByMinute {
                        ClockTimePicker(label: L10n.text("Ready By"), minuteOfDay: Binding(
                            get: { minute }, set: { picked in change { $0.plannerReadyByMinute = picked } }))
                    }
                    Toggle("", isOn: Binding(
                        get: { prefs.plannerReadyByMinute != nil },
                        set: { on in change { $0.plannerReadyByMinute = on ? Self.defaultReadyBy : nil } }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Ready By"))
                }
            }
            if prefs.plannerReadyByMinute != nil {
                DisclosureGroup(L10n.text("Different times by weekday")) {
                    VStack(spacing: 6) {
                        ForEach(weekdays, id: \.self) { weekdayRow($0) }
                    }
                    .padding(.top, 4)
                }
                .hisType(.caption)
            }
            if prefs.demandPlanCapKw > 0 {
                Divider().opacity(HisingenTheme.dividerOpacity)
                row(L10n.text("When the Cap and Ready By Conflict"),
                    detail: L10n.text("With the cap first, charging stays inside your household cap, also below your minimum charge, and the planner shows what will be missing.")) {
                    Picker("", selection: Binding(
                        get: { prefs.plannerCapIsStrict },
                        set: { strict in change { $0.plannerCapIsStrict = strict } }
                    )) {
                        Text(L10n.text("Ready By first")).tag(false)
                        Text(L10n.text("Household cap first")).tag(true)
                    }
                    .labelsHidden()
                    .controlSize(.small)
                    .frame(maxWidth: 180)
                    .accessibilityLabel(L10n.text("When the Cap and Ready By Conflict"))
                }
            }
            if prefs.plannerReadyByMinute != nil {
                Divider().opacity(HisingenTheme.dividerOpacity)
                row(L10n.text("Last Start Warning"),
                    detail: L10n.text("Notifies you once when the last start that still meets Ready By is near. It changes no limit.")) {
                    Toggle("", isOn: Binding(
                        get: { prefs.notifyPlannerLastStart },
                        set: { on in change { $0.notifyPlannerLastStart = on } }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Last Start Warning"))
                }
            }
            if prefs.plannerReadyByMinute != nil {
                Divider().opacity(HisingenTheme.dividerOpacity)
                row(L10n.text("Cold Mornings"),
                    detail: L10n.text("When the forecast at departure is below freezing, finish close to it and show what that costs extra. Needs vehicle weather.")) {
                    Toggle("", isOn: Binding(
                        get: { prefs.plannerFinishLateWhenCold },
                        set: { on in change { $0.plannerFinishLateWhenCold = on } }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Cold Mornings"))
                }
            }
            Divider().opacity(HisingenTheme.dividerOpacity)
            row(L10n.text("Below-zero Prices"),
                detail: L10n.text("While the total price is below zero, raise the car's charge limit to this and put it back afterwards. Needs Tibber and your network fee.")) {
                Picker("", selection: Binding(
                    get: { prefs.plannerNegativePriceTarget },
                    set: { level in change { $0.plannerNegativePriceTarget = level } }
                )) {
                    Text(L10n.text("Off")).tag(0)
                    ForEach([80, 90, 100], id: \.self) { Text(Format.percent(Double($0))).tag($0) }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 110)
                .accessibilityLabel(L10n.text("Below-zero Prices"))
            }
            Divider().opacity(HisingenTheme.dividerOpacity)
            row(L10n.text("Minimum Charge"),
                detail: L10n.text("Below this level the car charges at once, at any price. The rest waits for a cheap window.")) {
                Picker("", selection: Binding(
                    get: { prefs.plannerMinimumPercentage },
                    set: { level in change { $0.plannerMinimumPercentage = level } }
                )) {
                    Text(L10n.text("Off")).tag(0)
                    ForEach([20, 30, 40, 50, 60], id: \.self) { Text(Format.percent(Double($0))).tag($0) }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 100)
                .accessibilityLabel(L10n.text("Minimum Charge"))
            }
            Divider().opacity(HisingenTheme.dividerOpacity)
            row(L10n.text("Split Charging"),
                detail: L10n.text("Use up to three separate cheap windows of at least an hour each, when that costs less than one long window.")) {
                Toggle("", isOn: Binding(
                    get: { prefs.plannerSplitsWindows },
                    set: { on in change { $0.plannerSplitsWindows = on } }
                ))
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .accessibilityLabel(L10n.text("Split Charging"))
            }
        }
    }

    private func row(_ title: String, detail: String, @ViewBuilder control: () -> some View) -> some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(title).hisType(.body, weight: .medium)
                Text(detail)
                    .hisType(.caption)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            control()
        }
    }

    private var weekdays: [Int] {
        let first = Calendar.current.firstWeekday
        return (0..<7).map { (first - 1 + $0) % 7 + 1 }
    }

    private func weekdayRow(_ weekday: Int) -> some View {
        let name = Calendar.current.standaloneWeekdaySymbols[weekday - 1]
        let minute = prefs.plannerWeekdayReadyBy[weekday]
        return HStack {
            Text(name)
            Spacer()
            if let minute, minute >= 0 {
                ClockTimePicker(label: name, minuteOfDay: Binding(
                    get: { minute }, set: { picked in change { $0.plannerWeekdayReadyBy[weekday] = picked } }))
            }
            Picker("", selection: Binding(
                get: { minute.map { $0 < 0 ? -1 : 1 } ?? 0 },
                set: { choice in
                    change {
                        $0.plannerWeekdayReadyBy[weekday] = choice == 0 ? nil
                            : (choice < 0 ? -1 : $0.plannerReadyByMinute ?? Self.defaultReadyBy)
                    }
                }
            )) {
                Text(L10n.text("Daily time")).tag(0)
                Text(L10n.text("Other time")).tag(1)
                Text(L10n.text("No departure")).tag(-1)
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(maxWidth: 150)
            .accessibilityLabel(name)
        }
    }

    private func change(_ edit: (PreferencesStore) -> Void) {
        edit(prefs)
        binder.bump()
        binder.notify(.features)
    }
}
