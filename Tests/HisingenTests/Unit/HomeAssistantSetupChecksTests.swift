import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let now = Date(timeIntervalSince1970: 1_800_000_000)

private func entity(_ id: String, _ state: String, _ attributes: [String: HAJSONValue] = [:],
                    age: TimeInterval = 30) -> HAEntityState {
    HAEntityState(entityID: id, state: state, attributes: attributes, lastReported: now.addingTimeInterval(-age))
}

private func named(_ name: String, unit: String? = nil, deviceClass: String? = nil) -> [String: HAJSONValue] {
    var attributes: [String: HAJSONValue] = ["friendly_name": .string(name)]
    if let unit { attributes["unit_of_measurement"] = .string(unit) }
    if let deviceClass { attributes["device_class"] = .string(deviceClass) }
    return attributes
}

private let map = HomeChargerEntityMap(chargingState: "sensor.nx1_charging_state", power: "sensor.nx1_power",
                                       sessionEnergy: "sensor.nx1_energy", chargingSwitch: "switch.nx1_charging")

private func states(powerUnit: String = "kW", powerID: String = "sensor.nx1_power") -> [HAEntityState] {
    [entity("sensor.nx1_charging_state", "charging", named("Box state")),
     entity(powerID, "7.2", named("Box power", unit: powerUnit, deviceClass: "power")),
     entity("sensor.nx1_energy", "3", named("Box energy", unit: "kWh", deviceClass: "energy")),
     entity("switch.nx1_charging", "on", named("Box charging"))]
}

private func finding(_ role: HomeChargerEntityRole, in findings: [HomeChargerMappingFinding]) -> HomeChargerMappingFinding? {
    findings.first { $0.role == role }
}

@Suite("Home Assistant charger mapping")
struct HomeChargerMappingCheckTests {
    private func check(_ states: [HAEntityState], map chosen: HomeChargerEntityMap = map,
                       fingerprints: [String: HomeEntityFingerprint] = [:]) -> [HomeChargerMappingFinding] {
        HomeChargerMappingCheck.findings(map: chosen, states: states, fingerprints: fingerprints, now: now)
    }

    @Test func aHealthyMappingHasNoProblems() {
        #expect(check(states()).allSatisfy { $0.problem == nil })
    }

    @Test func wrongUnitUnreadableStatusAndMissingRequiredNeedRepair() {
        var chosen = map
        chosen.sessionEnergy = nil
        var table = states(powerUnit: "MW")
        table[0] = entity("sensor.nx1_charging_state", "banana")
        let findings = check(table, map: chosen)
        #expect(finding(.power, in: findings)?.problem == .wrongUnit("MW"))
        #expect(finding(.chargingState, in: findings)?.problem == .unreadableStatus("banana"))
        #expect(finding(.sessionEnergy, in: findings)?.problem == .notMapped)
        #expect(findings.filter(\.needsRepair).count == 3)
    }

    @Test func oldAndUnavailableReadingsAreReportedWithoutAskingForRepair() {
        var table = states()
        table[1] = entity("sensor.nx1_power", "7", named("Box power", unit: "kW"), age: 3_600)
        table[3] = entity("switch.nx1_charging", "unavailable")
        let findings = check(table)
        #expect(finding(.power, in: findings)?.problem == .stale(age: 3_600))
        #expect(finding(.chargingSwitch, in: findings)?.problem == .unavailable)
        #expect(findings.allSatisfy { !$0.needsRepair })
    }

    @Test func aRenamedEntityIsRecognisedByItsRememberedName() {
        let fingerprints = HomeChargerMappingCheck.fingerprints(map: map, states: states())
        var renamed = states(powerID: "sensor.garage_watts")
        renamed.append(entity("sensor.oven_power", "2", named("Oven", unit: "kW", deviceClass: "power")))
        let found = finding(.power, in: check(renamed, fingerprints: fingerprints))
        #expect(found?.problem == .missing)
        #expect(found?.suggestion == "sensor.garage_watts")
    }

    @Test func twoPossibleReplacementsSuggestNeither() {
        let fingerprints = HomeChargerMappingCheck.fingerprints(map: map, states: states())
        var renamed = states(powerID: "sensor.a_power")
        renamed.append(entity("sensor.b_power", "2", named("Box power", unit: "kW", deviceClass: "power")))
        #expect(finding(.power, in: check(renamed, fingerprints: fingerprints))?.suggestion == nil)
    }

    @Test func withoutARememberedNameOnlyTheChargersOwnPrefixCounts() {
        var renamed = states(powerID: "sensor.nx1_active_power")
        renamed.append(entity("sensor.oven_power", "2", named("Oven", unit: "kW", deviceClass: "power")))
        #expect(finding(.power, in: check(renamed))?.suggestion == "sensor.nx1_active_power")
    }

