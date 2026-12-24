import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Condition requirements")
@MainActor
struct ConditionRequirementTests {
    private let now = Date(timeIntervalSince1970: 1_790_000_000)

    private func state(battery: Double? = 30, plugged: Bool = true, at date: Date) -> VehicleState {
        var state = vehicle(battery: battery, connection: plugged ? .connected : .disconnected)
        state.freshness.fetchedAt = date
        state.freshness.vehicleReportedAt = date
        state.freshness.readingDates = [:]
        return state
    }

    private func obstacle(_ requirements: [ConditionRequirement], _ state: VehicleState?, location: Bool = true)
        -> ConditionRequirement.Verdict? {
        ConditionRequirement.obstacle(requirements, state: state, places: [], locationAllowed: location, now: now)
    }

    @Test func allRequirementsMustHold() {
        let both = [ConditionRequirement(kind: .pluggedIn), ConditionRequirement(kind: .batteryBelow, value: 50)]
        #expect(obstacle(both, state(at: now)) == nil)
        #expect(obstacle(both, state(battery: 70, at: now)) == .notMet)
        #expect(obstacle(both, state(plugged: false, at: now)) == .notMet)
    }

    @Test func missingOldAndDisallowedReadingsBlockWithAReason() {
        let battery = [ConditionRequirement(kind: .batteryBelow, value: 50)]
        #expect(obstacle(battery, nil)?.reason != nil)
        #expect(obstacle(battery, state(battery: nil, at: now))?.reason != nil)
        #expect(obstacle(battery, state(at: now.addingTimeInterval(-7 * 3_600)))?.reason != nil)
        #expect(obstacle([ConditionRequirement(kind: .colderThan, value: 0)], state(at: now))?.reason != nil, "no weather")
        #expect(obstacle([ConditionRequirement(kind: .atPlace)], state(at: now), location: false)?.reason != nil)
        #expect(obstacle([ConditionRequirement(kind: .atPlace, placeID: "place-gone")], state(at: now))?.reason != nil)
    }

    @Test func aBlockedTriggerSendsNothingAndKeepsTheReason() async {
        let preferences = PreferencesStore(defaults: UserDefaults(suiteName: "requirement-\(UUID().uuidString)")!)
        var trigger = ConditionTrigger(event: .batteryBelow, batteryPercent: 50, command: .lock)
        trigger.requirements = [ConditionRequirement(kind: .colderThan, value: 0)]
        preferences.conditionTriggers = [trigger]
        var sent = 0
        let controller = ConditionTriggerController(
            preferences: preferences, send: { _, _ in sent += 1; return .sent }, runRoutine: { _, _ in .sent },
            currentPrice: { nil }, now: { [now] in now })
        for level in [60.0, 40.0] { await controller.vehicleStateDidUpdate(state(battery: level, at: now)) }
        #expect(sent == 0)
        #expect(preferences.conditionTriggerBlock(for: trigger.id) != nil)
    }

    @Test func triggersSavedWithoutRequirementsStillDecode() throws {
        let data = try JSONEncoder().encode([ConditionTrigger(event: .pluggedIn, command: .lock)])
        let decoded = try JSONDecoder().decode([ConditionTrigger].self, from: data)
        #expect(decoded.first?.requirements == nil)
    }
}
