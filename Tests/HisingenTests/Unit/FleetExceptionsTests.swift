import AppKit
import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Fleet exceptions")
struct FleetExceptionsTests {
    private typealias Input = FleetExceptions.Input

    @Test("Only cars with something to look at are listed, with new and cleared warnings marked")
    func changes() {
        let inputs = [Input(vin: "A", name: "A", warnings: ["Door", "Washer"]),
                      Input(vin: "B", name: "B")]
        let result = FleetExceptions(inputs: inputs, seen: ["A": ["Door", "Tyre"]])
        #expect(result.cars.map(\.vin) == ["A"])
        #expect(result.cars[0].items.map(\.kind) == [.warning, .newWarning, .clearedWarning])
        #expect(result.status == .attention(2))
    }

    @Test("All clear needs every car checked; anything unchecked reads as unknown")
    func status() {
        #expect(FleetExceptions(inputs: [Input(vin: "A", name: "A")], seen: [:]).status == .allClear)
        #expect(FleetExceptions(inputs: [], seen: [:]).status == .unknown)
        let missing = [Input(vin: "A", name: "A"), Input(vin: "B", name: "B", hasReading: false)]
        #expect(FleetExceptions(inputs: missing, seen: [:]).status == .unknown)
        #expect(FleetExceptions(inputs: [Input(vin: "A", name: "A", warningsKnown: false)], seen: [:]).status == .unknown)
    }

    @Test("Stale readings and stalled plans count, and a stale car keeps its seen warnings")
    func staleAndStalled() {
        let stale = Input(vin: "A", name: "A", staleDetail: "old", stalledPlan: "late")
        let result = FleetExceptions(inputs: [stale], seen: ["A": ["Door"]])
        #expect(result.cars[0].items.map(\.kind) == [.stalledPlan, .stale])
        #expect(FleetExceptions.seen(after: [stale], previous: ["A": ["Door"]]) == ["A": ["Door"]])
        let fresh = Input(vin: "A", name: "A")
        #expect(FleetExceptions.seen(after: [fresh], previous: ["A": ["Door"]]) == ["A": []])
    }

    @Test("A plan stalls on a missed window or a missing result, not while waiting")
    func planStall() {
        let now = Date()
        var plan = ChargingPlanRecord(
            vin: "A", createdAt: now, revision: 1, targetPercentage: 80, deadline: now.addingTimeInterval(3_600),
            hasReadyBy: true, executor: "car",
            windows: [.init(start: now.addingTimeInterval(-600), end: now.addingTimeInterval(600))])
        #expect(plan.stallText(now: now) == nil)
        plan.windows[0].obstacle = .notPluggedIn
        #expect(plan.stallText(now: now) != nil)
        plan.windows[0].obstacle = nil
        #expect(plan.stallText(now: now.addingTimeInterval(7_200)) != nil)
        plan.state = .cancelled
        #expect(plan.stallText(now: now.addingTimeInterval(7_200)) == nil)
    }

    @MainActor
    @Test("The submenu offers a way to each listed car and names the state")
    func menu() {
        let result = FleetExceptions(inputs: [Input(vin: "A", name: "Car A", warnings: ["Door"])], seen: [:])
        let item = StatusItemController.exceptionsMenuItem(result, target: nil)
        let rows = item.submenu?.items ?? []
        #expect(item.title == L10n.format("Exceptions: %d", 1))
        #expect(rows.first?.representedObject as? String == "A")
        #expect(rows.first?.action != nil)
        #expect(rows.last?.title == L10n.text("Mark Warnings as Seen"))
        let clear = StatusItemController.exceptionsMenuItem(FleetExceptions(inputs: [Input(vin: "A", name: "A")], seen: [:]), target: nil)
        #expect(clear.title == L10n.text("Exceptions: All Clear"))
        #expect(clear.submenu?.items.count == 1)
    }
}