    @Test func accessNeverClaimsControlForANonAdministrator() {
        let access = HomeAssistantAccess(isAdministrator: false, hasSwitchActions: true, hasNumberActions: false)
        let lines = access.explanations(needsNumber: true).joined(separator: " ")
        #expect(lines.contains("not tested"))
        #expect(lines.contains("number actions"))
    }

    @Test func aPairingSavedEarlierStillDecodes() throws {
        let pairing = HomeChargingPairing(baseURL: "http://ha.local:8123", chargerID: "NX1", chargerName: "Box",
                                          entities: map, vin: "V", locationID: nil, locationAlias: "Home")
        var object = try #require(try JSONSerialization.jsonObject(with: JSONEncoder().encode(pairing)) as? [String: Any])
        object["entityFingerprints"] = nil
        object["priceSchedule"] = nil
        let decoded = try JSONDecoder().decode(HomeChargingPairing.self,
                                               from: JSONSerialization.data(withJSONObject: object))
        #expect(decoded.priceSchedule == nil)
        #expect(decoded.entityFingerprints == nil)
    }
}

@Suite("Home Assistant price schedules")
struct HomePriceScheduleTests {
    private func bands(_ values: [(String, String, Double)]) -> HomePriceSchedule {
        HomePriceSchedule(kind: .bands, bands: values.map { HomePriceBand(start: $0.0, end: $0.1, price: $0.2) })
    }

    @Test func bandsAcceptNegativePricesAndMidnight() {
        #expect(bands([("22:00", "06:00", -0.2), ("06:00", "22:00", 2)]).problem == nil)
        #expect(bands([("00:00", "24:00", 1)]).problem == nil)
    }

    @Test func badBandsAreNamed() {
        #expect(bands([]).problem == .noBands)
        #expect(bands([("22:10", "06:00", 1)]).problem == .badTime)
        #expect(bands([("22:00", "06:00", .nan)]).problem == .badPrice)
        #expect(bands([("22:00", "06:00", 1), ("05:00", "07:00", 1)]).problem == .overlap)
        #expect(HomePriceSchedule(kind: .sensor, entityID: "").problem == .noSensor)
    }

    @Test func theRequestCarriesTheScheduleAndTibberAddsNothing() throws {
        var request = HomeChargingPlanRequest(
            planID: "p", chargerID: "NX1", entities: map, target: HomePlanTarget(kind: .addKwh, value: 5),
            deadline: now, timeZoneIdentifier: "Europe/Stockholm", vehicleName: "Car", usableCapacityKwh: 75,
            chargingLossFactor: 1.1, tibberHome: nil, networkFeeOrePerKwh: 0, rateHintKw: 7)
        #expect(request.actionData.objectValue?["price"]?.objectValue?["source"] == nil)
        var schedule = bands([("22:00", "06:00", 1)])
        schedule.currency = "SEK"
        request.priceSchedule = schedule
        let price = try #require(request.actionData.objectValue?["price"]?.objectValue)
        #expect(price["source"]?.stringValue == "bands")
        #expect(price["currency"]?.stringValue == "SEK")
        #expect(price["bands"]?.arrayValue?.count == 1)
    }

    @Test func onlyAComponentThatReadsSchedulesIsAccepted() {
        #expect(!HomePriceSchedule.componentSupports(version: "1.1.0"))
        #expect(HomePriceSchedule.componentSupports(version: "1.2.0"))
        #expect(HomePriceSchedule.componentSupports(version: "1.10.0"))
    }

    @Test func priceSensorsAreThoseWithAPricePerEnergyUnit() {
        #expect(HomePriceSchedule.isPriceSensor(entity("sensor.spot", "1", named("Spot", unit: "öre/kWh"))))
        #expect(!HomePriceSchedule.isPriceSensor(entity("sensor.meter", "1", named("Meter", unit: "kWh"))))
    }
}

@Suite("Solar charging status")
struct HomeSolarStatusTests {
    private func sensor(_ state: String = "charging", updated: TimeInterval = 30, accepted: Double = 8) -> HAEntityState {
        entity("sensor.hisingen_home_charging_solar_nx1", state, [
            "controller": .string("solar"), "limiter": .string("easee"), "limiter_target": .string("EH1"),
            "limit_a": .number(accepted), "requested_a": .number(8), "maximum_current": .number(16),
            "meter_reported_at": .string(HATimestamp.format(now.addingTimeInterval(-90))),
            "updated_at": .string(HATimestamp.format(now.addingTimeInterval(-updated)))
        ])
    }

