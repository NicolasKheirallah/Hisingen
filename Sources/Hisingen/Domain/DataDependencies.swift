import Foundation
@testable import HisingenSupport

/// The reports and rules that take their input from the same reading a card shows.
enum DataDependency: String, CaseIterable, Sendable {
    case chargingHistory, batteryHealthReport, tripReport, tyreAndWarningHistory, mileageLog, airCleaningReport
    case openingAlerts, chargingAlerts, serviceAlerts, warningAlerts, climateAlerts, softwareAlerts
    case convenienceModeAlert, rainAlerts, dailySummary, batteryTriggers, locationTriggers, chargingPlanner

    /// The reading each one needs.
    var features: Set<AppFeature> {
        switch self {
        case .chargingHistory: return [.chargingDetails]
        case .batteryHealthReport: return [.batteryDiagnostics]
        case .tripReport: return [.tripMeters]
        case .tyreAndWarningHistory: return [.tyreAndWarnings]
        case .mileageLog: return [.vehicleHealth]
        case .airCleaningReport: return [.airQuality]
        case .openingAlerts: return [.exteriorStatus]
        case .chargingAlerts, .batteryTriggers, .chargingPlanner: return [.chargingDetails]
        case .serviceAlerts: return [.vehicleHealth]
        case .warningAlerts: return [.tyreAndWarnings, .vehicleHealth]
        case .climateAlerts: return [.climateStatus]
        case .softwareAlerts: return [.softwareUpdates]
        case .convenienceModeAlert: return [.vehicleAvailability]
        case .rainAlerts: return [.exteriorStatus, .vehicleWeather]
        case .dailySummary: return [.chargingDetails, .tyreAndWarnings, .vehicleHealth]
        case .locationTriggers: return [.vehicleLocation]
        }
    }

    var title: String {
        switch self {
        case .chargingHistory: return L10n.text("Charging history")
        case .batteryHealthReport: return L10n.text("Battery health report")
        case .tripReport: return L10n.text("Trip report")
        case .tyreAndWarningHistory: return L10n.text("Tyre and warning history")
        case .mileageLog: return L10n.text("Mileage log")
        case .airCleaningReport: return L10n.text("Air cleaning report")
        case .openingAlerts: return L10n.text("Alerts for open doors and windows")
        case .chargingAlerts: return L10n.text("Charging alerts")
        case .serviceAlerts: return L10n.text("Service alerts")
        case .warningAlerts: return L10n.text("Vehicle warning alerts")
        case .climateAlerts: return L10n.text("Climate alerts")
        case .softwareAlerts: return L10n.text("Software update alerts")
        case .convenienceModeAlert: return L10n.text("Convenience mode alert")
        case .rainAlerts: return L10n.text("Rain alerts")
        case .dailySummary: return L10n.text("Daily summary")
        case .batteryTriggers: return L10n.text("Battery and plug triggers")
        case .locationTriggers: return L10n.text("Location triggers")
        case .chargingPlanner: return L10n.text("Charging planner")
        }
    }

    /// Those in use that would lose an input if `features` stopped being read.
    static func affected(by features: Set<AppFeature>, inUse: Set<DataDependency>) -> [DataDependency] {
        allCases.filter { inUse.contains($0) && !$0.features.isDisjoint(with: features) }
    }
}

extension TabComposition {
    /// The readings that at least one card on a visible tab shows.
    var shownFeatures: Set<AppFeature> {
        Set(visibleTabs().flatMap { tab in
            renderableItems(for: tab).filter { shows($0, on: tab) }
                .compactMap { TabItemCatalog.item($0)?.feature }
        })
    }
}
