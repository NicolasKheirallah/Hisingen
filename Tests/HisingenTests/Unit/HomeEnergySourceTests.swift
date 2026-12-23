import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Inverter and battery readings")
@MainActor
struct HomeEnergySourceTests {
    private let at = Date(timeIntervalSince1970: 1_800_000_000)

    private func entity(_ state: String, unit: String) -> HAEntityState {
        HAEntityState(entityID: "sensor.pv", state: state,
                      attributes: ["unit_of_measurement": .string(unit)], lastUpdated: at)
    }

    @Test func unitsAreConvertedAndAnotherDirectionIsNotCounted() {
        let read = { (state: String, unit: String) in
            HomeEnergyReading.read(.gridExport, entity: entity(state, unit: unit)).value
        }
        #expect(read("1.5", "kW") == .watts(1_500))
        #expect(read("800", "W") == .watts(800))
        #expect(read("-200", "W") == .reversed)
        #expect(read("12", "kWh") == .wrongUnit("kWh"))
        #expect(read("unavailable", "W") == .unavailable)
    }

    @Test func oldAndUntimedReadingsAreStale() {
        let reading = HomeEnergyReading.read(.generation, entity: entity("5", unit: "W"))
        #expect(!reading.isStale(now: at.addingTimeInterval(60)))
        #expect(reading.isStale(now: at.addingTimeInterval(600)))
        #expect(HomeEnergyReading.read(.batteryDischarge, entity: nil).isStale(now: at))
    }

    @Test func chosenSensorsSurviveEncodingAndClearingRemovesThem() throws {
        var sources = HomeEnergySources()
        sources[.generation] = "sensor.pv"
        sources[.batteryDischarge] = "sensor.battery"
        let copy = try JSONDecoder().decode(HomeEnergySources.self, from: JSONEncoder().encode(sources))
        #expect(copy.entityIDs == ["sensor.pv", "sensor.battery"])
        sources[.generation] = ""
        #expect(sources.entityIDs == ["sensor.battery"])
    }
}
