import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Looks for rules that work against each other, and plays stored readings against the rules.
@MainActor
struct AutomationCheckCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot
    let database: VehicleDatabase

    private enum Period: Int, CaseIterable {
        case day = 1, month = 30
        var title: String { self == .day ? L10n.text("Last 24 hours") : L10n.text("Last 30 days") }
    }

    @State private var period = Period.day
    @State private var conflicts: [AutomationConflict] = []
    @State private var rehearsal: (rules: [AutomationRule], result: AutomationRehearsal.Result)?
    @State private var isRunning = false

    private var preferences: PreferencesStore { binder.preferences }

    private var rules: [AutomationRule] {
        AutomationRule.all(schedules: preferences.scheduledCommands, locations: preferences.locationTriggers,
                           conditions: preferences.conditionTriggers, routines: preferences.commandRoutines, effects: preferences.ruleEffects)
    }

    private var vins: [String] {
        fleet.vehicles(orderedBy: preferences.garageVehicleOrder).map(\.normalizedVIN).filter { !$0.isEmpty }
    }

    private var places: [ChargeLocationSnapshot] {
        vins.flatMap { fleet.snapshot(for: $0)?.energy.locations ?? [] }.filter(\.isSavedLocation)
    }

    var body: some View {
        let rules = rules
        if !rules.isEmpty {
            Card {
                VStack(alignment: .leading, spacing: 10) {
                    CardHeader(symbol: "checklist", title: L10n.text("Check Your Rules"), color: HisingenTheme.chartAttention)
                    ForEach(conflicts) { conflict in conflictRow(conflict) }
                    Text(L10n.text("Try the rules on readings already stored on this Mac, as if every rule was on and Hisingen was running. Nothing is sent to a car."))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                    HStack(spacing: 8) {
                        Picker(L10n.text("Time range"), selection: $period) {
                            ForEach(Period.allCases, id: \.self) { Text($0.title).tag($0) }
                        }
                        .labelsHidden()
                        .controlSize(.small)
                        .fixedSize()
                        Button(L10n.text("Try Rules")) { Task { await rehearse() } }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(isRunning)
                        if isRunning { ProgressView().controlSize(.small) }
                    }
                    if let rehearsal {
                        ForEach(rehearsal.rules) { rule in resultRow(rule, rehearsal.result) }
                    }
                }
            }
            .task(id: rules) {
                rehearsal = nil
                let places = places, vins = vins
                conflicts = await Task.detached(priority: .userInitiated) {
                    AutomationConflict.find(in: rules, places: places, knownVINs: vins, now: Date(), calendar: .current)
                }.value
            }
            .onChange(of: period) { rehearsal = nil }
        }
    }

    private func conflictRow(_ conflict: AutomationConflict) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: conflict.kind == .possible ? "info.circle" : "exclamationmark.triangle")
                .hisType(.caption)
                .foregroundStyle(conflict.kind == .possible ? HisingenTheme.inkMuted : HisingenTheme.semanticWarning)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.format("%@ and %@", conflict.first.title, conflict.second.title)).hisType(.caption, weight: .medium)
                Text(conflict.explanation).hisType(.micro).foregroundStyle(.secondary)
            }
            .fixedSize(horizontal: false, vertical: true)
        }
        .accessibilityElement(children: .combine)
    }

    private func resultRow(_ rule: AutomationRule, _ result: AutomationRehearsal.Result) -> some View {
        let events = result.events.filter { $0.ruleID == rule.id }
        let ran = events.filter { !$0.isHeldBack }
        let held = events.filter(\.isHeldBack)
        return VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text(rule.title).hisType(.caption, weight: .medium)
                Spacer(minLength: 8)
                Text(ran.isEmpty ? L10n.text("Would not run") : L10n.format("Would run: %lld", ran.count))
                    .hisType(.caption)
                    .foregroundStyle(ran.isEmpty ? HisingenTheme.inkMuted : HisingenTheme.ink)
            }
            if !rule.isEnabled { note(L10n.text("This rule is off.")) }
            if !ran.isEmpty { note(times(ran)) }
            if !held.isEmpty { note(L10n.format("Held back, sent just before: %@", times(held))) }
            if let repeats = result.repeats[rule.id] {
                note(L10n.format("Later readings that still matched and did not run it again: %lld", repeats))
            }
            if let gap = result.gaps[rule.id] { note(Self.text(gap)) }
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func times(_ events: [AutomationRehearsal.Event]) -> String {
        let shown = events.suffix(8).reversed().map { Format.dateTimeFormatter.string(from: $0.at) }.joined(separator: ", ")
        return events.count > 8 ? L10n.format("%@ and %lld earlier", shown, events.count - 8) : shown
    }

    private static func text(_ gap: AutomationRehearsal.Gap) -> String {
        switch gap {
        case .noBatteryReadings: L10n.text("No battery or cable readings are stored for this period.")
        case .noPositions: L10n.text("No stored positions, or no saved charge location, to compare with.")
        case .noPrices: L10n.text("No prices in this currency are stored for this period.")
        case .noVehicle: L10n.text("Choose a vehicle to run this automation.")
        case .notReplayed: L10n.text("Stored readings cannot replay this kind of rule.")
        case .requirementsNotReplayed: L10n.text("The extra requirements are not replayed, so this rule may run less often.")
        case .startsLate(let date): L10n.format("Stored readings start %@.", Format.dateTimeFormatter.string(from: date))
        }
    }

    private func rehearse() async {
        isRunning = true
        defer { isRunning = false }
        let rules = rules, vins = vins, database = database
        let policy = preferences.electricityRatePolicy
        let now = Date()
        let interval = DateInterval(start: now.addingTimeInterval(-Double(period.rawValue) * 86_400), end: now)
        let placesByCar = Dictionary(vins.map { ($0, fleet.snapshot(for: $0)?.energy.locations ?? []) }, uniquingKeysWith: { first, _ in first })
        let stored = await PlannerPriceProvider.shared.storedPrices(zone: preferences.electricityPriceZone)
        let result = await Task.detached(priority: .userInitiated) {
            let cars = vins.map {
                AutomationRehearsalLoader.car(vin: $0, places: placesByCar[$0] ?? [], interval: interval, database: database)
            }
            return AutomationRehearsal.run(
                rules, cars: cars, prices: AutomationRehearsalLoader.prices(stored, policy: policy, interval: interval),
                over: interval, calendar: .current)
        }.value
        guard rules == self.rules else { return }
        rehearsal = (rules, result)
    }
}
