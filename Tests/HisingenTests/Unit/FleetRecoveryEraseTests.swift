import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct FleetRecoveryEraseTests {
    @Test func fullEraseRemovesOnlyRecoveryFiles() throws {
        let manager = FileManager.default
        let dir = manager.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try manager.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? manager.removeItem(at: dir) }
        let database = VehicleDatabase(database: try SQLiteDatabase(path: dir.appendingPathComponent("fleet").path))
        let copies = ["fleet.pre-v2.bak", "fleet.pre-restore-12.bak", "fleet.pre-restore-13.bak.tmp"]
        let neighbors = ["fleet.pre-vacation.bak", "other.pre-v2.bak", "export.sqlite"]
        for name in copies + neighbors {
            try Data("history".utf8).write(to: dir.appendingPathComponent(name))
        }
        try database.wipeFleetOrThrow()
        let files = try manager.contentsOfDirectory(atPath: dir.path)
        #expect(Set(files).isDisjoint(with: copies))
        #expect(Set(neighbors).isSubset(of: files))
        let unexpected = dir.appendingPathComponent(copies[0])
        try manager.createDirectory(at: unexpected, withIntermediateDirectories: false)
        #expect(database.history.addFuelEntry(vin: "TEST", date: Date(), liters: 20, pricePerLiter: 2, odometerKm: 100))
        #expect(throws: (any Error).self) { try database.wipeFleetOrThrow() }
        #expect(database.history.recentFuelEntries(for: "TEST").count == 1)
        #expect(manager.fileExists(atPath: unexpected.path))
    }
}
