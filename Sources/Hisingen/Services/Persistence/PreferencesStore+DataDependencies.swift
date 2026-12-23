import Foundation
@testable import HisingenDomain

extension PreferencesStore {
    /// History reports count while history is stored. Alerts and rules count while they are on.
    var dataDependenciesInUse: Set<DataDependency> {
        var used: Set<DataDependency> = []
        if storeChargingHistory {
            used.formUnion([.chargingHistory, .batteryHealthReport, .tripReport, .tyreAndWarningHistory,
                            .mileageLog, .airCleaningReport])
        }
        if features.contains(.notifications) {
            if notifyOpeningsLeftOpen || notifyEveningUnlocked { used.insert(.openingAlerts) }
            if notifyChargingStarted || notifyChargingComplete || notifyChargingProblem || notifyLowBattery
                || notifyPlugInReminder || notifySlowCharging || notifyChargerConnection {
                used.insert(.chargingAlerts)
            }
            if notifyServiceDue { used.insert(.serviceAlerts) }
            if notifyVehicleWarnings { used.insert(.warningAlerts) }
            if notifyClimateChanges { used.insert(.climateAlerts) }
            if notifySoftwareUpdates { used.insert(.softwareAlerts) }
            if notifyUsageModeConvenience { used.insert(.convenienceModeAlert) }
            if notifyRainWithWindowsOpen { used.insert(.rainAlerts) }
            if notifyDailySummary { used.insert(.dailySummary) }
        }
        if conditionTriggers.contains(where: { $0.isEnabled && !$0.event.watchesPrice }) { used.insert(.batteryTriggers) }
        if locationTriggers.contains(where: \.isEnabled) { used.insert(.locationTriggers) }
        if features.contains(.smartChargingPlanner) { used.insert(.chargingPlanner) }
        return used
    }
}
