import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

@Suite("Last viable start and plan handover")
struct LastViableStartAndHandoverTests {
    private func last(energy: Double = 20, power: Double = 10, target: Int = 80) -> LastViableStart {
        LastViableStart(now: base, deadline: hour(6), energyKwh: energy, powerKw: power, targetPercentage: target)!
    }

    @Test func warnsOncePerMaterialChange() {
        let first = last()
        #expect(first.start == hour(4))
        #expect(!first.shouldWarn(at: hour(3), after: nil))
        #expect(first.shouldWarn(at: hour(3.6), after: nil))
        let warned = first.record(at: hour(3.6))
        #expect(!last(energy: 21).shouldWarn(at: hour(3.6), after: warned))
        #expect(last(energy: 25).shouldWarn(at: hour(3.6), after: warned))
        #expect(last(target: 90).shouldWarn(at: hour(3.6), after: warned))
        #expect(first.shouldWarn(at: hour(4.5), after: warned))
        #expect(!first.shouldWarn(at: hour(5), after: first.record(at: hour(4.5))))
    }

    @Test func measuredPowerIgnoresFastAndEmptySessions() {
        #expect(LastViableStart.measuredPowerKw([0, 150, 7, 3, 11]) == 7)
        #expect(LastViableStart.measuredPowerKw([0, 150]) == nil)
    }

    @Test func thePlanMovesOnlyWhenNothingOwnsItAndTheNewDeviceIsReadBack() {
        let move = PlanHandover(target: .charger(identity: "a"), requestedAt: base)
        let ready = PlanHandover.Destination(hasOwnSchedule: false)
        let soon = base.addingTimeInterval(60), late = base.addingTimeInterval(PlanHandover.timeout)
        #expect(move.decide(previousOwns: false, destination: ready, now: soon) == .complete)
        #expect(move.decide(previousOwns: true, destination: ready, now: soon) == .wait(.previousStillOwns))
        #expect(move.decide(previousOwns: false, destination: nil, now: soon) == .wait(.destinationUnreadable))
        #expect(move.decide(previousOwns: false, destination: nil, now: late) == .needsReader(.destinationUnreadable))
        #expect(move.decide(previousOwns: false, destination: .init(hasOwnSchedule: true), now: soon)
                == .needsReader(.destinationHasSchedule))
    }
}
