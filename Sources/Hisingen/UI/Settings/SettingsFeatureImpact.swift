import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// What stops working when one data or remote-control switch is off.
@MainActor
enum SettingsFeatureImpact {
    static func message(for feature: AppFeature) -> String? {
        let cards = TabItemCatalog.all.filter { $0.feature == feature }.map(\.title)
        let controls = NowQuickControl.allCases.filter { $0.feature == feature }.map(\.title)
        let alerts = alerts(needing: feature).map(\.title)
        let lines = [
            line(L10n.text("Cards: %@"), cards),
            line(L10n.text("Controls on Now: %@"), controls),
            line(L10n.text("Alerts: %@"), alerts),
            automations(needing: feature)
        ].compactMap { $0 }
        guard !lines.isEmpty else { return nil }
        return ([L10n.text("Turning this off also affects:")] + lines).joined(separator: "\n")
    }

    /// The alerts that read this feature's data. They stay switched on without it and never fire.
    static func alerts(needing feature: AppFeature) -> [AlertKind] {
        switch feature {
        case .chargingDetails: [.slowCharging, .cable]
        case .exteriorStatus: [.openings, .evening, .rain]
        case .tyreAndWarnings: [.warnings]
        case .vehicleHealth: [.service]
        case .softwareUpdates: [.software]
        case .climateStatus: [.climate]
        case .vehicleWeather, .vehicleLocation: [.rain]
        case .smartChargingPlanner: [.plannerWindow, .plannerPrices]
        default: []
        }
    }

    private static func automations(needing feature: AppFeature) -> String? {
        switch feature {
        case .vehicleLocation: L10n.text("Automations: arrival and departure")
        case .remoteClimate: L10n.text("Automations: calendar preconditioning")
        case .remoteCharging: L10n.text("Automations: automatic charging start")
        default: nil
        }
    }

    private static func line(_ format: String, _ names: [String]) -> String? {
        var seen = Set<String>()
        let unique = names.filter { seen.insert($0).inserted }
        guard !unique.isEmpty else { return nil }
        return String(format: format, locale: L10n.displayLocale, unique.formatted(.list(type: .and).locale(L10n.displayLocale)))
    }
}
