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
        AutomationRuleCard(
            L10n.text("Battery, Cable & Price"),
            note: L10n.text("Runs once each time the reading changes to what you chose. Hisingen checks while it is running and this Mac is awake."),
            addLabel: L10n.text("Add condition trigger")
        ) {
            write(triggers + [ConditionTrigger(event: .batteryBelow, command: .startChargingOverride, isEnabled: false)])
        } content: {
            ForEach(Array(triggers.enumerated()), id: \.element.id) { index, trigger in
                row(index: index, trigger: trigger)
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
        AutomationRuleRow(
            title: automationActionTitle(command: trigger.command, routineID: trigger.routineID, routines: preferences.commandRoutines),
            detail: summary(trigger),
            isEnabled: Binding(get: { trigger.isEnabled }, set: { on in mutate(index) { $0.isEnabled = on } }),
            onDelete: { write(triggers.filter { $0.id != trigger.id }) }
        ) {
            SettingsRow(L10n.text("Action"), isDependent: true) {
                automationActionMenu(command: trigger.command, routineID: trigger.routineID,
                                     routines: preferences.commandRoutines) { command, routineID in
                    mutate(index) { $0.command = command; $0.routineID = routineID }
                }
            }
            SettingsPickerRow(L10n.text("Condition"), isDependent: true, selection: Binding(get: { trigger.event }, set: { event in
                mutate(index) {
                    $0.event = event
                    if event.watchesPrice, let priceCurrency { $0.currency = priceCurrency }
                }
            }), options: events(including: trigger.event)) { Self.title($0) }
            value(index: index, trigger: trigger)
            AutomationVehiclePicker(fleet: fleet, targetVIN: Binding(
                get: { trigger.targetVIN }, set: { vin in mutate(index) { $0.targetVIN = vin } }))
        }
    }

    private func summary(_ trigger: ConditionTrigger) -> String {
        let title = Self.title(trigger.event)
        if trigger.event.watchesBattery {
            return L10n.format("%@ %@", title, Format.percent(Double(trigger.batteryPercent)))
        }
        if trigger.event.watchesPrice {
            return L10n.format("%@ %@", title, Format.currency(
                trigger.pricePerKwh, symbol: chargingCurrency(trigger.currency) ?? trigger.currency, decimals: 2))
        }
        return title
    }

    @ViewBuilder
    private func value(index: Int, trigger: ConditionTrigger) -> some View {
        if trigger.event.watchesBattery {
            SettingsPickerRow(L10n.text("Battery level"), isDependent: true,
                              selection: Binding(get: { trigger.batteryPercent }, set: { level in mutate(index) { $0.batteryPercent = level } }),
                              options: Array(stride(from: 5, through: 100, by: 5))) { Format.percent(Double($0)) }
        } else if trigger.event.watchesPrice {
            SettingsFieldRow(
                L10n.text("Price per kWh"), placeholder: "1.00",
                unit: L10n.format("%@/kWh", chargingCurrency(trigger.currency) ?? trigger.currency), width: 70, isDependent: true,
                value: trigger.pricePerKwh.formatted(.number.locale(L10n.displayLocale).grouping(.never).precision(.fractionLength(0...3)))
            ) { text in
                guard let price = NumberParsing.decimal(from: text), (-100...1_000).contains(price) else {
                    return L10n.text("Enter a price between -100 and 1,000.")
                }
                mutate(index) { $0.pricePerKwh = price }
                return nil
            }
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
