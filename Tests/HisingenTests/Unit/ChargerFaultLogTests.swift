import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Charger faults over time")
@MainActor
struct ChargerFaultLogTests {
    private let start = Date(timeIntervalSince1970: 1_800_000_000)

    private func observe(_ log: inout ChargerFaultLog, _ status: HomeChargerStatus, after: TimeInterval,
                         charger: String = "A", phases: [Int]? = nil) {
        log.observe(chargerID: charger, chargerName: "Garage \(charger)", status: status,
                    phases: phases, at: start.addingTimeInterval(after))
    }

    @Test func oneFaultIsOneEventHoweverOftenItIsRead() {
        var log = ChargerFaultLog()
        observe(&log, .error, after: 0)
        observe(&log, .error, after: 60)
        observe(&log, .unavailable, after: 90)
        #expect(log.events.count == 1)
        #expect(log.events[0].endedAt == nil)
        observe(&log, .unplugged, after: 120)
        #expect(log.events[0].endedAt == start.addingTimeInterval(120))
    }

    @Test func faultsAreGroupedByChargerAndPhaseWithUnknownKeptApart() {
        var log = ChargerFaultLog()
        for (index, phases) in [[1], [1], nil].enumerated() {
            observe(&log, .error, after: Double(index) * 100, phases: phases)
            observe(&log, .unplugged, after: Double(index) * 100 + 10)
        }
        observe(&log, .error, after: 400, charger: "B", phases: [1])
        let groups = log.groups
        #expect(groups.map(\.count) == [1, 1, 2])
        #expect(groups.map(\.phases) == [[1], nil, [1]])
        #expect(groups.map(\.isOngoing) == [true, false, false])
    }

    @Test func theLogSurvivesARestartAndIsForgottenWithItsCharger() {
        let scoped = ScopedPreferences(label: "ChargerFaults")
        let store = HomeChargingStore(defaults: scoped.defaults, keychain: scoped.keychain)
        let pairing = HomeChargingPairing(
            baseURL: "http://homeassistant.local:8123", chargerID: "A", chargerName: "Garage",
            entities: HomeChargerEntityMap(chargingSwitch: "switch.a"), vin: "YSMFAULTS000000001",
            locationID: nil, locationAlias: "Home", timeZoneIdentifier: "Europe/Stockholm",
            source: .homeAssistant)
        store.upsert(pairing)
        var log = ChargerFaultLog()
        observe(&log, .error, after: 0)
        store.faultLog = log
        #expect(store.faultLog == log)
        store.removePairing(identity: pairing.identity)
        #expect(store.faultLog.events.isEmpty)
    }
}
