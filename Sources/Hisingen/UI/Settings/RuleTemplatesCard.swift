import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Ready-made rules, shown in full before they are added switched off.
@MainActor
struct RuleTemplatesCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot

    @State private var targetVIN: String?
    @State private var pending: RuleTemplate?

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "square.stack", title: L10n.text("Ready-Made Rules"), color: HisingenTheme.chartAttention)
                AutomationVehiclePicker(fleet: fleet, targetVIN: $targetVIN)
                Menu(L10n.text("Add a Ready-Made Rule")) {
                    ForEach(RuleTemplate.allCases) { template in
                        Button(template.title) { pending = template }
                    }
                }
                .menuStyle(.borderlessButton)
                .controlSize(.small)
                .fixedSize()
            }
        }
        .confirmationDialog(pending?.title ?? "", isPresented: Binding(
            get: { pending != nil }, set: { if !$0 { pending = nil } }), presenting: pending) { template in
            Button(L10n.text("Add Switched Off")) {
                template.install(in: binder.preferences, targetVIN: targetVIN)
                binder.bump()
                binder.notify(.automation)
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: { template in
            Text(L10n.format("Vehicle: %1$@\nRuns: %2$@\nNeeds: %3$@\nIt does nothing until you switch it on.",
                             vehicleName, template.timing, template.needs))
        }
    }

    private var vehicleName: String {
        guard let targetVIN else { return L10n.text("Any vehicle") }
        let identity = fleet.snapshot(for: targetVIN)?.identity
        return binder.preferences.formattedVehicleTitle(
            vin: targetVIN, modelName: identity?.modelName, modelYear: identity?.modelYear,
            registrationNo: identity?.registrationNo,
            fallbackBrand: VehicleBrand.allCases.first { binder.preferences.knownVINs(for: $0).contains(targetVIN) })
    }
}

extension RuleTemplate {
    @MainActor
    func install(in preferences: PreferencesStore, targetVIN: String?) {
        switch self {
        case .lockOnLeaving:
            preferences.locationTriggers.append(LocationTrigger(event: .departure, command: .lock,
                                                                isEnabled: false, targetVIN: targetVIN))
        case .warmWeekdays:
            let climate = AutomationCommandPolicy.choices().first {
                if case .startClimate = $0 { return true } else { return false }
            } ?? .stopClimate
            preferences.scheduledCommands.append(ScheduledCommand(hour: 7, minute: 0, weekdays: [2, 3, 4, 5, 6],
                                                                  command: climate, isEnabled: false, targetVIN: targetVIN))
        case .tellWhenChargingStops:
            var rule = ConditionTrigger(event: .chargingStopped, command: .lock)
            rule.isEnabled = false
            rule.targetVIN = targetVIN
            preferences.conditionTriggers.append(rule)
            var effects = preferences.ruleEffects
            effects[rule.id.uuidString] = .notify
            preferences.ruleEffects = effects
        }
    }
}