    @Test func aCurrentReportIsNotStaleAndNamesTheRetainedLimit() {
        let status = HomeSolarStatus(entity: sensor(), chargerID: "NX1")
        #expect(!status.isStale(now: now, isConnected: true))
        #expect(status.requestedAmps == 8)
        #expect(status.mayRetainLimit)
        #expect(status.recoveryText.contains("EH1"))
        #expect(status.recoveryText.contains("16"))
    }

    @Test func oldLostOrMissingReportsAreStale() {
        #expect(HomeSolarStatus(entity: sensor(updated: 600), chargerID: "NX1").isStale(now: now, isConnected: true))
        #expect(HomeSolarStatus(entity: sensor(), chargerID: "NX1").isStale(now: now, isConnected: false))
        let kept = HomeSolarStatus.updated(HomeSolarStatus(entity: sensor(), chargerID: "NX1"), entity: nil, chargerID: "NX1")
        #expect(kept?.isStale(now: now, isConnected: true) == true)
        #expect(HomeSolarStatus.updated(kept, entity: nil, chargerID: "OTHER") == nil)
    }

    @Test func aStoppedControllerIsForgotten() {
        let off = HomeSolarStatus.updated(nil, entity: entity("sensor.s", "off"), chargerID: "NX1")
        #expect(off?.isActive == false)
        #expect(off?.mayRetainLimit == false)
        #expect(HomeSolarStatus.updated(off, entity: nil, chargerID: "NX1") == nil)
    }

    @Test func aRehearsalAnswerIsReadAndWorded() {
        let response = HAJSONValue.object(["scenarios": .array([
            .object(["failure": .string("meter_loss"), "fallback": .string("pauses"), "after_s": .number(300),
                     "limit_a": .number(0), "limit_may_remain": .bool(true)]),
            .object(["failure": .string("home_assistant_restart"), "fallback": .string("keeps_limit"),
                     "after_s": .number(0), "limit_a": .null, "limit_may_remain": .bool(false)])
        ])])
        let rows = HomeSolarRehearsal.parse(response)
        #expect(rows.map(\.failure) == ["meter_loss", "home_assistant_restart"])
        #expect(rows[0].limitText.contains("0 A"))
        #expect(rows[1].limitAmps == nil)
        #expect(HomeSolarRehearsal.parse(nil).isEmpty)
    }

    @Test func theEntityNameMatchesTheComponentsRule() {
        #expect(HomeSolarEntity.id(chargerID: "NX-1") == "sensor.hisingen_home_charging_solar_nx_1")
    }
}

@Suite("Home Assistant mapping inspection", .serialized)
@MainActor
struct HomeChargerInspectionModelTests {
    private func model(_ transport: MockHomeAssistantTransport, scoped: ScopedPreferences) throws -> HomeChargingModel {
        let store = HomeChargingStore(defaults: scoped.defaults, keychain: scoped.keychain)
        try store.saveToken("token")
        store.pairing = HomeChargingPairing(baseURL: "http://127.0.0.1:8123", chargerID: "NX1", chargerName: "Box",
                                            entities: map, vin: "V", locationID: nil, locationAlias: "Home")
        store.address = "http://127.0.0.1:8123"
        return HomeChargingModel(
            preferences: scoped.store, database: VehicleDatabase.inMemory(),
            dependencies: HomeChargingModel.Dependencies(
                transport: transport, socketConnector: nil, tibberSocketConnector: nil, now: { now },
                spotPrices: { _ in [] }, observesWake: false))
    }

    @Test func inspectingReadsOnlyAndReportsANonAdministrator() async throws {
        let transport = MockHomeAssistantTransport()
        transport.route({ MockHomeAssistantTransport.encodedPath($0) == "/api/states" }) { _ in
            .json(#"[{"entity_id":"switch.nx1_charging","state":"on","attributes":{}}]"#)
        }
        transport.route({ MockHomeAssistantTransport.encodedPath($0) == "/api/template" }) { _ in
            .json("{}", status: 401)
        }
        transport.route({ MockHomeAssistantTransport.encodedPath($0) == "/api/services" }) { _ in
            .json(#"[{"domain":"switch","services":{}}]"#)
        }
        let scoped = ScopedPreferences(label: "home-inspect")
        let report = try await model(transport, scoped: scoped).inspectMapping()
        #expect(!report.access.isAdministrator)
        #expect(report.access.hasSwitchActions)
        #expect(finding(.power, in: report.findings)?.problem == .missing)
        #expect(!transport.requests.contains {
            MockHomeAssistantTransport.encodedPath($0).hasPrefix("/api/services/")
        })
    }
}
