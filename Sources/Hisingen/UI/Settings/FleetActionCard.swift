import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// One command for all cars or a saved group: review who gets it, send, then follow each car.
@MainActor
struct FleetActionCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot
    var database: VehicleDatabase = .shared

    @State private var command: RemoteCommand = .lock
    @State private var groupID: UUID?
    @State private var plan: FleetActionPlan?
    @State private var newGroupName = ""

    private var preferences: PreferencesStore { binder.preferences }
    private var groups: [VehicleGroup] { preferences.vehicleGroups }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "car.2", title: L10n.text("Send to Several Vehicles"),
                           color: HisingenTheme.chartAttention)
                if !groups.isEmpty {
                    Picker(L10n.text("Cars"), selection: $groupID) {
                        Text(L10n.text("All vehicles")).tag(nil as UUID?)
                        ForEach(groups) { Text($0.name).tag(Optional($0.id)) }
                    }
                }
                HStack(spacing: 10) {
                    automationActionMenu(command: command) { chosen, _ in command = chosen }
                    Spacer(minLength: 0)
                    Button(L10n.text("Review")) { plan = makePlan() }
                        .buttonStyle(.pressable)
                        .hisType(.caption, weight: .medium)
                }
                if let plan { review(plan) }
                if let run = preferences.fleetRuns.first { results(run) }
                DisclosureGroup(L10n.text("Vehicle groups")) { groupEditor }
                    .hisType(.micro)
            }
        }
        .onChange(of: command) { _, _ in plan = nil }
        .onChange(of: groupID) { _, _ in plan = nil }
    }

    private var cars: [FleetActionPlan.Car] {
        fleet.vehicles(orderedBy: preferences.garageVehicleOrder).map { vin in
            let state = fleet.snapshot(for: vin)
            return FleetActionPlan.Car(vin: vin.normalizedVIN, name: preferences.formattedVehicleTitle(
                vin: vin, modelName: state?.identity.modelName, modelYear: state?.identity.modelYear,
                registrationNo: state?.identity.registrationNo, fallbackBrand: preferences.activeBrand))
        }
    }

    private func makePlan() -> FleetActionPlan {
        FleetActionPlan.make(command: command, cars: cars,
                             members: groups.first { $0.id == groupID }?.vins) { car in
            guard AutomationCommandPolicy.allows(command) else {
                return RemoteCommandError.unsupported.localizedDescription
            }
            guard let state = fleet.snapshot(for: car.vin) else {
                return L10n.text("No reading for this car yet.")
            }
            let availability = CapabilityGate.availability(
                for: command, state: state, brand: preferences.activeBrand,
                polestarConnectionMode: preferences.polestarConnectionMode,
                enabledFeatures: preferences.features.enabled, commandInProgress: false,
                volvoRestrictedScopesEnabled: preferences.volvoRestrictedScopesEnabled,
                volvoGrantedScopes: Set(preferences.volvoGrantedScopes))
            return availability.isAvailable
                ? nil : availability.shortReason ?? RemoteCommandError.unsupported.localizedDescription
        }
    }

    private func review(_ plan: FleetActionPlan) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            ForEach(plan.eligible) { car in
                Label(car.name, systemImage: "checkmark").hisType(.micro)
            }
            ForEach(plan.excluded) { item in
                Label(L10n.format("%@: %@", item.car.name, item.reason), systemImage: "minus.circle")
                    .hisType(.micro).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Button(L10n.format("Send to %d cars", plan.eligible.count)) {
                    binder.notify(.broadcastCommand(plan.command, approved: plan.approvedVINs))
                    self.plan = nil
                }
                .disabled(plan.eligible.isEmpty)
                Button(L10n.text("Cancel")) { self.plan = nil }
            }
            .buttonStyle(.pressable)
            .hisType(.caption, weight: .medium)
        }
    }

    private func results(_ run: FleetRun) -> some View {
        TimelineView(.periodic(from: .now, by: 5)) { context in
            VStack(alignment: .leading, spacing: 3) {
                Text(L10n.format("Last group send: %@, %@", run.title, Format.shortDate(date: run.startedAt)))
                    .hisType(.micro, weight: .semibold)
                ForEach(run.entries) { entry in
                    let audits = database.history.recentCommandAudits(
                        for: entry.vin, limit: 20, since: run.startedAt.addingTimeInterval(-1))
                    Text(L10n.format("%@: %@", entry.name, label(
                        run.status(of: entry, audits: audits, now: context.date), reason: entry.reason)))
                        .hisType(.micro).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }

    private func label(_ status: FleetRun.Status, reason: String?) -> String {
        switch status {
        case .waiting: return L10n.text("Command sent: waiting for the vehicle")
        case .accepted: return L10n.text("Command acknowledged by the vehicle service")
        case .confirmed: return L10n.text("Matching vehicle reading observed")
        case .expired: return L10n.text("Command outcome not confirmed")
        case .unknown: return L10n.text("Unknown. It may have reached the car, so it was not sent again.")
        case .notSent: return reason ?? L10n.text("Command not sent")
        }
    }

    private var groupEditor: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(groups) { group in
                VStack(alignment: .leading, spacing: 2) {
                    HStack {
                        Text(group.name).hisType(.caption, weight: .semibold)
                        Spacer()
                        Button(L10n.text("Delete"), role: .destructive) {
                            write(groups.filter { $0.id != group.id })
                            if groupID == group.id { groupID = nil }
                        }
                        .buttonStyle(.pressable)
                        .accessibilityLabel(L10n.format("Delete group %@", group.name))
                    }
                    ForEach(cars) { car in
                        Toggle(car.name, isOn: membership(group.id, vin: car.vin))
                    }
                }
            }
            HStack {
                TextField(L10n.text("New group name"), text: $newGroupName)
                Button(L10n.text("Add group")) {
                    write(groups + [VehicleGroup(name: trimmedName, vins: [])])
                    newGroupName = ""
                }
                .disabled(trimmedName.isEmpty)
            }
        }
        .padding(.top, 4)
    }

    private var trimmedName: String { newGroupName.trimmingCharacters(in: .whitespacesAndNewlines) }

    private func membership(_ id: UUID, vin: String) -> Binding<Bool> {
        Binding(
            get: { groups.first { $0.id == id }?.vins.contains(vin) ?? false },
            set: { included in
                write(groups.map { group in
                    guard group.id == id else { return group }
                    var group = group
                    group.vins.removeAll { $0 == vin }
                    if included { group.vins.append(vin) }
                    return group
                })
                plan = nil
            })
    }

    private func write(_ updated: [VehicleGroup]) {
        preferences.vehicleGroups = updated
        binder.bump()
    }
}
