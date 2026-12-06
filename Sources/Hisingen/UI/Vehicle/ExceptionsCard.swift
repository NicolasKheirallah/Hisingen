import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct ExceptionsCard: View {
    let state: VehicleState
    let features: FeatureSelection
    let dismissedSoftwareEventIdentifier: String?

    @Environment(\.preferencesStore) private var preferences
    /// One long-lived EventKit store for the card's Add Reminder actions.
    @State private var reminderWriter = ReminderWriter()

    /// The name the reminder carries: the reader's nickname, or the brand fallback
    /// the notification copy already uses.
    private var reminderVehicleName: String {
        let nickname = preferences.vehicleNickname(for: state.identity.vin)
        return nickname.isEmpty ? state.model.brand.displayName : nickname
    }

    private var showsServiceReminder: Bool {
        features.contains(.vehicleHealth) && state.maintenance.service.serviceWarning
    }

    private var showsTyreReminder: Bool {
        features.contains(.tyreAndWarnings)
            && (state.maintenance.details?.tyres.contains { $0.warning.needsAttention } ?? false)
    }

    static func make(state: VehicleState, features: FeatureSelection, dismissedSoftwareEventIdentifier: String?) -> AnyView? {
        let card = Self(state: state, features: features, dismissedSoftwareEventIdentifier: dismissedSoftwareEventIdentifier)
        guard !card.rows.isEmpty else { return nil }
        return AnyView(card)
    }

    private var rows: [KVRow] {
        Self.attentionRows(state: state, features: features,
                           dismissedSoftwareEventIdentifier: dismissedSoftwareEventIdentifier)
    }

    /// Static so tests can assert row content without mounting the view.
    static func attentionRows(state: VehicleState, features: FeatureSelection,
                              dismissedSoftwareEventIdentifier: String?) -> [KVRow] {
        var rows: [KVRow] = []
        // A triggered alarm is the one row here that means someone may be tampering with the car,
        // so it leads and it is the only row that gets the critical treatment.
        if features.contains(.exteriorStatus), state.exteriorStatus?.alarmTriggered == true {
            rows.append(KVRow(L10n.text("Vehicle Alarm Triggered"), L10n.text("Active Alarm"), symbol: "speaker.wave.3", critical: true))
        }
        if features.contains(.vehicleAvailability), state.identity.availability != .unknown, state.identity.availability != .available {
            // The provider usually says why it cannot reach the car ("asleep", "subscription
            // lapsed"). That reason is the actionable part; the status word alone leaves the
            // reader with no next step, so it wins when present.
            let reason = state.identity.unavailableReason?.trimmingCharacters(in: .whitespacesAndNewlines)
            let value = (reason?.isEmpty == false ? reason! : state.identity.availability.displayName)
            rows.append(KVRow(L10n.text("Cloud Connectivity"), value, symbol: "antenna.radiowaves.left.and.right", valueWarning: true))
        }
        if features.contains(.vehicleHealth) {
            if state.maintenance.service.serviceWarning {
                rows.append(KVRow(L10n.text("Service Inspection Warning"), L10n.text("Action Required"), symbol: "exclamationmark.triangle", warning: true))
            }
            for warning in state.maintenance.service.fluidWarnings {
                rows.append(KVRow(warning, L10n.text("Low Level"), symbol: "drop.triangle", warning: true))
            }
        }
        if features.contains(.exteriorStatus), let exterior = state.exteriorStatus {
            for opening in exterior.itemsNeedingAttention {
                let symbol = opening == .tailgate ? "car.side.rear.open" : "exclamationmark.circle.fill"
                rows.append(KVRow(L10n.format("%@ Open", opening.displayName), L10n.text("Warning"), symbol: symbol, warning: true))
            }
        }
        if features.contains(.tyreAndWarnings), let tyres = state.maintenance.details?.tyres {
            let count = tyres.filter { $0.warning.needsAttention }.count
            if count > 0 {
                rows.append(KVRow(L10n.text("Tyre Pressure"), L10n.format("%d tyre(s) need attention", count), symbol: "circle.grid.2x2", warning: true))
            }
        }
        if features.contains(.tyreAndWarnings) || features.contains(.vehicleHealth), let health = state.maintenance.details {
            // The service flag and the tyre count above already speak for these two categories;
            // repeating them here counted one fault as two in the header.
            let serviceRowShown = features.contains(.vehicleHealth) && state.maintenance.service.serviceWarning
            let tyreRowShown = features.contains(.tyreAndWarnings)
                && health.tyres.contains { $0.warning.needsAttention }
            for warning in health.warnings {
                if warning == .service, serviceRowShown { continue }
                if warning == .tyrePressure, tyreRowShown { continue }
                rows.append(KVRow(warning.displayName, L10n.text("Warning"), symbol: "exclamationmark.triangle.fill", warning: true))
            }
        }
        // The portal reports climate faults as raw wire tokens; they are shown verbatim
        // (underscores softened) rather than dropped, so a fault never renders as a healthy cabin.
        if features.contains(.climateStatus), let errors = state.climateStatus?.errors, !errors.isEmpty {
            let joined = errors.map { $0.replacingOccurrences(of: "_", with: " ").capitalized }.joined(separator: ", ")
            rows.append(KVRow(L10n.text("Climate System"), joined, symbol: "fan.badge.angled.exclamationmark", warning: true))
        }
        if features.contains(.climateStatus), let warnings = state.climateStatus?.climateWarnings {
            let names = warnings.compactMap(VehicleClimateStatus.climateWarningName)
            if !names.isEmpty {
                rows.append(KVRow(L10n.text("Climate Warning"), names.joined(separator: ", "), symbol: "thermometer.medium", warning: true))
            }
        }
        // A timer the vehicle has not acknowledged may not fire; SYNCED and UNSPECIFIED
        // need no row.
        let unacknowledged = (state.energy.schedules + state.climateTimers)
            .filter { $0.syncNeedsAttention }
            .compactMap { $0.syncStatus }
        if let first = unacknowledged.first {
            let label = first.replacingOccurrences(of: "_", with: " ").capitalized
            let extra = unacknowledged.count > 1 ? L10n.format(" (+%d more)", unacknowledged.count - 1) : ""
            rows.append(KVRow(L10n.text("Timer Sync"), label + extra, symbol: "clock.badge.exclamationmark", warning: true))
        }
        if features.contains(.softwareUpdates), let software = state.softwareInfo,
           software.hasActionableFailure(), dismissedSoftwareEventIdentifier != software.eventIdentifier {
            rows.append(KVRow(L10n.text("Vehicle Software"), L10n.text("Update Failed"), symbol: "arrow.triangle.2.circlepath", warning: true))
        }
        return rows
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "exclamationmark.triangle.fill", title: L10n.text("Needs Attention"), color: HisingenTheme.semanticWarning, isSemantic: true,
                           detail: L10n.format("%d", rows.count))
                VStack(spacing: 6) { ForEach(rows.indices, id: \.self) { rows[$0] } }
                // Reminder actions sit under the rows that raised them, so the offer
                // appears exactly where the warning was read.
                if showsServiceReminder {
                    ReminderActionRow(title: "Add Service Reminder") {
                        await reminderWriter.addServiceReminder(
                            vehicleName: reminderVehicleName,
                            service: state.maintenance.service
                        )
                    }
                }
                if showsTyreReminder {
                    ReminderActionRow(title: "Add Tyre Reminder") {
                        await reminderWriter.addTyreReminder(
                            vehicleName: reminderVehicleName,
                            tyres: state.maintenance.details?.tyres ?? []
                        )
                    }
                }
            }
        }
    }
}
