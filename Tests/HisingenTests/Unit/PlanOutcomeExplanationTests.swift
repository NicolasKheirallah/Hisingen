import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

private func record() -> ChargingPlanRecord {
    ChargingPlanRecord(vin: "CAR1", createdAt: base, revision: 1, targetPercentage: 80, deadline: hour(6),
                       hasReadyBy: true, executor: "vehicle", windows: [.init(start: hour(1), end: hour(4))],
                       startPercentage: 40)
}

private func seen(_ now: Double, level: Double, charging: Bool, limit: Int = 80, plugged: Bool = true) -> ChargingPlanObservation {
    ChargingPlanObservation(now: hour(now), battery: level, batteryAt: hour(now), isCharging: charging,
                            isPluggedIn: plugged, chargingAt: hour(now), chargeLimit: limit)
}

@Suite("Why a plan fell short")
struct PlanOutcomeExplanationTests {
    @Test func aPauseAndALowLimitAreListedInTimeOrderApartFromTheCauses() throws {
        var plan = record()
        plan.markStart(.started, now: hour(1))
        plan.settle(seen(1.5, level: 50, charging: true))
        plan.settle(seen(2, level: 55, charging: false, limit: 60))
        plan.settle(seen(6, level: 55, charging: false, limit: 60))
        #expect(plan.outcome == .short)
        #expect(plan.events?.map(\.kind) == [.limitBelowTarget, .chargingStopped])

        let why = try #require(ChargingPlanExplanation(plan))
        #expect(why.evidence.map(\.at) == why.evidence.map(\.at).sorted())
        #expect(why.evidence.count == 5)
        #expect(why.possibleCauses.count == 1)
    }

    @Test func aReachedOrRunningPlanHasNoExplanation() {
        var running = record()
        #expect(ChargingPlanExplanation(running) == nil)
        running.settle(seen(3, level: 80, charging: false))
        #expect(running.outcome == .reached)
        #expect(ChargingPlanExplanation(running) == nil)
    }

    @Test func oldReadingsAreEvidenceOfNothingButTheirAge() throws {
        var plan = record()
        plan.markStart(.started, now: hour(1))
        var observation = seen(2, level: 50, charging: true)
        observation.chargingAt = hour(0.5)
        observation.batteryAt = hour(0.5)
        plan.settle(observation)
        plan.settle(ChargingPlanObservation(now: hour(7)))
        #expect(plan.events?.first?.kind == .readingsStale)
        #expect(plan.outcome == .unknown)
        #expect(try #require(ChargingPlanExplanation(plan)).possibleCauses.count == 1)
    }

    @Test func recordsSavedBeforeEventsStillDecode() throws {
        var object = try #require(JSONSerialization.jsonObject(with: JSONEncoder().encode(record())) as? [String: Any])
        object["events"] = nil
        object["wasCharging"] = nil
        let data = try JSONSerialization.data(withJSONObject: object)
        #expect(try JSONDecoder().decode(ChargingPlanRecord.self, from: data).events == nil)
    }
}
