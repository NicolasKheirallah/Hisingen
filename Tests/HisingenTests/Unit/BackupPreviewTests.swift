import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Backup restore preview")
struct BackupPreviewTests {
    @Test("A preview reports both sides and leaves the live database as it was")
    func preview() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("preview-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let backup = directory.appendingPathComponent("backup.sqlite")
        let source = VehicleDatabase.inMemory()
        let day = Date(timeIntervalSince1970: 1_700_000_000)
        #expect(source.history.addFuelEntry(vin: "ONE", date: day, liters: 10, pricePerLiter: 2, odometerKm: 1))
        #expect(source.history.addFuelEntry(vin: "TWO", date: day.addingTimeInterval(86_400), liters: 11,
                                            pricePerLiter: 2, odometerKm: 2))
        try source.exportSQLiteBackup(to: backup)
        let live = VehicleDatabase.inMemory()
        #expect(live.history.addFuelEntry(vin: "CURRENT", date: day, liters: 22, pricePerLiter: 2, odometerKm: 3))

        let preview = try live.previewSQLiteBackup(from: backup)

        #expect(preview.backup.carCount == 2)
        #expect(preview.backup.earliest == day)
        #expect(preview.backup.latest == day.addingTimeInterval(86_400))
        #expect(preview.current.carCount == 1)
        #expect(!preview.needsUpgrade)
        #expect(live.history.recentFuelEntries(for: "CURRENT").count == 1)
        #expect(live.history.recentFuelEntries(for: "ONE").isEmpty)
    }

    @Test("A file that is not a backup is refused without touching anything")
    func refused() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("not-a-backup-\(UUID()).sqlite")
        try Data("nope".utf8).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        #expect(throws: VehicleDatabase.DatabaseBackupError.invalidBackup) {
            try VehicleDatabase.inMemory().previewSQLiteBackup(from: file)
        }
    }

    @Test("A recovery check reads the backup back, records its own time and cleans up after failure")
    func recoveryCheck() throws {
        let manager = FileManager.default
        let directory = manager.temporaryDirectory.appendingPathComponent("check-\(UUID())")
        try manager.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? manager.removeItem(at: directory) }
        func stagingFolders() throws -> Set<String> {
            Set(try manager.contentsOfDirectory(atPath: manager.temporaryDirectory.path)
                .filter { $0.hasPrefix("hisingen-restore-") })
        }
        let defaults = try #require(UserDefaults(suiteName: TestDefaults.suite("check.\(UUID())")))
        let source = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "ONE", date: Date(timeIntervalSince1970: 1_700_000_000),
                                            liters: 10, pricePerLiter: 2, odometerKm: 1))
        let good = directory.appendingPathComponent("good.sqlite")
        try source.exportSQLiteBackup(to: good)
        let bad = directory.appendingPathComponent("bad.sqlite")
        try Data(contentsOf: good).prefix(4_096).write(to: bad)
        let live = VehicleDatabase.inMemory()
        let before = try stagingFolders()
        let checkedAt = Date(timeIntervalSince1970: 1_800_000_000)

        let summary = try AutomaticBackup.check(good, database: live, defaults: defaults, now: checkedAt)
        #expect(summary.carCount == 1)
        #expect(throws: (any Error).self) {
            try AutomaticBackup.check(bad, database: live, defaults: defaults, now: checkedAt.addingTimeInterval(60))
        }

        #expect(AutomaticBackup.lastSuccessfulCheck(in: defaults) == checkedAt)
        #expect(AutomaticBackup.lastRun(in: defaults) == nil)
        #expect(live.history.recentFuelEntries(for: "ONE").isEmpty)
        #expect(try stagingFolders() == before)
    }
}
