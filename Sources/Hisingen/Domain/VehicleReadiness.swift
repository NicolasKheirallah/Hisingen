import Foundation
@testable import HisingenSupport

struct VehicleReadiness {
    enum Status: Equatable { case reported, attention, unknown }
    struct Check: Identifiable {
        let id: String
        let title: String
        let detail: String
        let status: Status
    }

    static func checks(_ state: VehicleState, lowBatteryThreshold: Int, now: Date = Date()) -> [Check] {
        var checks: [Check] = []
        if state.powertrain.hasElectricRange {
            let battery = state.energy.batteryPercentage
            let fresh = state.hasFreshReading(.battery, now: now)
            checks.append(Check(id: "battery", title: L10n.text("Battery"),
                                detail: battery.map { Format.percent($0) } ?? L10n.text("Unavailable"),
                                status: fresh ? battery.map { $0 <= Double(lowBatteryThreshold) ? .attention : .reported } ?? .unknown : .unknown))
        }
        if state.powertrain.hasFuelRange {
            let fresh = state.hasFreshReading(.fuel, now: now)
            checks.append(Check(id: "fuel", title: L10n.text("Fuel"),
                                detail: state.fuelSystem.levelPercent.map { Format.percent($0) } ?? L10n.text("Unavailable"),
                                status: fresh && state.fuelSystem.levelPercent != nil ? .reported : .unknown))
        }
        let locked = state.exteriorStatus?.isLocked
        checks.append(Check(id: "locks", title: L10n.text("Locks"),
                            detail: locked.map { L10n.text($0 ? "Locked" : "Unlocked") } ?? L10n.text("Unavailable"),
                            status: !state.hasFreshReading(.locks, now: now) || locked == nil ? .unknown : locked == true ? .reported : .attention))
        if let exterior = state.exteriorStatus, !exterior.openings.isEmpty {
            let open = exterior.itemsNeedingAttention
            checks.append(Check(id: "openings", title: L10n.text("Doors & Openings"),
                                detail: open.isEmpty ? L10n.text("No reported openings are open.") : open.map(\.displayName).joined(separator: ", "),
                                status: !state.hasFreshReading(.openings, now: now) || exterior.openings.contains(where: { $0.state == .unknown })
                                    ? .unknown : open.isEmpty ? .reported : .attention))
        }
        let warnings = state.maintenance.details?.warnings ?? []
        checks.append(Check(id: "health", title: L10n.text("Vehicle Health"),
                            detail: warnings.isEmpty ? L10n.text("No active warnings reported") : warnings.map(\.displayName).joined(separator: ", "),
                            status: !state.hasFreshReading(.health, now: now) || state.maintenance.details?.reportedWarnings.isEmpty != false
                                ? .unknown : warnings.isEmpty ? .reported : .attention))
        return checks
    }

    struct DepartureAssessment: Equatable {
        let message: String
        var estimateDestination: String? = nil
        var missingInputs: [String] = []
        var completion: Date?
    }

    static func assessDeparture(_ state: VehicleState, departure: Date, now: Date = Date()) -> DepartureAssessment {
        guard departure > now else { return .init(message: L10n.text("Choose a future departure time.")) }
        let targetObservation = state.freshness.commandObservations?[.chargeTarget]
        let targetDate = state.energy.targetPercentageReportedAt
            ?? (targetObservation?.isCached == false ? targetObservation?.fetchedAt : nil)
        let awaitingTarget = state.commandState.receipts.contains {
            $0.status.isAwaiting && $0.command?.descriptor.displayField == .chargeTarget
        }
        let targetCurrent = !awaitingTarget && !state.freshness.isCached && targetObservation?.isCached != true
            && targetDate.map { (-60...600).contains(now.timeIntervalSince($0)) } == true
        let validBattery = state.hasFreshReading(.battery, now: now)
            && state.energy.batteryPercentage.map { (0...100).contains($0) } == true
        let validTarget = targetCurrent && state.energy.targetPercentage.map { (1...100).contains($0) } == true
        guard validBattery, validTarget, let battery = state.energy.batteryPercentage,
              let target = state.energy.targetPercentage else {
            var missing: [String] = []
            if !validBattery { missing.append(VehicleReading.battery.title) }
            if !validTarget { missing.append(L10n.text("Charge target")) }
            let message = missing.count == 1
                ? L10n.format("A current reading is needed for %@.", missing[0])
                : L10n.text("Fresh battery and charge-target readings are required.")
            return .init(message: message, missingInputs: missing)
        }
        if battery >= Double(target) {
            return .init(message: L10n.text("The reported charge target has been reached."))
        }
        guard state.hasFreshReading(.charging, now: now) else {
            return .init(message: L10n.text("No current charging estimate is available for this departure."),
                         missingInputs: [VehicleReading.charging.title])
        }
        guard state.energy.connection != .disconnected && state.energy.connection != .fault, state.isCharging else {
            return .init(message: state.chargingExplanation)
        }
        guard
              let minutes = state.remainingChargingMinutes, let timestamp = state.reportedDate(for: .charging) else {
            return .init(message: L10n.text("No current charging estimate is available for this departure."),
                         missingInputs: [VehicleReading.charging.title])
        }
        let completion = timestamp.addingTimeInterval(TimeInterval(minutes) * 60)
        guard completion > now else {
            return .init(message: L10n.text("The charging estimate needs a new vehicle reading."),
                         missingInputs: [VehicleReading.charging.title])
        }
        let message = completion <= departure
            ? L10n.text("The current vehicle estimate finishes before departure.")
            : L10n.text("The current vehicle estimate finishes after departure.")
        return .init(message: message, estimateDestination: state.chargingEstimateDestination, completion: completion)
    }
}
