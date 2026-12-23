import AppKit
@testable import HisingenDomain
@testable import HisingenSupport

/// The status menu's Exceptions submenu: only what needs a look, for every car.
extension StatusItemController {
    private static let exceptionsSeenKey = "exceptions_seen_warnings_v1"

    private func exceptionInputs(now: Date = Date()) -> [FleetExceptions.Input] {
        let fleet = self.fleet
        return fleet.vehicles.map { vin in
            let state = fleet.snapshot(for: vin)
            let name = Self.exceptionName(vin: vin, state: state, cars: cars, preferences: preferences)
            guard let state else { return FleetExceptions.Input(vin: vin, name: name, hasReading: false) }
            let features = preferences.features
            let warnings = ExceptionsCard.attentionRows(
                state: state, features: features,
                dismissedSoftwareEventIdentifier: preferences.dismissedSoftwareEventIdentifier(for: vin)
            ).map { "\($0.key): \($0.value)" }
            return FleetExceptions.Input(
                vin: vin, name: name,
                warningsKnown: (features.contains(.exteriorStatus) && state.hasFreshReading(.openings, now: now, maximumAge: 86_400))
                    || ((features.contains(.vehicleHealth) || features.contains(.tyreAndWarnings))
                        && state.hasFreshReading(.health, now: now, maximumAge: 86_400)),
                warnings: warnings,
                staleDetail: state.isStale(at: now) ? state.freshnessDescription : nil,
                stalledPlan: database.chargingPlans.records(for: vin, limit: 1).first?.stallText(now: now))
        }
    }

    static func exceptionName(vin: String, state: VehicleState?, cars: [CarSummary],
                                      preferences: PreferencesStore) -> String {
        if let state {
            return preferences.formattedVehicleTitle(
                vin: vin, modelName: state.identity.modelName, modelYear: state.identity.modelYear,
                registrationNo: state.identity.registrationNo, fallbackBrand: state.model.brand)
        }
        if let car = cars.first(where: { $0.vin == vin }) { return car.displayTitle(preferences: preferences) }
        return preferences.privacyRedactionEnabled ? preferences.activeBrand.displayName : vin
    }

    func exceptionsMenuItem() -> NSMenuItem {
        let seen = preferences.d.dictionary(forKey: Self.exceptionsSeenKey) as? [String: [String]] ?? [:]
        let exceptions = FleetExceptions(inputs: exceptionInputs(), seen: seen)
        return Self.exceptionsMenuItem(exceptions, target: self)
    }

    static func exceptionsMenuItem(_ exceptions: FleetExceptions, target: NSObject?) -> NSMenuItem {
        let title: String
        switch exceptions.status {
        case .allClear: title = L10n.text("Exceptions: All Clear")
        case .attention(let count): title = L10n.format("Exceptions: %d", count)
        case .unknown: title = L10n.text("Exceptions: Unknown")
        }
        let menu = NSMenu()
        if exceptions.status == .allClear {
            menu.addItem(withTitle: L10n.text("No car has anything to report."), action: nil, keyEquivalent: "")
        }
        for car in exceptions.cars {
            let header = menu.addItem(withTitle: L10n.format("%@: Open Details", car.name),
                                      action: #selector(contextOpenException(_:)), keyEquivalent: "")
            header.representedObject = car.vin
            header.target = target
            for entry in car.items {
                let text: String
                switch entry.kind {
                case .warning: text = entry.text
                case .newWarning: text = L10n.format("New: %@", entry.text)
                case .clearedWarning: text = L10n.format("Cleared: %@", entry.text)
                case .stalledPlan: text = L10n.format("Charging plan stalled: %@", entry.text)
                case .stale: text = L10n.format("Stale readings: %@", entry.text)
                case .unknown: text = L10n.text("Warnings unknown. No current reading.")
                }
                menu.addItem(withTitle: text, action: nil, keyEquivalent: "").indentationLevel = 1
            }
        }
        if exceptions.cars.contains(where: { $0.items.contains { $0.kind == .newWarning || $0.kind == .clearedWarning } }) {
            menu.addItem(.separator())
            menu.addItem(withTitle: L10n.text("Mark Warnings as Seen"),
                         action: #selector(contextMarkExceptionsSeen), keyEquivalent: "").target = target
        }
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.submenu = menu
        return item
    }

    @objc func contextOpenException(_ sender: NSMenuItem) {
        guard let vin = sender.representedObject as? String else { return }
        selectCar(vin)
        openPopover()
    }

    @objc func contextMarkExceptionsSeen() {
        let previous = preferences.d.dictionary(forKey: Self.exceptionsSeenKey) as? [String: [String]] ?? [:]
        preferences.d.set(FleetExceptions.seen(after: exceptionInputs(), previous: previous),
                          forKey: Self.exceptionsSeenKey)
    }
}
