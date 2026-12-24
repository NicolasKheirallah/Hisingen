import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The reader's unattended actions: what runs at a time, when the car arrives or leaves a saved
/// charge location, or when a reading changes, and one command sent to every vehicle at once.
///
/// Everything here is opt-in and empty by default. Each row's action is limited to the commands
/// that need no confirmation (`AutomationCommandPolicy`), because these fire with nobody at the
/// Mac to answer a sheet.
@MainActor
struct AutomationSettingsCards: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot
    var state: VehicleState? = nil
    var database: VehicleDatabase = .shared

    var body: some View {
        let places = database.history.namedPlaces()
        VStack(spacing: HisingenTheme.sectionSpacing) {
            AutomationPauseCard(binder: binder, fleet: fleet)
            RuleTemplatesCard(binder: binder, fleet: fleet)
            ScheduledActionsCard(binder: binder, fleet: fleet)
            LocationTriggersCard(binder: binder, locations: savedLocations, places: places)
            ConditionTriggersCard(binder: binder, fleet: fleet, locations: savedLocations, places: places)
            AutomationCheckCard(binder: binder, fleet: fleet, database: database)
            FleetActionCard(binder: binder, fleet: fleet, database: database)
            RecurringReportCard(binder: binder)
        }
    }

    private var savedLocations: [ChargeLocationSnapshot] {
        (state?.energy.locations ?? []).filter(\.isSavedLocation)
    }
}

@MainActor
struct AutomationVehiclePicker: View {
    let fleet: FleetSnapshot
    @Binding var targetVIN: String?
    @Environment(\.preferencesStore) private var preferences

    var body: some View {
        let vins = availableVehicles
        let resolved = AutomationCommandPolicy.targetVIN(targetVIN, knownVINs: vins)
        if vins.count > 1 || (targetVIN != nil && resolved == nil) {
            let titles = vins.map(vehicleTitle)
            SettingsRow(L10n.text("Vehicle"), detail: resolved == nil && !vins.isEmpty ? L10n.text("Choose a vehicle to run this automation.") : nil,
                        isDependent: true) {
                SettingsMenuPicker(L10n.text("Vehicle"), selection: $targetVIN, options: options(vins, resolved: resolved)) { vin in
                    guard let vin else { return L10n.text("No vehicle selected") }
                    guard let index = vins.firstIndex(where: { $0.normalizedVIN == vin }) else { return L10n.text("Unavailable") }
                    let title = titles[index]
                    return titles.filter { $0 == title }.count > 1
                        ? L10n.format("%@ · %@", title, String(index + 1)) : title
                }
                .disabled(vins.isEmpty)
            }
        }
    }

    /// "No vehicle" is offered only when there is a choice to make, and a car that has left the
    /// garage stays listed so the rule still says what it was for.
    private func options(_ vins: [String], resolved: String?) -> [String?] {
        var options: [String?] = vins.count > 1 || targetVIN == nil ? [nil] : []
        if let targetVIN, resolved == nil { options.append(targetVIN) }
        return options + vins.map { Optional($0.normalizedVIN) }
    }

    private var availableVehicles: [String] {
        var seen = Set<String>()
        return fleet.vehicles(orderedBy: preferences.garageVehicleOrder).filter {
            let vin = $0.normalizedVIN
            return !vin.isEmpty && seen.insert(vin).inserted
        }
    }

    private func vehicleTitle(_ vin: String) -> String {
        automationVehicleTitle(vin, fleet: fleet, preferences: preferences)
    }
}

@MainActor
func automationVehicleTitle(_ vin: String, fleet: FleetSnapshot, preferences: PreferencesStore) -> String {
    let nickname = preferences.vehicleNickname(for: vin)
    if !nickname.isEmpty { return nickname }
    if let state = fleet.snapshot(for: vin) {
        return preferences.formattedVehicleTitle(
            vin: vin, modelName: state.identity.modelName, modelYear: state.identity.modelYear,
            registrationNo: state.identity.registrationNo, fallbackBrand: state.model.brand)
    }
    if let car = fleet.cars.first(where: { $0.vin == vin }) {
        return car.displayTitle(preferences: preferences)
    }
    let brand = VehicleBrand.allCases.first { preferences.knownVINs(for: $0).contains(vin) }
        ?? (VehicleBrand.isVolvoVIN(vin) ? .volvo : .polestar)
    return preferences.formattedVehicleTitle(
        vin: vin, modelName: nil, modelYear: nil, registrationNo: nil, fallbackBrand: brand)
}

