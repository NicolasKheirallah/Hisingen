import Foundation
import Testing
@testable import HisingenDomain

private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

@Suite("Temporary charge limit")
struct ChargeLimitOverrideTests {
    @Test func aTripWaitsForItsDayThenSetsAndRestores() {
        var trip = ChargeLimitOverride(kind: .trip, until: hour(48), target: 100)
        #expect(trip.readyBy(now: base) == nil)
        #expect(trip.step(current: 80, isNewer: false, now: base) == .wait)
        #expect(trip.readyBy(now: hour(30)) == hour(48))
        #expect(trip.step(current: 80, isNewer: false, now: hour(30)) == .send(100, usual: 80))
        trip.phase = .applied
        trip.usual = 80
        #expect(trip.step(current: 100, isNewer: true, now: hour(47)) == .wait)
        #expect(trip.step(current: 100, isNewer: true, now: hour(48)) == .send(80, usual: nil))
    }

    @Test func aLimitTheOwnerChangedStays() {
        var trip = ChargeLimitOverride(kind: .trip, until: hour(2), target: 100)
        trip.phase = .applied
        trip.usual = 80
        #expect(trip.step(current: 90, isNewer: true, now: hour(3)) == .keptOwnersChange)
        #expect(trip.step(current: nil, isNewer: true, now: hour(3)) == .wait)
        trip.phase = .released
        #expect(trip.step(current: 90, isNewer: true, now: hour(1)) == .wait)
        #expect(trip.step(current: 90, isNewer: true, now: hour(2)) == .finished)
    }

    @Test func aLimitCountsOnlyWhenReadBack() {
        var sent = ChargeLimitOverride(kind: .negativePrice, until: hour(3), target: 100)
        sent.phase = .sent
        sent.sentAt = base
        #expect(sent.step(current: 100, isNewer: false, now: hour(0.1)) == .wait)
        #expect(sent.step(current: 100, isNewer: true, now: hour(0.1)) == .markApplied)
        #expect(sent.step(current: 80, isNewer: true, now: hour(1)) == .notApplied)
    }

    @Test func theNegativeRunEndsAtTheFirstPriceFromZeroUp() {
        let starts = [hour(0), hour(1), hour(2), hour(3)]
        let ends = [hour(1), hour(2), hour(3), hour(4)]
        #expect(ChargeLimitOverride.negativeRunEnd(starts: starts, ends: ends, prices: [-0.1, -0.2, 0, -1], now: hour(0.5)) == hour(2))
        #expect(ChargeLimitOverride.negativeRunEnd(starts: starts, ends: ends, prices: [0.1, -0.2, 0, -1], now: hour(0.5)) == nil)
    }
}
