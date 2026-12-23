import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Erase preview")
struct ErasePreviewTests {
    @Test("Names the cars in scope, lists kept backups and deletes nothing")
    func scopes() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("erase-\(UUID())")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let unrelated = folder.appendingPathComponent("mine.sqlite")
        try Data("x".utf8).write(to: unrelated)
        let defaults = try #require(UserDefaults(suiteName: TestDefaults.suite("erase.\(UUID())")))
        AutomaticBackup.setFolder(folder, in: defaults)
        let database = VehicleDatabase.inMemory()
        for vin in ["ONE", "TWO"] {
            #expect(database.history.addFuelEntry(vin: vin, date: Date(timeIntervalSince1970: 1_700_000_000),
                                                  liters: 10, pricePerLiter: 2, odometerKm: 1))
        }
        try database.exportSQLiteBackup(to: folder.appendingPathComponent(AutomaticBackup.name(for: Date())))

        let one = ErasePreview(scope: .vehicle("ONE"), knownVINs: ["ONE", "TWO"], database: database,
                               defaults: defaults)
        let all = ErasePreview(scope: .all, knownVINs: ["THREE"], database: database, defaults: defaults)

        #expect(one.vins == ["ONE"])
        #expect(Set(all.vins) == ["ONE", "TWO", "THREE"])
        #expect(one.backupCopies == 1)
        #expect(one.text(carNames: ["Car"], wholeFleet: false).contains("Car"))
        #expect(database.history.recentFuelEntries(for: "ONE").count == 1)

        try database.wipeFleetOrThrow()
        #expect(FileManager.default.fileExists(atPath: unrelated.path))
        #expect(AutomaticBackup.copies(in: folder).count == 1)
    }
}
