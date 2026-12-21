import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct StagedRestoreTests {
    @Test(arguments: ["DROP TABLE fuel_entries;", "ALTER TABLE vehicle_snapshots DROP COLUMN model_name;"])
    func incompleteCurrentBackupIsRejected(sql: String) throws {
        try withModifiedBackup(sql: sql) { live, file in
            #expect(throws: VehicleDatabase.DatabaseBackupError.invalidBackup) {
                try live.restoreSQLiteBackup(from: file)
            }
        }
    }

    @Test
    func failedThemeCopyLeavesHistoryIntact() throws {
        try withModifiedBackup(sql: "CREATE UNIQUE INDEX unique_date ON custom_themes(created_at);") { live, file in
            try live.db.execute(sql: """
                INSERT INTO custom_themes (id, definition, created_at, updated_at)
                VALUES ('first', '{}', 0, 0), ('second', '{}', 0, 0);
                """)
            #expect(throws: (any Error).self) {
                try live.restoreSQLiteBackup(from: file)
            }
            let count = try live.db.query(sql: "SELECT COUNT(*) FROM custom_themes;") { statement in
                try statement.stepOrThrow() ? statement.columnInt64(at: 0) : nil
            }
            #expect(count == 2)
        }
    }

    private func withModifiedBackup(sql: String, check: (VehicleDatabase, URL) throws -> Void) throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: file) }
        try VehicleDatabase.inMemory().exportSQLiteBackup(to: file)
        let backup = try SQLiteDatabase(path: file.path)
        try backup.execute(sql: sql)
        try backup.execute(sql: "PRAGMA wal_checkpoint(TRUNCATE);")
        backup.close()
        let live = VehicleDatabase.inMemory()
        #expect(live.history.addFuelEntry(vin: "CURRENT", date: Date(), liters: 22, pricePerLiter: 2, odometerKm: 888))
        try check(live, file)
        #expect(live.history.recentFuelEntries(for: "CURRENT").first?.liters == 22)
    }
}
