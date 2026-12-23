import Foundation
import Testing
@testable import HisingenDomain
@testable import HisingenSupport

private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

@Suite("Plan saved in the car")
struct CarPlanTimerTests {
    private func timer(prior: VehicleSchedule? = VehicleSchedule(kind: .globalCharging, startHour: 22, startMinute: 0,
                                                                 endHour: 6, endMinute: 0, isActive: true)) throws -> CarPlanTimer {
        try #require(CarPlanTimer.make(windows: [DateInterval(start: hour(1), end: hour(3))], current: prior, now: base))
    }

    @Test func splitAndEndedWindowsAreRejected() {
        let one = DateInterval(start: hour(1), end: hour(2))
        #expect(CarPlanTimer.make(windows: [one, DateInterval(start: hour(4), end: hour(5))], current: nil, now: base) == nil)
        #expect(CarPlanTimer.make(windows: [one], current: nil, now: hour(3)) == nil)
        #expect(CarPlanTimer.make(windows: [DateInterval(start: hour(0), end: hour(24))], current: nil, now: base) == nil)
    }

    @Test func theOwnersTimerComesBackOnlyWhenTheySaveNothingElse() throws {
        var saved = try timer()
        saved.phase = .saved
        let prior = try #require(saved.prior)
        #expect(saved.step(current: .some(saved.written), now: hour(2)) == .wait)
        #expect(saved.step(current: .some(saved.written), now: hour(3)) == .send(prior))
        #expect(saved.step(current: .some(prior), now: hour(3)) == .keptOwnersChange)
        #expect(saved.step(current: nil, now: hour(3)) == .wait)
    }

    @Test func aWriteCountsOnlyWhenTheCarReportsItBack() throws {
        var sent = try timer()
        sent.phase = .sent
        sent.sentAt = base
        #expect(sent.step(current: nil, now: hour(0.1)) == .wait)
        #expect(sent.step(current: .some(sent.written), now: hour(0.1)) == .markSaved)
        #expect(sent.step(current: nil, now: hour(0.5)) == .wait)
        #expect(sent.step(current: .some(try #require(sent.prior)), now: hour(0.5)) == .notSaved)
    }

    @Test func newPricesMoveAWaitingWindowOnce() throws {
        var saved = try timer()
        saved.phase = .saved
        saved.pricesThrough = hour(10)
        let later = [DateInterval(start: hour(5), end: hour(7))]
        #expect(saved.replanned(windows: later, current: saved.written, pricesThrough: hour(11), now: base) == nil)
        #expect(saved.replanned(windows: later, current: saved.prior, pricesThrough: hour(34), now: base) == nil)
        #expect(saved.replanned(windows: later, current: saved.written, pricesThrough: hour(34), now: hour(2)) == nil)
        let next = try #require(saved.replanned(windows: later, current: saved.written, pricesThrough: hour(34), now: base))
        #expect(next.phase == .requested)
        #expect(next.prior == saved.prior)
        #expect(next.windowEnd == hour(7))
        #expect(next.replanned(windows: later, current: next.written, pricesThrough: hour(34), now: base) == nil)
    }

    @Test func withoutAPreviousTimerTheHoursAreSwitchedOff() throws {
        var restoring = try timer(prior: nil)
        #expect(restoring.restored.isActive == false)
        restoring.phase = .restoring
        restoring.sentAt = base
        #expect(restoring.step(current: .some(restoring.restored), now: hour(0.1)) == .finished)
        #expect(restoring.step(current: .some(restoring.written), now: hour(1)) == .restoreUnconfirmed)
    }
}