// MARK: - Scheduled actions

@MainActor
private struct ScheduledActionsCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot

    private var preferences: PreferencesStore { binder.preferences }
    private var schedules: [ScheduledCommand] { preferences.scheduledCommands }

    var body: some View {
        AutomationRuleCard(
            L10n.text("Scheduled Actions"),
            note: L10n.text("Runs one action at the time and days you choose. Only actions that need no confirmation can be scheduled."),
            addLabel: L10n.text("Add scheduled action")
        ) {
            write(schedules + [ScheduledCommand(hour: 7, minute: 30, command: .lock, isEnabled: false)])
        } content: {
            ForEach(schedules) { row($0) }
        }
    }

    private func row(_ schedule: ScheduledCommand) -> some View {
        AutomationRuleRow(
            title: automationRuleTitle(schedule.id, command: schedule.command, routineID: schedule.routineID, preferences: preferences),
            detail: L10n.format("%@, %@", WeekdayPicker.summary(schedule.weekdays),
                                Format.clockTime(hour: schedule.hour, minute: schedule.minute)),
            isEnabled: Binding(get: { schedule.isEnabled }, set: { enabled in mutate(schedule.id) { $0.isEnabled = enabled } }),
            onDelete: { write(schedules.filter { $0.id != schedule.id }) }
        ) {
            RuleActionPicker(ruleID: schedule.id, command: schedule.command, routineID: schedule.routineID,
                             binder: binder, kind: schedule.timeText()) { command, routineID in
                mutate(schedule.id) { $0.command = command; $0.routineID = routineID }
            }
            SettingsRow(L10n.text("Time"), isDependent: true) {
                ClockTimePicker(label: L10n.text("Time"), minuteOfDay: Binding(
                    get: { schedule.hour * 60 + schedule.minute },
                    set: { picked in
                        mutate(schedule.id) {
                            $0.hour = picked / 60
                            $0.minute = picked % 60
                        }
                    }))
            }
            SettingsRow(L10n.text("Days"), isDependent: true) {
                WeekdayPicker(title: L10n.text("Days"), days: Binding(
                    get: { schedule.weekdays }, set: { days in mutate(schedule.id) { $0.weekdays = days } }))
            }
            AutomationVehiclePicker(
                fleet: fleet,
                targetVIN: Binding(get: { schedule.targetVIN }, set: { vin in mutate(schedule.id) { $0.targetVIN = vin } }))
        }
    }

    /// By identity: a field can save once more while its rule is being deleted.
    private func mutate(_ id: ScheduledCommand.ID, _ change: (inout ScheduledCommand) -> Void) {
        var updated = schedules
        guard let index = updated.firstIndex(where: { $0.id == id }) else { return }
        change(&updated[index])
        write(updated)
    }

    private func write(_ updated: [ScheduledCommand]) {
        preferences.scheduledCommands = updated
        preferences.pruneRuleEffects()
        binder.bump()
        binder.notify(.automation)
    }
}

// MARK: - Arrival and departure triggers

@MainActor
private struct LocationTriggersCard: View {
    let binder: PreferenceBinder
    let locations: [ChargeLocationSnapshot]
    let places: [NamedPlace]

    private var preferences: PreferencesStore { binder.preferences }
    private var triggers: [LocationTrigger] { preferences.locationTriggers }

    var body: some View {
        AutomationRuleCard(
            L10n.text("Arrival & Departure"),
            note: L10n.text("Compares the position Hisingen already reads from the car with the charge locations you saved. No Location Services permission is asked for, and triggers only fire while Hisingen is running."),
            addLabel: L10n.text("Add location trigger")
        ) {
            write(triggers + [LocationTrigger(event: .arrival, command: .startChargingOverride, isEnabled: false)])
        } content: {
            ForEach(Array(triggers.enumerated()), id: \.element.id) { index, trigger in
                row(index: index, trigger: trigger)
            }
        }
    }

