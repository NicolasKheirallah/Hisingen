import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Rules that wait for a change in the battery level, the cable or the electricity price.
@MainActor
struct ConditionTriggersCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot
    var locations: [ChargeLocationSnapshot] = []
    var places: [NamedPlace] = []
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
            title: automationRuleTitle(trigger.id, command: trigger.command, routineID: trigger.routineID, preferences: preferences),
            detail: summary(trigger),
            isEnabled: Binding(get: { trigger.isEnabled }, set: { on in mutate(index) { $0.isEnabled = on } }),
            onDelete: { write(triggers.filter { $0.id != trigger.id }) }
        ) {
            RuleActionPicker(ruleID: trigger.id, command: trigger.command, routineID: trigger.routineID,
                             binder: binder, kind: trigger.event.title) { command, routineID in
                mutate(index) { $0.command = command; $0.routineID = routineID }
            }
            SettingsPickerRow(L10n.text("Condition"), isDependent: true, selection: Binding(get: { trigger.event }, set: { event in
                mutate(index) {
                    $0.event = event
                    if event.watchesPrice, let priceCurrency { $0.currency = priceCurrency }
                }
            }), options: events(including: trigger.event)) { $0.title }
            value(index: index, trigger: trigger)
            requirementRows(index: index, trigger: trigger)
            AutomationVehiclePicker(fleet: fleet, targetVIN: Binding(
                get: { trigger.targetVIN }, set: { vin in mutate(index) { $0.targetVIN = vin } }))
        }
    }

    private func summary(_ trigger: ConditionTrigger) -> String {
        let title = trigger.event.title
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

    @ViewBuilder
    private func requirementRows(index: Int, trigger: ConditionTrigger) -> some View {
        let requirements = trigger.requirements ?? []
        ForEach(requirements) { requirement in
            SettingsRow(L10n.format("Only if: %@", requirement.kind.title), isDependent: true) {
                HStack(spacing: 6) {
                    requirementValue(index: index, requirement: requirement)
                    Button {
                        mutate(index) { $0.requirements?.removeAll { $0.id == requirement.id } }
                    } label: {
                        Image(systemName: "minus.circle").hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                            .frame(minWidth: 24, minHeight: 24)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.pressable)
                    .help(L10n.text("Delete"))
                    .accessibilityLabel(L10n.format("Remove condition: %@", requirement.kind.title))
                }
            }
        }
        let unused = ConditionRequirement.Kind.allCases.filter { kind in !requirements.contains { $0.kind == kind } }
        if !unused.isEmpty {
            SettingsRow(L10n.text("Add Requirement"), isDependent: true) {
                SettingsMenu(L10n.text("Add"), name: L10n.text("Add Requirement")) {
                    ForEach(unused, id: \.self) { kind in
                        Button(kind.title) {
                            let value = kind == .batteryBelow ? 50 : 0
                            mutate(index) { $0.requirements = ($0.requirements ?? []) + [ConditionRequirement(kind: kind, value: value)] }
                        }
                    }
                }
            }
        }
        if let reason = preferences.conditionTriggerBlock(for: trigger.id), !requirements.isEmpty {
            InlineValidationLabel(message: L10n.format("Did not run last time. %@", reason))
                .padding(.leading, SettingsMetrics.dependentInset)
                .padding(.vertical, 6)
        }
    }

    @ViewBuilder
    private func requirementValue(index: Int, requirement: ConditionRequirement) -> some View {
        switch requirement.kind {
        case .batteryBelow:
            picker(index: index, requirement: requirement, values: Array(stride(from: 10, through: 100, by: 5))) { Format.percent(Double($0)) }
        case .colderThan:
            picker(index: index, requirement: requirement, values: Array(stride(from: -20, through: 30, by: 5))) {
                Format.temperature(celsius: Double($0), unit: preferences.temperatureUnit, decimals: 0)
            }
        case .atPlace:
            SettingsMenuPicker(L10n.text("Saved charge location"), selection: Binding(get: { requirement.placeID }, set: { id in
                change(index, requirement.id) { $0.placeID = id }
            }), options: placeOptions(including: requirement.placeID), label: placeTitle)
        case .pluggedIn:
            EmptyView()
        }
    }

    /// A place that was removed stays listed, so the rule still says what it was waiting for.
    private func placeOptions(including current: String?) -> [String?] {
        var options: [String?] = [nil] + locations.map { Optional($0.id) } + places.map { Optional($0.locationID) }
        if !options.contains(current) { options.append(current) }
        return options
    }

    private func placeTitle(_ id: String?) -> String {
        guard let id else { return L10n.text("Any saved charge location") }
        if let place = places.first(where: { $0.locationID == id }) { return place.name }
        guard let alias = locations.first(where: { $0.id == id })?.alias else { return L10n.text("Removed place") }
        return alias.isEmpty ? L10n.text("Saved charge location") : alias
    }

    private func picker(index: Int, requirement: ConditionRequirement, values: [Int], title: @escaping (Int) -> String) -> some View {
        SettingsMenuPicker(requirement.kind.title, selection: Binding(get: { requirement.value }, set: { picked in
            change(index, requirement.id) { $0.value = picked }
        }), options: values, label: title)
    }

    private func change(_ index: Int, _ id: UUID, _ edit: (inout ConditionRequirement) -> Void) {
        mutate(index) { trigger in
            guard let position = trigger.requirements?.firstIndex(where: { $0.id == id }) else { return }
            edit(&trigger.requirements![position])
        }
    }

    private func events(including current: ConditionTrigger.Event) -> [ConditionTrigger.Event] {
        ConditionTrigger.Event.allCases.filter { !$0.watchesPrice || priceCurrency != nil || $0 == current }
    }

    private func mutate(_ index: Int, _ change: (inout ConditionTrigger) -> Void) {
        var updated = triggers
        guard updated.indices.contains(index) else { return }
        change(&updated[index])
        write(updated)
    }

    private func write(_ updated: [ConditionTrigger]) {
        preferences.conditionTriggers = updated
        preferences.pruneRuleEffects()
        binder.bump()
        binder.notify(.automation)
    }
}
