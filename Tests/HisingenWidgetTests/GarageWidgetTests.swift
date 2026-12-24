import Foundation
import HisingenIntents
import Testing
@testable import Hisingen
@testable import HisingenWidget

@Suite("All cars widget")
struct GarageWidgetTests {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    private func car(_ vin: String, age: TimeInterval, battery: String? = "50%") -> VehicleWidgetSnapshot {
        VehicleWidgetSnapshot(
            schemaVersion: VehicleWidgetSnapshot.currentSchemaVersion, vin: vin, name: vin,
            batteryText: battery, rangeText: nil, chargingKind: "idle", chargingText: nil,
            departureText: nil, fetchedAt: now.addingTimeInterval(-age), writtenAt: now, languageCode: "en")
    }

    @Test("Missing files, stale readings and a removed car")
    func states() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("garage-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        #expect(GarageWidgetEntry.load(now: now, directory: directory).cars.isEmpty)

        func publish(_ cars: [VehicleWidgetSnapshot]) {
            #expect(Hisingen.WidgetSnapshotWriter.write(
                VehicleWidgetGarageSnapshot(schemaVersion: VehicleWidgetGarageSnapshot.currentSchemaVersion,
                                            cars: cars),
                directory: directory))
        }
        publish([car("ONE", age: 60, battery: nil), car("TWO", age: 2 * 86_400)])
        let entry = GarageWidgetEntry.load(now: now, directory: directory)
        #expect(entry.cars.map(\.vin) == ["ONE", "TWO"])
        #expect(entry.cars[0].batteryText == nil)
        #expect(entry.cars.map(entry.isStale) == [false, true])

        publish([car("ONE", age: 60)])
        #expect(GarageWidgetEntry.load(now: now, directory: directory).cars.map(\.vin) == ["ONE"])

        Hisingen.WidgetSnapshotWriter.remove(directory: directory)
        #expect(GarageWidgetEntry.load(now: now, directory: directory).cars.isEmpty)
    }
}