    private func row(index: Int, trigger: LocationTrigger) -> some View {
        AutomationRuleRow(
            title: automationRuleTitle(trigger.id, command: trigger.command, routineID: trigger.routineID, preferences: preferences),
            detail: L10n.format("%@ · %@", eventTitle(trigger.event), locationTitle(trigger.locationID)),
            isEnabled: Binding(get: { trigger.isEnabled }, set: { enabled in mutate(index) { $0.isEnabled = enabled } }),
            onDelete: { write(triggers.filter { $0.id != trigger.id }) }
        ) {
            RuleActionPicker(ruleID: trigger.id, command: trigger.command, routineID: trigger.routineID,
                             binder: binder, kind: eventTitle(trigger.event)) { command, routineID in
                mutate(index) { $0.command = command; $0.routineID = routineID }
            }
            SettingsPickerRow(L10n.text("Arrive or leave"), isDependent: true,
                              selection: Binding(get: { trigger.event }, set: { event in mutate(index) { $0.event = event } }),
                              options: [.arrival, .departure]) { eventTitle($0) }
            SettingsRow(L10n.text("Saved charge location"), isDependent: true) {
                locationMenu(trigger: trigger) { locationID in mutate(index) { $0.locationID = locationID } }
            }
        }
    }

    private func eventTitle(_ event: LocationTrigger.Event) -> String {
        event == .arrival ? L10n.text("Arrive") : L10n.text("Leave")
    }

    private func locationTitle(_ id: String?) -> String {
        guard let id else { return L10n.text("Any saved charge location") }
        if let place = places.first(where: { $0.locationID == id }) { return place.name }
        guard let alias = locations.first(where: { $0.id == id })?.alias else {
            return id.hasPrefix(NamedPlace.locationIDPrefix) ? L10n.text("Removed place") : L10n.text("Unavailable")
        }
        return alias.isEmpty ? L10n.text("Saved charge location") : alias
    }

    private func locationMenu(trigger: LocationTrigger, select: @escaping (String?) -> Void) -> some View {
        SettingsMenu(locationTitle(trigger.locationID), name: L10n.text("Saved charge location"),
                     value: locationTitle(trigger.locationID)) {
            Button(L10n.text("Any saved charge location")) { select(nil) }
            ForEach(locations) { location in
                Button(locationTitle(location.id)) { select(location.id) }
            }
            if !places.isEmpty {
                Section(L10n.text("Named Places")) {
                    ForEach(places) { place in
                        Button(place.name) { select(place.locationID) }
                    }
                }
            }
        }
    }

    private func mutate(_ index: Int, _ change: (inout LocationTrigger) -> Void) {
        var updated = triggers
        guard updated.indices.contains(index) else { return }
        change(&updated[index])
        write(updated)
    }

    private func write(_ updated: [LocationTrigger]) {
        preferences.locationTriggers = updated
        preferences.pruneRuleEffects()
        binder.bump()
        binder.notify(.automation)
    }
}

// MARK: - Recurring report

/// The weekly or monthly report banner. It is configured here, beside the other things that run
/// without the reader present, and it reports on the vehicle that is active when the window ends.
@MainActor
private struct RecurringReportCard: View {
    let binder: PreferenceBinder

    var body: some View {
        SettingsCard(
            L10n.text("Recurring Report"),
            note: L10n.text("Posts one banner when a week or month ends, summarising distance, energy and cost. The full report is on the History tab, and every figure comes from data already on this Mac.")
        ) {
            SettingsToggleRow(L10n.text("Show a banner when the period ends"), isOn: binder(\.recurringReportEnabled, .reporting))
            if binder.preferences.recurringReportEnabled {
                SettingsPickerRow(L10n.text("Report period"), isDependent: true, selection: binder(\.recurringReportCadence, .reporting),
                                  options: ReportCadence.allCases) { $0.title }
                RecurringReportFolderRow(binder: binder)
            }
        }
    }
}

// MARK: - Shared rule views

/// A card of rules the reader adds. New rules start switched off, so nothing runs half finished.
@MainActor
struct AutomationRuleCard<Content: View>: View {
    let title: String
    let note: String
    let addLabel: String
    let onAdd: () -> Void
    let content: Content

