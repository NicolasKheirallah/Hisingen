import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Hands the Charging Planner's own times to Home Assistant, which then runs them without the Mac.
extension HomeChargingModel {
    static let macPlanComponentVersion = "1.3.0"

    /// The paired charger the planner would command, when Home Assistant can take its plan.
    func macPlanCharger(for vin: String) -> HomeChargingPairing? {
        guard case .charger(let identity) = preferences.plannerExecutor(for: vin),
              let pairing, pairing.identity == identity, pairing.source.supportsPlans,
              pairing.isPaired(toVehicle: vin) else { return nil }
        return pairing
    }

    /// Sends the planner's current times. Throws without leaving a plan behind unless Home Assistant
    /// reports the same times, deadline and minimum back.
    func sendMacPlan(vin: String) async throws {
        guard let target = macPlanCharger(for: vin) else { throw HomeChargingPlanError.notPaired }
        // Two senders would fight over the charger, so a Mac window or a car timer comes first.
        guard preferences.plannerWindow(for: vin) == nil, preferences.carPlanTimer(for: vin) == nil,
              preferences.unconfirmedPlannerStop(for: vin) == nil else {
            throw HomeChargingPlanError.rejected(
                L10n.text("Wait until the running window has ended, or remove the car timer, before sending the plan."))
        }
        let now = dependencies.now()
        guard let record = database.chargingPlans.records(for: vin, limit: 1).first, record.state == .active,
              record.executor == preferences.plannerExecutor(for: vin).storageValue, record.deadline > now else {
            throw HomeChargingPlanError.rejected(L10n.text("There is no current plan to send yet."))
        }
        let powerKw = record.powerKw ?? preferences.electricityChargerPowerKw
        let windows = record.windows.filter { $0.end > now }.map { DateInterval(start: $0.start, end: $0.end) }
        guard !windows.isEmpty, powerKw > 0 else {
            throw HomeChargingPlanError.rejected(L10n.text("There is no current plan to send yet."))
        }
        try await requireMacPlanSupport(chargerID: target.chargerID)

        let rules = preferences.chargingPlanRules(now: now, vin: vin)
        let energyKwh = windows.reduce(0) { $0 + $1.end.timeIntervalSince(max($1.start, now)) / 3_600 } * powerKw
        let request = HomeChargingPlanRequest(
            planID: UUID().uuidString, chargerID: target.chargerID, entities: target.entities,
            target: HomePlanTarget(kind: .addKwh, value: (energyKwh * 10).rounded(.up) / 10),
            deadline: max(record.deadline, windows.map(\.end).max() ?? record.deadline),
            timeZoneIdentifier: target.timeZoneIdentifier, vehicleName: target.chargerName,
            usableCapacityKwh: 0, chargingLossFactor: 1, tibberHome: nil, networkFeeOrePerKwh: 0,
            rateHintKw: powerKw, fixedWindows: windows,
            minimumPercent: rules.minimumPercentage > 0 ? rules.minimumPercentage : nil)
        try await submitPlan(request, vin: vin)
        guard let status = planStatus, request.isHeld(by: status, now: now) else {
            try await cancelPlan()
            throw HomeChargingPlanError.rejected(
                L10n.text("Home Assistant did not report the same plan back, so it was cancelled."))
        }
    }

    private func requireMacPlanSupport(chargerID: String) async throws {
        let client = try homeAssistantClient()
        let version: String?
        do {
            let answer = try await client.callService(
                domain: Self.componentDomain, service: "get_status",
                data: .object(["charger_id": .string(chargerID)]), returnResponse: true)
            version = answer.response?.objectValue?["version"]?.stringValue
        } catch HomeAssistantError.notFound {
            throw HomeChargingPlanError.componentNotInstalled
        }
        // An older component would ignore the times and plan from prices instead.
        guard let version,
              version.compare(Self.macPlanComponentVersion, options: .numeric) != .orderedAscending else {
            throw HomeChargingPlanError.rejected(
                L10n.text("Update the Hisingen component in Home Assistant to 1.3 or later to send plans from this Mac."))
        }
    }
}
