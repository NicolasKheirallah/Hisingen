import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Named place triggers")
struct NamedPlaceTriggerTests {
    private let home = NamedPlace(id: "home", name: "Home", latitude: 57.7, longitude: 11.9, radiusMeters: 150)
    /// Metres north of the place.
    private func latitude(_ meters: Double) -> Double { 57.7 + meters / 111_195 }

    @Test("A position just past the edge stays in the place until it is clearly outside")
    func boundary() {
        func presence(_ meters: Double, previous: String?) -> String? {
            NamedPlace.presence(latitude: latitude(meters), longitude: 11.9, in: [home], previous: previous)
        }
        #expect(presence(100, previous: nil) == home.locationID)
        #expect(presence(180, previous: home.locationID) == home.locationID)
        #expect(presence(180, previous: nil) == nil)
        #expect(presence(400, previous: home.locationID) == nil)
    }

    @Test("A rehearsal counts one arrival for repeated crossings within the cooldown")
    func rehearsal() {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let positions = [500.0, 50, 500, 50].enumerated().map { index, meters in
            AutomationRehearsal.PositionSample(at: start.addingTimeInterval(Double(index) * 60),
                                               latitude: latitude(meters), longitude: 11.9)
        }
        let trigger = LocationTrigger(event: .arrival, locationID: home.locationID, command: .startChargingOverride)
        #expect(trigger.watchesNamedPlace)
        let rules = AutomationRule.all(schedules: [], locations: [trigger], conditions: [], routines: [])
        let result = AutomationRehearsal.run(
            rules, cars: [.init(vin: "ONE", positions: positions, namedPlaces: [home])], prices: [],
            over: DateInterval(start: start, duration: 3_600), calendar: .current)
        #expect(result.events.count == 1)
    }

    @Test("A crossing fires once, and a removed place turns its rule off")
    @MainActor
    func controller() async {
        let scoped = ScopedPreferences(label: "NamedPlaceTriggers")
        scoped.store.locationTriggers = [
            LocationTrigger(event: .arrival, locationID: home.locationID, command: .startChargingOverride)
        ]
        final class Box { var sent = 0; var places: [NamedPlace] = [] }
        let box = Box()
        box.places = [home]
        let controller = ChargeLocationTriggerController(
            preferences: scoped.store, send: { _, _ in box.sent += 1; return .sent },
            namedPlaces: { box.places })
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        func report(_ meters: Double, after seconds: TimeInterval) async {
            let state = vehicle(
                vin: "ONE",
                location: VehicleLocation(latitude: latitude(meters), longitude: 11.9, timestamp: start),
                fetchedAt: start)
            await controller.vehicleStateDidUpdate(state, now: start.addingTimeInterval(seconds))
        }

        await report(500, after: 0)
        await report(50, after: 60)
        await report(500, after: 120)
        await report(50, after: 180)
        #expect(box.sent == 1)

        box.places = []
        await report(500, after: 240)
        #expect(scoped.store.locationTriggers.map(\.isEnabled) == [false])
    }
}
