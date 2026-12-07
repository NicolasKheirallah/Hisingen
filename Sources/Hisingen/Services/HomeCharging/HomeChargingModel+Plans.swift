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
        let client = resolved
        do {
            let result = try await client.callService(domain: Self.componentDomain, service: service, data: data, returnResponse: true)
            componentInstalled = true
            return Self.planStatus(from: result.response, chargerID: pairing.chargerID)
        } catch HomeAssistantError.notFound {
            componentInstalled = false
            throw HomeChargingPlanError.componentNotInstalled
        } catch HomeAssistantError.rejected(let status, let message) where status == 400 && message.lowercased().contains("service") {
            componentInstalled = false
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
        try await planCall("preview_plan", request.actionData)
    }

    func submitPlan(_ request: HomeChargingPlanRequest, vin: String) async throws {
        // A vehicle-specific plan runs only for the vehicle the charger was explicitly paired with.
        guard let pairing, pairing.isPaired(toVehicle: vin), pairing.chargerID == request.chargerID else {
            throw HomeChargingPlanError.notPaired
        }
        let status = try await planCall("submit_plan", request.actionData)
        let now = dependencies.now()
        let record = HomeChargingPlanRecord(planID: request.planID, vin: vin, chargerID: request.chargerID,
                                            deadline: request.deadline, submittedAt: now)
        planRecord = record
        store.setPlanRecord(record, for: pairing)
        if let status { planStatus = status }
        nudgePoll()
    }

    func cancelPlan() async throws {
        guard let pairing else { throw HomeChargingPlanError.notPaired }
        let status = try await planCall("cancel_plan", .object(["charger_id": .string(pairing.chargerID)]))
        if var record = planRecord, record.endedAt == nil {
            record.endedAt = dependencies.now()
            planRecord = record
            store.setPlanRecord(record, for: pairing)
        }
        planStatus = status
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

    static func clampedCurrentLimit(_ amps: Int, within range: ClosedRange<Int> = chargerCurrentLimitRange) -> Int {
        min(max(amps, range.lowerBound), range.upperBound)
    }

    /// What the paired charger's current-limit entity accepts right now: the entity's own range
    /// inside the outer bound, or the outer bound until the poll has read the entity.
    var currentLimitRange: ClosedRange<Int> {
        Self.currentLimitRange(in: table, entity: pairing?.entities.currentLimitNumber)
    }

    static func currentLimitRange(in table: [String: HAEntityState], entity: String?) -> ClosedRange<Int> {
        entity.flatMap { table[$0] }
            .map { currentLimitRange(fromEntityAttributes: $0.attributes) }
            ?? chargerCurrentLimitRange
    }

    /// The outer bound narrowed to what the charger's own `number` entity accepts. Home Assistant
    /// publishes that as `min` and `max` attributes; a missing, non-numeric or contradictory pair
    /// leaves the outer bound alone.
    static func currentLimitRange(fromEntityAttributes attributes: [String: HAJSONValue]) -> ClosedRange<Int> {
        let outer = chargerCurrentLimitRange
        guard let minimum = attributes["min"]?.doubleValue, let maximum = attributes["max"]?.doubleValue,
              abs(minimum) < 1_000_000, abs(maximum) < 1_000_000 else { return outer }
        let lower = max(outer.lowerBound, Int(minimum.rounded(.up)))
        let upper = min(outer.upperBound, Int(maximum.rounded(.down)))
        return lower <= upper ? lower...upper : outer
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
        // The entity's own range is the authority; the outer bound only caps what is ever sent.
        // The poll already holds the entity, so the write needs no read of its own. Without it, a
        // failed read is not a failed write, and the outer bound applies.
        var range = currentLimitRange
        if table[entity] == nil, let state = (try? await client.state(of: entity)) ?? nil {
            range = Self.currentLimitRange(fromEntityAttributes: state.attributes)
        }
        let clamped = Self.clampedCurrentLimit(amps, within: range)
        do {
            _ = try await client.callService(
                domain: "number",
                service: "set_value",
                data: .object([
                    "entity_id": .string(entity),
                    "value": .number(Double(clamped)),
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
        } catch HomeChargingPlanError.componentNotInstalled {
            componentInstalled = false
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
