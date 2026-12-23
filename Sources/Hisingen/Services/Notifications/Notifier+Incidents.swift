import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension Notifier {
    /// Closes incidents the car's fresh readings show to be over, so the next occurrence alerts again.
    func recoverIncidents(current: VehicleState) {
        var incidents = AlertIncidents.load(from: defaults)
        let before = incidents
        let warnings = warningLabels(current)
        let threshold = preferences.plugInReminderThreshold
        incidents.recover(vin: current.identity.vin) { condition in
            Self.isRecovered(condition, state: current, warnings: warnings, plugInThreshold: threshold)
        }
        if incidents != before { incidents.save(to: defaults) }
    }

    /// True only when a fresh reading says the condition has ended. A missing or old reading is
    /// unknown, which keeps the incident open.
    nonisolated static func isRecovered(_ condition: String, state: VehicleState, warnings: Set<String>,
                                        plugInThreshold: Int) -> Bool {
        let charging = state.hasFreshReading(.charging)
        let openings = state.hasFreshReading(.openings)
        if condition.hasPrefix("warning:") {
            return state.hasFreshReading(.health) && !warnings.contains(String(condition.dropFirst("warning:".count)))
        }
        if condition.hasPrefix("low-"), let level = Int(condition.dropFirst("low-".count)) {
            return state.hasFreshReading(.battery) && state.energy.batteryPercentage.map { $0 > Double(level) } == true
        }
        switch condition {
        case "openings":
            return openings && state.exteriorStatus.map { $0.itemsNeedingAttention.isEmpty } == true
        case "rain-windows", "rain-ahead-windows":
            return openings && state.exteriorStatus != nil && !hasOpenWindow(state)
        case "evening-unlocked":
            return state.hasFreshReading(.locks) && state.exteriorStatus?.isLocked == true
        case "alarm":
            return openings && state.exteriorStatus?.alarmTriggered == false
        case "stale":
            return !state.isStale()
        case "slow-charging":
            return charging && (!state.isCharging || state.energy.powerWatts.map { $0 >= 2_000 } == true)
        case "convenience":
            return state.hasFreshReading(.availability, maximumAge: 3_600) && !convenienceModeCondition(state)
        case "charging-fault":
            return charging && state.energy.chargingState.isRecognised
                && state.energy.chargingState != .fault && state.energy.connection != .fault
        case "charging-interrupted":
            return charging && (state.isCharging || state.isComplete || state.energy.connection == .disconnected)
        case "plugin-reminder":
            return charging && state.hasFreshReading(.battery) && state.energy.batteryPercentage != nil
                && !plugInReminderCondition(state, threshold: plugInThreshold)
        case "service-due":
            return state.hasFreshReading(.health) && !serviceDueSoon(state.maintenance.service)
        case "software-failed":
            return state.softwareInfo.map { $0.state != .failed && $0.state != .unknown } == true
        case "climate-warning":
            return state.hasFreshReading(.climateStatus)
                && state.climateStatus.map { ($0.climateWarnings ?? []).isEmpty } == true
        default:
            return false
        }
    }
}
