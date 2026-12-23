import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Names the one device that gets the planner's commands, and lets the reader change it.
@MainActor
struct PlannerExecutorRow: View {
    let binder: PreferenceBinder
    @ObservedObject var model: HomeChargingModel
    let vin: String
    var carAcceptsStart: Bool?

    @State private var pending: PlannerExecutor?

    private var prefs: PreferencesStore { binder.preferences }
    private var chosen: PlannerExecutor { prefs.plannerExecutor(for: vin) }
    private var chargers: [HomeChargingPairing] { model.plannerChargers(for: vin) }

    private var choices: [PlannerExecutor] {
        let available = [PlannerExecutor.vehicle] + chargers.map { .charger(identity: $0.identity) }
        return available.contains(chosen) ? available : available + [chosen]
    }

    static func name(_ executor: PlannerExecutor, chargers: [HomeChargingPairing]) -> String {
        guard case .charger(let identity) = executor else { return L10n.text("Car") }
        return chargers.first { $0.identity == identity }?.chargerName ?? L10n.text("Charger not available")
    }

    static func explanation(_ executor: PlannerExecutor, chargers: [HomeChargingPairing], carAcceptsStart: Bool?) -> String {
        switch executor {
        case .vehicle:
            if carAcceptsStart == false {
                return chargers.isEmpty
                    ? L10n.text("This car does not accept start commands from Hisingen.")
                    : L10n.text("This car does not accept start commands from Hisingen. Choose the charger instead.")
            }
            return L10n.text("This Mac sends the commands to the car. The charger gets none.")
        case .charger(let identity):
            guard let charger = chargers.first(where: { $0.identity == identity }) else {
                return L10n.text("The chosen charger is not paired with this car alone.")
            }
            return L10n.format("This Mac starts and pauses %@. The car gets no commands from the planner.", charger.chargerName)
        }
    }

    /// With auto-start on, the planner moves only after the new device is read back and the previous
    /// one has nothing running. With it off, no commands are sent, so the choice applies at once.
    static func choose(_ executor: PlannerExecutor, for vin: String, preferences: PreferencesStore, now: Date) {
        if preferences.plannerAutoStartEnabled, executor != preferences.plannerExecutor(for: vin) {
            preferences.setPlannerHandover(PlanHandover(target: executor, requestedAt: now), for: vin)
        } else {
            preferences.setPlannerHandover(nil, for: vin)
            if !preferences.plannerAutoStartEnabled { preferences.setPlannerExecutor(executor, for: vin) }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            picker
            TimelineView(.periodic(from: .now, by: 5)) { context in
                VStack(alignment: .leading, spacing: 6) {
                    handoverStatus(now: context.date)
                    unconfirmedStopStatus
                }
            }
        }
    }

    @ViewBuilder
    private func handoverStatus(now: Date) -> some View {
        if let handover = prefs.plannerHandover(for: vin) {
            let timedOut = now.timeIntervalSince(handover.requestedAt) >= PlanHandover.timeout
            note(L10n.format("Moving to %@. %@ keeps the plan until it is safe.",
                             Self.name(handover.target, chargers: chargers), Self.name(chosen, chargers: chargers)))
            if timedOut { note(L10n.text("The move has not completed. Keep the current device or switch anyway.")) }
            HStack {
                Button(L10n.format("Keep %@", Self.name(chosen, chargers: chargers))) {
                    apply { prefs.setPlannerHandover(nil, for: vin) }
                }
                .buttonStyle(.hisSecondary)
                if timedOut {
                    Button(L10n.text("Switch anyway")) {
                        apply {
                            prefs.setPlannerExecutor(handover.target, for: vin)
                            prefs.setPlannerHandover(nil, for: vin)
                        }
                    }
                    .buttonStyle(.hisSecondary)
                }
            }
        }
    }

    @ViewBuilder
    private var unconfirmedStopStatus: some View {
        if prefs.unconfirmedPlannerStop(for: vin) != nil {
            note(L10n.text("This Mac slept past the end of a charging window. No new start is sent until the car reports that it stopped, or you confirm it."))
            Button(L10n.text("I have checked the car")) {
                apply { prefs.setUnconfirmedPlannerStop(nil, for: vin) }
            }
            .buttonStyle(.hisSecondary)
        }
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .hisType(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func apply(_ change: () -> Void) {
        change()
        binder.bump()
        binder.notify(.features)
    }

    @ViewBuilder
    private var picker: some View {
        if model.ownsPlan(for: vin) {
            row {
                Text(L10n.text("Home Assistant")).hisType(.body)
            } detail: {
                L10n.text("Home Assistant runs the current plan, also while this Mac sleeps.")
            }
        } else if choices.count > 1 {
            row {
                Picker("", selection: Binding(get: { chosen }, set: { if $0 != chosen { pending = $0 } })) {
                    ForEach(choices, id: \.self) { Text(Self.name($0, chargers: chargers)).tag($0) }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 180)
                .accessibilityLabel(L10n.text("Planner Controls"))
            } detail: {
                Self.explanation(chosen, chargers: chargers, carAcceptsStart: carAcceptsStart)
            }
            .confirmationDialog(
                L10n.format("Send planned charging commands to %@?", pending.map { Self.name($0, chargers: chargers) } ?? ""),
                isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }),
                titleVisibility: .visible,
                presenting: pending
            ) { executor in
                Button(L10n.format("Use %@", Self.name(executor, chargers: chargers))) {
                    Self.choose(executor, for: vin, preferences: prefs, now: Date())
                    binder.bump()
                    binder.notify(.features)
                }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: { executor in
                Text(Self.explanation(executor, chargers: chargers, carAcceptsStart: carAcceptsStart)
                     + " " + L10n.text("A window that is already running ends on the device that started it."))
            }
        } else if carAcceptsStart == false {
            Text(Self.explanation(.vehicle, chargers: [], carAcceptsStart: false))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func row<Trailing: View>(@ViewBuilder trailing: () -> Trailing, detail: () -> String) -> some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Planner Controls")).hisType(.body, weight: .medium)
                Text(detail())
                    .hisType(.caption)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            trailing()
        }
    }
}
