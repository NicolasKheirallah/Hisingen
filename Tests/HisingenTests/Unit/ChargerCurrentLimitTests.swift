import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The one charger write beyond charge/pause. Its range and its refusals are the whole contract:
/// the app must never send an amperage the charger would reject, and must never claim success
/// without an entity to send to. The unpaired case is covered by the model's own inert-by-design
/// behaviour; these tests pin the range and the entity map that the write depends on.
@MainActor
struct ChargerCurrentLimitTests {
    @Test func respectsBoundsAndStepOrigin() {
        let choices = HomeChargingModel.currentLimitChoices
        #expect(choices([:]) == Array(6...32))
        #expect(choices(["min": .number(0), "max": .number(63)]) == Array(6...32))
        #expect(choices(["min": .number(10.2), "max": .number(24.9)]) == Array(11...24))
        #expect(choices(["min": .number(6), "max": .number(16), "step": .number(2)]) == [6, 8, 10, 12, 14, 16])
        #expect(choices(["min": .number(3), "max": .number(10), "step": .number(2)]) == [7, 9])
        #expect(choices(["min": .number(6.5), "max": .number(9), "step": .number(0.5)]) == [7, 8, 9])
        #expect(choices(["min": .number(40), "max": .number(50)]).isEmpty)
        #expect(choices(["step": .number(0)]).isEmpty)
    }

    @Test
    func theWritableEntityIsCarriedInTheMap() {
        let map = HomeChargerEntityMap(currentLimit: "sensor.limit", currentLimitNumber: "number.limit")
        #expect(map.allEntityIDs.contains("number.limit"))
        // Reading and writing stay separate entities.
        #expect(map.currentLimit == "sensor.limit")
        #expect(map.currentLimitNumber == "number.limit")
    }
}
