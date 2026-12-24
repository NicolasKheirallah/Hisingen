import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Rule effects")
@MainActor
struct RuleEffectTests {
    private func store() -> PreferencesStore {
        PreferencesStore(defaults: UserDefaults(suiteName: "effect-\(UUID().uuidString)")!)
    }

    @Test func aNotificationRuleNeverReachesTheCommandDispatcher() async {
        let preferences = store()
        let trigger = ConditionTrigger(event: .chargingStopped, command: .lock)
        preferences.conditionTriggers = [trigger]
        preferences.ruleEffects = [trigger.id.uuidString: .notify]
        var sent = 0, performed: [RuleEffect] = []
        let controller = ConditionTriggerController(
            preferences: preferences, send: { _, _ in sent += 1; return .sent },
            runRoutine: { _, _ in sent += 1; return .sent }, currentPrice: { nil },
            perform: { effect, _, _ in performed.append(effect) })
        for state in [ChargingState.charging, .charging, .complete, .complete] {
            var reading = vehicle()
            reading.energy.chargingState = state
            await controller.vehicleStateDidUpdate(reading)
        }
        #expect(sent == 0)
        #expect(performed == [.notify], "one transition, however many readings repeat it")
    }

    @Test func newEventsNeedAKnownChange() {
        let unlocked = ConditionTrigger(event: .unlocked, command: .lock)
        #expect(unlocked.fires(locked: true, to: false))
        #expect(!unlocked.fires(locked: nil, to: false))
        #expect(!unlocked.fires(locked: false, to: false))
        let started = ConditionTrigger(event: .chargingStarted, command: .lock)
        #expect(started.fires(charging: false, to: true))
        #expect(!started.fires(charging: nil, to: true))
    }

    @Test func chargeValuesNeedPermissionAndARange() {
        #expect(!AutomationCommandPolicy.allowsFromRule(.setChargeTarget(80), chargeValues: false))
        #expect(AutomationCommandPolicy.allowsFromRule(.setChargeTarget(80), chargeValues: true))
        #expect(!AutomationCommandPolicy.allowsFromRule(.setChargeTarget(10), chargeValues: true))
        #expect(!AutomationCommandPolicy.allowsFromRule(.setAmpLimit(64), chargeValues: true))
        #expect(!AutomationCommandPolicy.allowsFromRule(.unlock, chargeValues: true))
        #expect(AutomationCommandPolicy.allowsFromRule(.lock, chargeValues: false))
    }

    @Test func webhooksAreMinimalValidatedAndNotRepeated() async throws {
        #expect(RuleEffect.webhookURL("http://example.com/x") == nil)
        #expect(RuleEffect.webhookURL("https://user@example.com") == nil)
        #expect(RuleEffect.webhookURL("http://hub.local/x") != nil)
        let id = UUID(), preferences = store()
        var bodies: [Data] = [], clock = Date(timeIntervalSince1970: 1_790_000_000)
        let runner = RuleEffectRunner(preferences: preferences, notify: { _, _ in },
                                      post: { _, body in bodies.append(body); return "offline" }, now: { clock })
        await runner.run(.webhook(url: "https://example.com/hook"), ruleID: id, kind: "Arrive")
        await runner.run(.webhook(url: "https://example.com/hook"), ruleID: id, kind: "Arrive")
        #expect(bodies.count == 1)
        #expect(preferences.ruleEffectFailure(for: id) == "offline")
        let fields = try #require(JSONSerialization.jsonObject(with: bodies[0]) as? [String: String])
        #expect(Set(fields.keys) == ["source", "rule", "trigger", "time"])
        clock += RuleEffectRunner.cooldown
        await runner.run(.webhook(url: "https://example.com/hook"), ruleID: id, kind: "Arrive")
        #expect(bodies.count == 2)
    }
}
