import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// One car in a switcher. The number is the one ⌃⌥1–9 uses.
struct VehicleMenuEntry: Identifiable, Equatable {
    let vin: String
    let label: String
    let isActive: Bool
    let shortcutDigit: Int?

    var id: String { vin }

    /// Every switcher lists the garage from here in the fleet's own order, which is what the ⌃⌥ keys
    /// count. A list sorted any other way would number a car the key does not open.
    @MainActor
    static func entries(fleet: FleetSnapshot, activeVin: String?, preferences: PreferencesStore) -> [VehicleMenuEntry] {
        fleet.vehicles.enumerated().map { index, vin in
            VehicleMenuEntry(
                vin: vin,
                label: label(vin: vin, fleet: fleet, isActive: vin == activeVin, preferences: preferences),
                isActive: vin == activeVin,
                shortcutDigit: index < 9 ? index + 1 : nil
            )
        }
    }

    @MainActor
    static func name(vin: String, fleet: FleetSnapshot, preferences: PreferencesStore) -> String {
        if let snapshot = fleet.snapshot(for: vin) {
            return preferences.formattedVehicleTitle(
                vin: vin, modelName: snapshot.identity.modelName, modelYear: snapshot.identity.modelYear,
                registrationNo: snapshot.identity.registrationNo, fallbackBrand: snapshot.model.brand
            )
        }
        if let car = fleet.cars.first(where: { $0.vin == vin }) { return car.displayTitle(preferences: preferences) }
        return preferences.privacyRedactionEnabled ? preferences.activeBrand.displayName : vin
    }

    @MainActor
    private static func label(vin: String, fleet: FleetSnapshot, isActive: Bool, preferences: PreferencesStore) -> String {
        var parts = [name(vin: vin, fleet: fleet, preferences: preferences)]
        guard let snapshot = fleet.snapshot(for: vin) else { return parts[0] }
        if let level = level(of: snapshot) { parts.append(level + (snapshot.isCharging ? "⚡" : "")) }
        if snapshot.stateSummary.severity != .good { parts.append(snapshot.stateSummary.message) }
        if !isActive { parts.append(Format.relativeAge(since: snapshot.dataTimestamp)) }
        return parts.joined(separator: " · ")
    }

    /// Battery, or fuel for a car without one, rounded the way the panel rounds it.
    static func level(of state: VehicleState) -> String? {
        (state.energy.batteryPercentage ?? state.fuelSystem.levelPercent).map { Format.percent($0) }
    }
}

/// The footer's car menu.
@MainActor
struct VehicleSwitcherMenu: View {
    let entries: [VehicleMenuEntry]
    let currentTitle: String
    /// The signed-in brand whose cars are not in the list.
    let otherBrand: (label: String, open: () -> Void)?
    let onSelect: (String) -> Void
    let onManage: () -> Void

    @Environment(\.preferencesStore) private var preferences

    var body: some View {
        Menu {
            if entries.count > 1 {
                ForEach(entries) { entry in
                    Button { onSelect(entry.vin) } label: {
                        Label(entry.label, systemImage: entry.isActive ? "checkmark.circle.fill" : "circle")
                    }
                    .accessibilityLabel(entry.isActive ? L10n.format("%@, selected", entry.label) : entry.label)
                    .keyboardShortcut(entry.shortcutDigit.map {
                        KeyboardShortcut(KeyEquivalent(Character("\($0)")), modifiers: [.option, .control])
                    })
                }
            }
            if let otherBrand {
                if entries.count > 1 { Divider() }
                Button(action: otherBrand.open) {
                    Label(otherBrand.label, systemImage: "arrow.triangle.2.circlepath")
                }
            }
            Divider()
            Button(action: onManage) {
                Label(L10n.text("Add or Manage Vehicles…"), systemImage: "person.crop.circle.badge.plus")
            }
        } label: {
            HStack(spacing: 4) {
                HisSymbol(preferences.activeBrand == .polestar ? "bolt.car" : "car")
                    .hisType(.caption)
                Text(currentTitle)
                    .hisType(.label, weight: .medium)
                    .lineLimit(1)
                    .minimumScaleFactor(0.9)
                    .truncationMode(.tail)
                Image(systemName: "chevron.up.chevron.down")
                    .hisType(.nano, weight: .bold)
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: 155, alignment: .leading)
        }
        .menuStyle(.button)
        .buttonStyle(.pressable)
        .menuIndicator(.hidden)
        .help(L10n.format("%@ · Switch Vehicle (⌃⌥1–9)", currentTitle))
        .accessibilityLabel(L10n.format("Current vehicle: %@. Switch vehicle.", currentTitle))
    }
}
