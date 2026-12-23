import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Cars for Siri and Shortcuts")
@MainActor
struct CarEntityTests {
    private let first = "YSMCARENTITY00001"
    private let second = "YSMCARENTITY00002"

    private func garage(_ nicknames: [String: String]) throws -> (ScopedPreferences, VehicleStateStore) {
        let scoped = ScopedPreferences(label: "car-entity")
        scoped.defaults.set([first, second], forKey: "polestar_known_vins_v1")
        scoped.store.vin = first
        for (vin, name) in nicknames { scoped.store.setVehicleNickname(name, for: vin) }
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        return (scoped, VehicleStateStore(database: database, preferences: scoped.store))
    }

    @Test
    func carsSharingANicknameStayApart() throws {
        let (scoped, store) = try garage([first: "Blue", second: "Blue"])
        let cars = CarCatalog.cars(preferences: scoped.store, stateStore: store)

        #expect(cars.map(\.id) == [first, second])
        #expect(cars.map(\.name) == ["Blue (0001)", "Blue (0002)"])
        #expect(CarCatalog.matching("blue", in: cars).count == 2)
        #expect(CarCatalog.matching("0002", in: cars).map(\.id) == [second])
        // The older text parameter still refuses a shared name instead of guessing.
        #expect(AutomationHandoff.resolveVehicle(from: "Blue", preferences: scoped.store, stateStore: store)
                == .failure(.ambiguous))
        #expect(AutomationHandoff.resolveVehicle(from: second, preferences: scoped.store, stateStore: store)
                == .success(second))
    }

    @Test
    func aUniqueNicknameIsShownAsItIs() throws {
        let (scoped, store) = try garage([first: "Blue", second: "Work"])
        let cars = CarCatalog.cars(preferences: scoped.store, stateStore: store)
        #expect(cars.map(\.name) == ["Blue", "Work"])
        #expect(cars.first?.detail.hasSuffix("0001") == true)
    }
}
