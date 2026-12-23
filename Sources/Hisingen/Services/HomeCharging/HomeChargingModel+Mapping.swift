import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The solar sensor's name, built by the same rule as the plan sensor's.
enum HomeSolarEntity {
    static func id(chargerID: String) -> String {
        "sensor.hisingen_home_charging_solar_\(HomeChargingPlanEntity.slug(chargerID))"
    }
}

extension HomeChargingModel {
    func homeAssistantClient() throws -> HomeAssistantClient {
        guard let pairing, pairing.source.supportsPlans else { throw HomeChargingPlanError.needsHomeAssistant }
        guard let resolved = client ?? makeClient(for: pairing) else { throw HomeChargingPlanError.unreachable }
        return resolved
    }

    /// Checks the paired charger's entities and what the token may do. Nothing here calls an
    /// action, so no switch or limit changes. The template read succeeds for administrators only.
    func inspectMapping() async throws -> HomeChargerMappingReport {
        let client = try homeAssistantClient()
        guard let pairing else { throw HomeChargingPlanError.notPaired }
        let states = try await client.states()
        let isAdministrator: Bool
        do {
            _ = try await client.renderTemplate("{{ 1 }}")
            isAdministrator = true
        } catch HomeAssistantError.forbidden, HomeAssistantError.unauthorized {
            isAdministrator = false
        }
        let domains = try await client.actionDomains()
        let findings = HomeChargerMappingCheck.findings(
            map: pairing.entities, states: states, fingerprints: pairing.entityFingerprints ?? [:],
            now: dependencies.now())
        // A pairing saved before fingerprints existed learns them while its ids still match.
        if pairing == self.pairing, !findings.contains(where: { $0.problem == .missing }) {
            let learned = HomeChargerMappingCheck.fingerprints(map: pairing.entities, states: states)
            if learned != pairing.entityFingerprints { updatePairing { $0.entityFingerprints = learned } }
        }
        let access = HomeAssistantAccess(isAdministrator: isAdministrator,
                                         hasSwitchActions: domains.contains("switch"),
                                         hasNumberActions: domains.contains("number"))
        return HomeChargerMappingReport(findings: findings, access: access, states: states)
    }

    /// Saves a repaired mapping and reconnects with it.
    func applyMapping(_ map: HomeChargerEntityMap, states: [HAEntityState], to target: HomeChargingPairing) {
        guard var current = pairing, current.identity == target.identity else { return }
        current.entities = map
        current.entityFingerprints = HomeChargerMappingCheck.fingerprints(map: map, states: states)
        pair(current)
    }

    /// Price sensors Home Assistant lists, and the currency it is set to.
    func priceScheduleChoices() async throws -> (sensors: [DiscoveredEntity], currency: String?) {
        let client = try homeAssistantClient()
        let states = try await client.states()
        let config = try await client.config()
        let sensors = states.filter(HomePriceSchedule.isPriceSensor)
            .map { DiscoveredEntity(id: $0.entityID, name: $0.friendlyName ?? $0.entityID, domain: $0.domain) }
            .sorted { $0.id < $1.id }
        return (sensors, config.currencyCode)
    }

    /// A component older than the price sources would ignore them and plan from Tibber, so the
    /// request is refused. A failed version read is left to the plan call to report.
    func requirePriceScheduleSupport(for request: HomeChargingPlanRequest) async throws {
        guard request.priceSchedule != nil, let client = try? homeAssistantClient() else { return }
        let answer = try? await client.callService(
            domain: Self.componentDomain, service: "get_status",
            data: .object(["charger_id": .string(request.chargerID)]), returnResponse: true)
        guard let version = answer?.response?.objectValue?["version"]?.stringValue,
              !HomePriceSchedule.componentSupports(version: version) else { return }
        throw HomeChargingPlanError.rejected(
            L10n.text("Update the Hisingen component in Home Assistant to 1.2 or later to use this price source."))
    }
}

extension HomeChargingModel {
    /// Asks the component what an overnight failure would leave behind. The action sends nothing.
    func rehearseSolarFailure() async throws -> [HomeSolarRehearsal] {
        let client = try homeAssistantClient()
        guard let pairing else { throw HomeChargingPlanError.notPaired }
        do {
            let answer = try await client.callService(
                domain: Self.componentDomain, service: "rehearse_solar_failure",
                data: .object(["charger_id": .string(pairing.chargerID)]), returnResponse: true)
            return HomeSolarRehearsal.parse(answer.response)
        } catch HomeAssistantError.notFound {
            throw HomeChargingPlanError.rejected(Self.rehearsalNeedsUpdate)
        } catch HomeAssistantError.rejected(let status, _) where status == 400 {
            throw HomeChargingPlanError.rejected(Self.rehearsalNeedsUpdate)
        }
    }

    private static var rehearsalNeedsUpdate: String {
        L10n.text("Update the Hisingen component in Home Assistant to 1.2 or later to rehearse a failure.")
    }
}

extension HomeChargingModel {
    /// The chosen inverter and battery sensors as last read, in a fixed order.
    var energyReadings: [HomeEnergyReading] {
        guard let sources = pairing?.energySources else { return [] }
        return HomeEnergySources.Role.allCases.compactMap { role in
            sources[role].map { HomeEnergyReading.read(role, entity: table[$0]) }
        }
    }

    func energySourceChoices() async throws -> [DiscoveredEntity] {
        try await homeAssistantClient().states().filter(HomeEnergySources.isPowerSensor)
            .map { DiscoveredEntity(id: $0.entityID, name: $0.friendlyName ?? $0.entityID, domain: $0.domain) }
            .sorted { $0.id < $1.id }
    }
}
