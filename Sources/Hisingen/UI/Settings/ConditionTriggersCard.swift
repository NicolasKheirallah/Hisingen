import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Rules that wait for a change in the battery level, the cable or the electricity price.
@MainActor
struct ConditionTriggersCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot
    /// The currency of the price source, or `nil` while there is none to compare against.
    @State private var priceCurrency: String?

    private var preferences: PreferencesStore { binder.preferences }
    private var triggers: [ConditionTrigger] { preferences.conditionTriggers }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeaderWithAccessory(
                    heading: CardHeader(symbol: "bolt.badge.clock", title: L10n.text("Battery, Cable & Price"),
                                        color: HisingenTheme.chartAttention)
                ) {
                    Button(L10n.text("Add")) {
                        write(triggers + [ConditionTrigger(event: .batteryBelow, command: .startChargingOverride)])
                    }
                    .buttonStyle(.pressable)
                    .hisType(.caption, weight: .medium)
                    .help(L10n.text("Add condition trigger"))
                    .accessibilityLabel(L10n.text("Add condition trigger"))
                }
                Text(L10n.text("Runs once each time the reading changes to what you chose. Hisingen checks while it is running and this Mac is awake."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                if triggers.isEmpty {
                    Text(L10n.text("No battery, cable or price triggers yet."))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                } else {
                    ForEach(Array(triggers.enumerated()), id: \.element.id) { index, trigger in
                        if index > 0 { Divider().opacity(HisingenTheme.dividerOpacity) }
                        row(index: index, trigger: trigger)
                    }
                }
            }
        }
        .task {
            guard preferences.canConfigureChargingPlanner else { return }
            let resolved = await PlannerPriceProvider.shared.resolve(zone: preferences.electricityPriceZone)
            guard !Task.isCancelled, !resolved.points.isEmpty else { return }
            priceCurrency = resolved.readerCurrency
        }
    }

    private func row(index: Int, trigger: ConditionTrigger) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Toggle("", isOn: Binding(get: { trigger.isEnabled }, set: { on in mutate(index) { $0.isEnabled = on } }))
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .controlSize(.mini)
                    .accessibilityLabel(L10n.format("Enable %@", automationActionTitle(
                        command: trigger.command, routineID: trigger.routineID, routines: preferences.commandRoutines)))
                Picker("", selection: Binding(get: { trigger.event }, set: { event in
                    mutate(index) {
                        $0.event = event
                        if event.watchesPrice, let priceCurrency { $0.currency = priceCurrency }
                    }
                })) {
                    ForEach(events(including: trigger.event), id: \.self) { Text(Self.title($0)).tag($0) }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 170)
                .accessibilityLabel(L10n.text("Condition"))
                value(index: index, trigger: trigger)
                Spacer(minLength: 0)
                Button {
                    var updated = triggers
                    updated.remove(at: index)
                    write(updated)
                } label: {
                    Image(systemName: "trash")
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
                .buttonStyle(.pressable)
                .help(L10n.text("Delete"))
                .accessibilityLabel(L10n.text("Delete"))
            }
            automationActionMenu(command: trigger.command, routineID: trigger.routineID,
                                 routines: preferences.commandRoutines) { command, routineID in
                mutate(index) { $0.command = command; $0.routineID = routineID }
            }
            AutomationVehiclePicker(fleet: fleet, targetVIN: Binding(
                get: { trigger.targetVIN }, set: { vin in mutate(index) { $0.targetVIN = vin } }))
        }
    }

    @ViewBuilder
    private func value(index: Int, trigger: ConditionTrigger) -> some View {
        if trigger.event.watchesBattery {
            Picker("", selection: Binding(get: { trigger.batteryPercent }, set: { level in mutate(index) { $0.batteryPercent = level } })) {
                ForEach(Array(stride(from: 5, through: 100, by: 5)), id: \.self) { Text(Format.percent(Double($0))).tag($0) }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(maxWidth: 76)
            .accessibilityLabel(L10n.text("Battery level"))
        } else if trigger.event.watchesPrice {
            PriceField(price: trigger.pricePerKwh) { price in mutate(index) { $0.pricePerKwh = price } }
            Text(L10n.format("%@/kWh", chargingCurrency(trigger.currency) ?? trigger.currency)).hisType(.caption).foregroundStyle(.secondary)
        }
    }

    private func events(including current: ConditionTrigger.Event) -> [ConditionTrigger.Event] {
        ConditionTrigger.Event.allCases.filter { !$0.watchesPrice || priceCurrency != nil || $0 == current }
    }

    private static func title(_ event: ConditionTrigger.Event) -> String {
        switch event {
        case .batteryBelow: return L10n.text("Battery falls below")
        case .batteryAbove: return L10n.text("Battery reaches")
        case .pluggedIn: return L10n.text("Cable is plugged in")
        case .unplugged: return L10n.text("Cable is unplugged")
        case .priceBelow: return L10n.text("Price falls below")
        case .priceAbove: return L10n.text("Price rises above")
        }
    }

    private func mutate(_ index: Int, _ change: (inout ConditionTrigger) -> Void) {
        var updated = triggers
        guard updated.indices.contains(index) else { return }
        change(&updated[index])
        write(updated)
    }

    private func write(_ updated: [ConditionTrigger]) {
        preferences.conditionTriggers = updated
        binder.bump()
        binder.notify(.automation)
    }
}

/// Keeps what the reader is typing until it reads as a number.
private struct PriceField: View {
    let price: Double
    let commit: (Double) -> Void
    @State private var text = ""

    var body: some View {
        HisTextField("1.00", text: Binding(get: { text }, set: { typed in
            text = typed
            if let value = NumberParsing.decimal(from: typed), (-100...1_000).contains(value) { commit(value) }
        }))
        .frame(width: 60)
        .multilineTextAlignment(.trailing)
        .controlSize(.small)
        .accessibilityLabel(L10n.text("Price per kWh"))
        .onAppear {
            text = price.formatted(.number.locale(L10n.displayLocale).grouping(.never).precision(.fractionLength(0...3)))
        }
    }
}
