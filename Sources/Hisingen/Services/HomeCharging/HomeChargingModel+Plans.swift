import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension HomeChargingModel {
    // MARK: - Plans (Home Assistant executes)

    static let componentDomain = "hisingen_home_charging"

    private func planCall(_ service: String, _ data: HAJSONValue) async throws -> HomeChargingPlanStatus? {
        if pairing?.source.supportsPlans == false { throw HomeChargingPlanError.needsHomeAssistant }
        guard let pairing, let resolved = client ?? makeClient(for: pairing) else {
            throw HomeChargingPlanError.unreachable
        }
        if client == nil { self.client = resolved }
        let revision = pairingRevision
        let originalID = planRecord?.planID
        let client = resolved
        do {
            let result = try await client.callService(domain: Self.componentDomain, service: service, data: data, returnResponse: true)
            if revision == pairingRevision { componentInstalled = true }
            guard store.planRecord(for: pairing)?.planID == originalID,
                  pairings.contains(where: { $0.identity == pairing.identity && $0.vin == pairing.vin }) else {
                throw CancellationError()
            }
            if revision != pairingRevision && service != "cancel_plan" && service != "submit_plan" {
                throw CancellationError()
            }
            return Self.planStatus(from: result.response, chargerID: pairing.chargerID)
        } catch HomeAssistantError.notFound {
            if revision == pairingRevision { componentInstalled = false }
            throw HomeChargingPlanError.componentNotInstalled
        } catch HomeAssistantError.rejected(let status, let message) where status == 400 && message.lowercased().contains("service") {
            if revision == pairingRevision { componentInstalled = false }
            throw HomeChargingPlanError.componentNotInstalled
        } catch let error as HomeAssistantError {
            if error.isTransient { throw HomeChargingPlanError.unreachable }
            throw HomeChargingPlanError.rejected(Self.reasonText(error))
        }
    }

    /// The component answers with `{state, attributes}`, the same fields the plan sensor holds.
    static func planStatus(from response: HAJSONValue?, chargerID: String) -> HomeChargingPlanStatus? {
        guard let object = response?.objectValue, let state = object["state"]?.stringValue else { return nil }
        return HomeChargingPlanStatus(entity: HAEntityState(
            entityID: HomeChargingPlanEntity.id(chargerID: chargerID), state: state,
            attributes: object["attributes"]?.objectValue ?? [:]))
    }

    /// The plan Home Assistant would run, without starting it.
    func previewPlan(_ request: HomeChargingPlanRequest) async throws -> HomeChargingPlanStatus? {
        try await requirePriceScheduleSupport(for: request)
        return try await planCall("preview_plan", request.actionData)
    }

    func submitPlan(_ request: HomeChargingPlanRequest, vin: String) async throws {
        // A vehicle-specific plan runs only for the vehicle the charger was explicitly paired with.
        guard let pairing, pairing.isPaired(toVehicle: vin), pairing.chargerID == request.chargerID else {
            throw HomeChargingPlanError.notPaired
        }
        let revision = pairingRevision
        try await requirePriceScheduleSupport(for: request)
        guard revision == pairingRevision else { throw CancellationError() }
        let status = try await planCall("submit_plan", request.actionData)
        let now = dependencies.now()
        let record = HomeChargingPlanRecord(planID: request.planID, vin: vin, chargerID: request.chargerID,
                                            deadline: request.deadline, submittedAt: now)
        store.setPlanRecord(record, for: pairing)
        guard revision == pairingRevision else { return }
        planRecord = record
        if let status { planStatus = status }
        nudgePoll()
    }

    func cancelPlan() async throws {
        guard let pairing else { throw HomeChargingPlanError.notPaired }
        let revision = pairingRevision
        let original = planRecord
        let status = try await planCall("cancel_plan", .object(["charger_id": .string(pairing.chargerID)]))
        if var record = original, record.endedAt == nil {
            record.endedAt = dependencies.now()
            store.setPlanRecord(record, for: pairing)
            if revision == pairingRevision { planRecord = record }
        }
        if revision == pairingRevision { planStatus = status }
    }

    func holdPlan() async throws {
        guard let pairing else { throw HomeChargingPlanError.notPaired }
        if let status = try await planCall("pause_plan", .object(["charger_id": .string(pairing.chargerID)])) { planStatus = status }
        nudgePoll()
    }

    /// The range the app will write for a charger current limit. Chargers differ, but every Home
    /// Assistant charger integration exposes a `number` entity whose own min/max is the authority;
    /// this is the outer bound the app is willing to send at all.
    static let chargerCurrentLimitRange = 6...32

    var currentLimitChoices: [Int] {
        let entity = pairing?.entities.currentLimitNumber
        return Self.currentLimitChoices(from: entity.flatMap { table[$0]?.attributes } ?? [:])
    }

    static func currentLimitChoices(from attributes: [String: HAJSONValue]) -> [Int] {
        let minimum = attributes["min"]?.doubleValue ?? 6
        let maximum = attributes["max"]?.doubleValue ?? 32
        let step = attributes["step"]?.doubleValue
        return chargerCurrentLimitRange.filter { amps in
            let value = Double(amps)
            guard value >= minimum, value <= maximum else { return false }
            guard let step else { return true }
            guard step.isFinite, step > 0 else { return false }
            let increments = (value - minimum) / step
            return abs(increments - increments.rounded()) < 1e-8
        }
    }

    /// Sets the charger's current limit through Home Assistant.
    ///
    /// This is the only charger write the app performs beyond charge/pause, and it exists because
    /// it is the one that needs no vendor API: Home Assistant already models the limit as a
    /// writable `number` entity. Returns the reason when it cannot send, and nil on success.
    @discardableResult
    func setChargerCurrentLimit(_ amps: Int) async -> String? {
        guard let pairing else {
            return L10n.text("Hisingen is not connected to a charger yet.")
        }
        guard let entity = pairing.entities.currentLimitNumber else {
            return L10n.text("No writable current-limit entity is mapped for this charger.")
        }
        guard let client else {
            return L10n.text("Hisingen is not connected to Home Assistant yet.")
        }
        let revision = pairingRevision
        do {
            let state: HAEntityState?
            if let cached = table[entity] {
                state = cached
            } else {
                state = try await client.state(of: entity)
            }
            guard revision == pairingRevision, let state else {
                return L10n.text("The charger is unavailable in Home Assistant.")
            }
            guard Self.currentLimitChoices(from: state.attributes).contains(amps) else {
                return L10n.text("Invalid Value")
            }
            _ = try await client.callService(
                domain: "number",
                service: "set_value",
                data: .object([
                    "entity_id": .string(entity),
                    "value": .number(Double(amps)),
                ])
            )
            nudgePoll()
            return nil
        } catch let error as HomeAssistantError {
            return Self.reasonText(error)
        } catch {
            return error.localizedDescription
        }
    }

    func resumePlan() async throws {
        guard let pairing else { throw HomeChargingPlanError.notPaired }
        if let status = try await planCall("resume_plan", .object(["charger_id": .string(pairing.chargerID)])) { planStatus = status }
        nudgePoll()
    }

    func loadComponentInfo() async {
        guard let pairing, pairing.source.supportsPlans else { return }
        do {
            _ = try await planCall("get_status", .object(["charger_id": .string(pairing.chargerID)]))
        } catch {
            // Leave it unknown: a transient failure says nothing about the install.
        }
    }

    /// What the charger really delivers while charging, from its recent sessions, for planning.
    func recentChargingRateKw() -> Double? {
        guard let pairing else { return nil }
        let rate = HomeChargingRate.estimate(fromSessions: database.charging.recentWallboxIntervals(chargerID: pairing.chargerID))
        return rate.flatMap { $0 >= 1 ? $0 : nil }
    }
}
