import Foundation
import Testing
@testable import HisingenDomain
@testable import HisingenSupport

private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func hour(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

@Suite("Faults found before merge")
struct ReviewFixTests {
    @Test func supplyAndTransferLinesBillTheSameEnergyOnce() throws {
        func line(_ amount: Double) -> BillLine {
            BillLine(start: hour(0), end: hour(10), energyKwh: 500, amount: amount, currency: "SEK",
                     category: .energy, description: "")
        }
        let result = try BillReconciliation.build(
            lines: [line(400), line(200)],
            sessions: [.init(start: hour(1), end: hour(2), energyKwh: 100)])
        #expect(result.billedEnergyKwh == 500)
        #expect(result.chargedAmount == 120)
    }

    @Test func wordsContainingVatAreNotTax() {
        #expect(BillLine.Category.guess(description: "Elhandel privat", energyKwh: 500) == .energy)
        #expect(BillLine.Category.guess(description: "Elpris inkl. moms", energyKwh: 500) == .energy)
        #expect(BillLine.Category.guess(description: "Moms 25 %", energyKwh: nil) == .tax)
        #expect(BillLine.Category.guess(description: "Energiskatt", energyKwh: 500) == .tax)
    }

    @Test func aReplanThatFailsStillRestoresTheOwnersTimer() throws {
        let prior = VehicleSchedule(kind: .globalCharging, startHour: 22, startMinute: 0,
                                    endHour: 6, endMinute: 0, isActive: true)
        var timer = try #require(CarPlanTimer.make(
            windows: [DateInterval(start: hour(2), end: hour(4))], current: prior, now: base))
        timer.phase = .saved
        timer.pricesThrough = hour(12)
        let held = timer.written
        var next = try #require(timer.replanned(
            windows: [DateInterval(start: hour(30), end: hour(31.5))], current: held,
            pricesThrough: hour(36), now: base))
        #expect(next.phase == .requested)
        let kept = next.keepHeld()
        #expect(kept)
        #expect(next.written == held && next.phase == .saved && next.prior == timer.prior)
    }

    @Test func aRefusedRestoreWaitsAndIsTriedAgain() throws {
        var override = ChargeLimitOverride(kind: .trip, until: hour(1), target: 100, usual: 80)
        override.phase = .applied
        let first = override.noteRestoreFailure(now: hour(2))
        #expect(first)
        #expect(override.step(current: 100, isNewer: true, now: hour(2)) == .wait)
        #expect(override.step(current: 100, isNewer: true, now: hour(3)) == .send(80, usual: nil))
    }

    @Test func aRoutineThatSetsAChargeValueIsMarkedForThePermission() {
        #expect(CommandRoutine(name: "Trip", steps: [.lock, .setChargeTarget(90)]).changesChargeValues)
        #expect(CommandRoutine(name: "Slow", steps: [.setAmpLimit(8)]).changesChargeValues)
        #expect(!CommandRoutine(name: "Night", steps: [.lock, .closeWindows]).changesChargeValues)
    }
}
