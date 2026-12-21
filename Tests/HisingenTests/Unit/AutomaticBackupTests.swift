import Foundation
import Testing
@testable import Hisingen
@testable import HisingenSupport

@Suite(.serialized) struct AutomaticBackupTests {
    private func withFolder(_ body: (URL, UserDefaults) throws -> Void) throws {
        let name = "automatic-backup-\(UUID().uuidString)"
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(name)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let defaults = try #require(UserDefaults(suiteName: name))
        defer {
            try? FileManager.default.removeItem(at: folder)
            defaults.removePersistentDomain(forName: name)
        }
        try body(folder, defaults)
    }

    private func files(_ folder: URL) throws -> [String] {
        try FileManager.default.contentsOfDirectory(atPath: folder.path).sorted()
    }

    @Test func nothingIsDueUntilAFolderIsChosen() throws {
        try withFolder { folder, defaults in
            let now = Date(timeIntervalSince1970: 1_790_000_000)
            #expect(!AutomaticBackup.isDue(in: defaults, now: now))
            AutomaticBackup.setFolder(folder, in: defaults)
            #expect(AutomaticBackup.isDue(in: defaults, now: now))
            try AutomaticBackup.run(database: .inMemory(), defaults: defaults, now: now)
            #expect(!AutomaticBackup.isDue(in: defaults, now: now.addingTimeInterval(6 * 86_400)))
            #expect(AutomaticBackup.isDue(in: defaults, now: now.addingTimeInterval(7 * 86_400)))
            #expect(AutomaticBackup.isDue(in: defaults, now: now.addingTimeInterval(-86_400)))
        }
    }

    @Test func aCopyRestoresAndOtherFilesAreLeftAlone() throws {
        try withFolder { folder, defaults in
            let database = VehicleDatabase.inMemory()
            #expect(database.history.addFuelEntry(vin: "V", date: Date(), liters: 20, pricePerLiter: 2, odometerKm: nil))
            AutomaticBackup.setFolder(folder, in: defaults)
            for name in ["Hisingen-automatic-notes.sqlite", "Hisingen-history.sqlite"] {
                try Data().write(to: folder.appendingPathComponent(name))
            }
            let start = Date(timeIntervalSince1970: 1_790_000_000)
            for week in 0..<8 {
                try AutomaticBackup.run(database: database, defaults: defaults,
                                        now: start.addingTimeInterval(Double(week) * AutomaticBackup.interval))
            }
            let names = try files(folder)
            #expect(names.contains("Hisingen-automatic-notes.sqlite"))
            #expect(names.contains("Hisingen-history.sqlite"))
            let copies = names.filter { $0.hasPrefix("Hisingen-automatic-2") }
            #expect((4...6).contains(copies.count))

            let restored = VehicleDatabase.inMemory()
            try restored.restoreSQLiteBackup(from: folder.appendingPathComponent(try #require(copies.last)))
            #expect(restored.history.recentFuelEntries(for: "V").count == 1)
        }
    }

    @Test func aMissingFolderIsReportedAndRetried() throws {
        try withFolder { folder, defaults in
            AutomaticBackup.setFolder(folder.appendingPathComponent("unplugged"), in: defaults)
            #expect(throws: AutomaticBackup.Failure.folderMissing) {
                try AutomaticBackup.run(database: .inMemory(), defaults: defaults)
            }
            #expect(AutomaticBackup.lastFailure(in: defaults) == .folderMissing)
            #expect(AutomaticBackup.isDue(in: defaults))
            AutomaticBackup.setFolder(folder, in: defaults)
            try AutomaticBackup.run(database: .inMemory(), defaults: defaults)
            #expect(AutomaticBackup.lastFailure(in: defaults) == nil)
        }
    }

    @Test func keepsTheLastFourAndOneAMonth() {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        let start = Date(timeIntervalSince1970: 1_790_000_000)
        let dates = (0..<104).map { start.addingTimeInterval(Double($0) * AutomaticBackup.interval) }
        let kept = Set(dates).subtracting(AutomaticBackup.expired(dates, calendar: calendar))
        #expect(kept.isSuperset(of: dates.suffix(4)))
        #expect(Set(kept.map { calendar.dateComponents([.year, .month], from: $0) }).count == 12)
        #expect((12...15).contains(kept.count))
    }
}
