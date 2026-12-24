import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Alert incidents")
@MainActor
struct AlertIncidentTests {
    @Test("Repeats join the open incident; recovery reopens it; other cars are untouched")
    func lifecycle() {
        var incidents = AlertIncidents()
        func admit(_ vin: String) -> Bool { incidents.admit(vin: vin, conditions: ["openings"], title: "Open") }
        let first = admit("A"), repeated = admit("A"), otherCar = admit("B")
        #expect(first)
        #expect(!repeated)
        #expect(otherCar)
        #expect(incidents.list.first { $0.vin == "A" }?.repeats == 1)
        incidents.recover(vin: "A") { _ in true }
        #expect(incidents.list.map(\.vin) == ["B"])
        let reopened = admit("A")
        #expect(reopened)
    }

    @Test("A new warning alerts even while another warning is still open")
    func newWarning() {
        var incidents = AlertIncidents()
        func admit(_ conditions: [String]) -> Bool {
            incidents.admit(vin: "A", conditions: conditions, title: "Warning")
        }
        let first = admit(["warning:x"]), added = admit(["warning:x", "warning:y"]), repeated = admit(["warning:y"])
        #expect(first)
        #expect(added)
        #expect(!repeated)
    }

    @Test("Only a fresh reading ends an incident")
    func recoveryNeedsFreshReading() throws {
        let harness = try NotificationTestHarness()
        var state = harness.makeState()
        state.maintenance.service.serviceWarning = false
        #expect(Notifier.isRecovered("service-due", state: state, warnings: [], plugInThreshold: 40)
                == state.hasFreshReading(.health))
        #expect(!Notifier.isRecovered("openings", state: state, warnings: [], plugInThreshold: 40))
        state.freshness.readingDates = [:]
        #expect(!Notifier.isRecovered("low-20", state: state, warnings: [], plugInThreshold: 40))
    }

    @Test("A repeated alert is sent once until the car recovers")
    func posting() async throws {
        let harness = try NotificationTestHarness()
        let notifier = harness.makeNotifier()
        let vin = NotificationTestHarness.vin
        func post(_ car: String) {
            notifier.postNotice(identifier: "hisingen.\(car).low-20", thread: "t", title: "T", body: "B",
                                vin: car, incident: ["low-20"])
        }
        post(vin)
        post(vin)
        post("OTHER")
        await harness.drainNotificationHops()
        #expect(harness.dispatcher.added.count == 2)
        notifier.recoverIncidents(current: harness.makeState(battery: 60))
        post(vin)
        await harness.drainNotificationHops()
        #expect(harness.dispatcher.added.count == 3)
    }
}
