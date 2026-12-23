import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Holds the automation rules until a chosen time, for every car or for one.
@MainActor
struct AutomationPauseCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot

    private var preferences: PreferencesStore { binder.preferences }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "pause.circle", title: L10n.text("Pause Automations"), color: HisingenTheme.chartAttention)
                Text(L10n.text("Actions that fall inside the pause are skipped, not run later. Rules keep their own switches. Commands you send yourself and planned charging still work."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                TimelineView(.everyMinute) { context in
                    VStack(alignment: .leading, spacing: 8) {
                        row(title: L10n.text("All vehicles"), pause: preferences.automationPauses.all, now: context.date) { pause in
                            write { $0.all = pause }
                        }
                        if vins.count > 1 {
                            ForEach(vins, id: \.self) { vin in
                                row(title: vehicleTitle(vin), pause: preferences.automationPauses.vehicles[vin], now: context.date) { pause in
                                    write { $0.vehicles[vin] = pause }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private func row(title: String, pause: AutomationPause?, now: Date, set: @escaping (AutomationPause?) -> Void) -> some View {
        let active = pause.flatMap { $0.contains(now) ? $0 : nil }
        return HStack(spacing: 8) {
            Toggle(title, isOn: Binding(get: { active != nil }, set: { on in
                // Ending a pause keeps its start, so an action it already covered is not run late.
                set(on ? AutomationPause(from: Date(), until: Self.defaultEnd(after: Date())) : pause.map { .init(from: $0.from, until: Date()) })
            }))
            .toggleStyle(.switch)
            .controlSize(.mini)
            .hisType(.caption)
            Spacer(minLength: 0)
            if let active {
                DatePicker(L10n.text("Resumes"), selection: Binding(
                    get: { active.until }, set: { set(AutomationPause(from: active.from, until: $0)) }),
                    in: Date()..., displayedComponents: [.date, .hourAndMinute])
                    .controlSize(.small)
                    .hisType(.caption)
                    .fixedSize()
                    .accessibilityLabel(L10n.format("Resumes: %@", title))
            }
        }
    }

    /// Midnight a week ahead: a holiday is measured in days.
    private static func defaultEnd(after date: Date) -> Date {
        let calendar = Calendar.current
        return calendar.date(byAdding: .day, value: 7, to: calendar.startOfDay(for: date)) ?? date.addingTimeInterval(7 * 86_400)
    }

    private var vins: [String] {
        fleet.vehicles(orderedBy: preferences.garageVehicleOrder).map(\.normalizedVIN).filter { !$0.isEmpty }
    }

    private func vehicleTitle(_ vin: String) -> String {
        let identity = fleet.snapshot(for: vin)?.identity
        return preferences.formattedVehicleTitle(
            vin: vin, modelName: identity?.modelName, modelYear: identity?.modelYear,
            registrationNo: identity?.registrationNo,
            fallbackBrand: VehicleBrand.allCases.first { preferences.knownVINs(for: $0).contains(vin) })
    }

    private func write(_ change: (inout AutomationPauses) -> Void) {
        var pauses = preferences.automationPauses
        change(&pauses)
        preferences.automationPauses = pauses
        binder.bump()
    }
}