    init(_ title: String, note: String, addLabel: String, onAdd: @escaping () -> Void, @ViewBuilder content: () -> Content) {
        self.title = title
        self.note = note
        self.addLabel = addLabel
        self.onAdd = onAdd
        self.content = content()
    }

    var body: some View {
        SettingsCard(title, note: note, accessory: {
            Button(L10n.text("Add"), action: onAdd)
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(addLabel)
                .accessibilityLabel(addLabel)
        }, content: { content })
    }
}

/// One rule: what it does and when on the row itself, everything that can be changed underneath.
@MainActor
struct AutomationRuleRow<Content: View>: View {
    let title: String
    let detail: String
    @Binding var isEnabled: Bool
    let onDelete: () -> Void
    @ViewBuilder let content: () -> Content

    @State private var isOpen: Bool

    init(title: String, detail: String, isEnabled: Binding<Bool>, onDelete: @escaping () -> Void,
         @ViewBuilder content: @escaping () -> Content) {
        self.title = title
        self.detail = detail
        _isEnabled = isEnabled
        self.onDelete = onDelete
        self.content = content
        // A new rule arrives switched off, and opens so it can be filled in.
        _isOpen = State(initialValue: !isEnabled.wrappedValue)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsToggleRow(title, detail: detail, isOn: $isEnabled) {
                HStack(spacing: 6) {
                    Button(isOpen ? L10n.text("Done") : L10n.text("Edit")) { isOpen.toggle() }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                        .accessibilityLabel(isOpen ? L10n.text("Done") : L10n.format("Edit %@", title))
                    Button(action: onDelete) {
                        Image(systemName: "trash")
                            .hisType(.label)
                            .foregroundStyle(HisingenTheme.inkMuted)
                            .frame(minWidth: 24, minHeight: 24)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.pressable)
                    .help(L10n.text("Delete"))
                    .accessibilityLabel(L10n.format("Delete %@", title))
                }
            }
            if isOpen { content().transition(.hisDrop) }
        }
        .hisAnimation(Motion.layout, value: isOpen)
    }
}

// MARK: - Shared menu

/// The action menu every unattended rule shares. It lists only what `AutomationCommandPolicy`
/// allows, and only the routines made entirely of such commands, so the reader cannot build a row
/// that would be refused silently at its firing moment.
@MainActor
func automationActionMenu(command: RemoteCommand, routineID: UUID? = nil, routines: [CommandRoutine] = [],
                          chargeValues: Bool = false, allowChargeValues: (() -> Void)? = nil,
                          select: @escaping (RemoteCommand, UUID?) -> Void) -> some View {
    let title = automationActionTitle(command: command, routineID: routineID, routines: routines)
    return SettingsMenu(title, name: L10n.text("Action"), value: title) {
        ForEach(Array(AutomationCommandPolicy.choices().enumerated()), id: \.offset) { _, choice in
            Button(choice.title) { select(choice, nil) }
        }
        if chargeValues {
            Section(L10n.text("Charging values")) {
                ForEach(AutomationCommandPolicy.chargeTargets, id: \.self) { target in
                    Button(RemoteCommand.setChargeTarget(target).title) { select(.setChargeTarget(target), nil) }
                }
                ForEach(AutomationCommandPolicy.chargeCurrents, id: \.self) { amps in
                    Button(RemoteCommand.setAmpLimit(amps).title) { select(.setAmpLimit(amps), nil) }
                }
            }
        } else if let allowChargeValues {
            Button(L10n.text("Allow Rules to Change Charging Values")) { allowChargeValues() }
        }
        let runnable = routines.filter { $0.runsUnattended && (chargeValues || !$0.changesChargeValues) }
        if !runnable.isEmpty {
            Section(L10n.text("Routines")) {
                ForEach(runnable) { routine in
                    Button(routine.name) { select(command, routine.id) }
                }
            }
        }
    }
}

@MainActor
func automationActionTitle(command: RemoteCommand, routineID: UUID?, routines: [CommandRoutine]) -> String {
    guard let routineID else { return command.title }
    return routines.first { $0.id == routineID }?.name ?? L10n.text("Deleted routine")
}
