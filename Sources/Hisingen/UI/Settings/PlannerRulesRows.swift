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
                detail: L10n.text("Finish charging before this time each day. If no cheap window finishes in time, charging starts as late as it can and still be done, even above your household cap.")) {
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

    private func change(_ edit: (PreferencesStore) -> Void) {
        edit(prefs)
        binder.bump()
        binder.notify(.features)
    }
}
