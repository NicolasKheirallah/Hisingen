import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct SettingsDataManagementTests {
    @Test
    func maintenanceOperationsCompleteBeforeReturning() throws {
        let database = VehicleDatabase.inMemory()
        let vin = "SETTINGS_DATA_TEST"
        database.history.recordCommandAudit(vin: vin, command: "lock", status: "success")
        #expect(database.history.addFuelEntry(vin: vin, date: Date(), liters: 20, pricePerLiter: 2, odometerKm: 1_000))
        #expect(database.images.saveVehicleImage(vin: vin, angle: 0, data: Data([1, 2, 3])))
        #expect(database.recordCounts().commands == 1)
        #expect(database.history.recentFuelEntries(for: vin).count == 1)
        #expect(database.images.loadVehicleImage(for: vin, angle: 0) != nil)

        try database.vacuumOrThrow()
        #expect(database.recordCounts().commands == 1)

        try database.wipeVehicleOrThrow(for: vin)
        #expect(database.recordCounts().commands == 0)
        #expect(database.history.recentFuelEntries(for: vin).isEmpty)
        #expect(database.images.loadVehicleImage(for: vin, angle: 0) == nil)
    }

    @Test
    func configurablePruneEntryPointPreservesRecentData() throws {
        let database = VehicleDatabase.inMemory()
        #expect(database.history.recordTelemetry(
            vin: "SETTINGS_RETENTION_TEST", odometerKm: 1, tripManualKm: nil,
            tripAutoKm: nil, avgConsumption: nil, ambientTempC: nil,
            latitude: nil, longitude: nil
        ))
        try database.pruneHistoricalSamplesOrThrow(olderThanDays: 30)
        #expect(database.recordCounts().telemetry == 1)
    }

    @Test
    func sqliteBackupRestoresHistoryAndRejectsAFutureSchema() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let source = VehicleDatabase.inMemory()
        let destination = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "BACKUP", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))
        #expect(destination.history.addFuelEntry(vin: "CURRENT", date: Date(), liters: 22, pricePerLiter: 2, odometerKm: 888))
        try source.exportSQLiteBackup(to: exported)
        let contents = try Data(contentsOf: exported)
        try destination.restoreSQLiteBackup(from: exported)
        #expect(destination.history.recentFuelEntries(for: "BACKUP").first?.liters == 12)
        #expect(destination.history.recentFuelEntries(for: "CURRENT").isEmpty)
        #expect(try Data(contentsOf: exported) == contents)

        let future = try SQLiteDatabase(path: exported.path)
        try future.execute(sql: "PRAGMA user_version = \(VehicleDatabase.latestSchemaVersion + 1);")
        try future.execute(sql: "PRAGMA wal_checkpoint(TRUNCATE);")
        future.close()
        #expect(throws: VehicleDatabase.DatabaseBackupError.unsupportedVersion(
            storeVersion: VehicleDatabase.latestSchemaVersion + 1,
            supportedVersion: VehicleDatabase.latestSchemaVersion
        )) {
            try destination.restoreSQLiteBackup(from: exported)
        }
        #expect(destination.history.recentFuelEntries(for: "BACKUP").first?.liters == 12)
    }

    @Test
    func sqliteBackupIsOwnerOnlyOnFirstAndRepeatedExport() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let database = VehicleDatabase.inMemory()
        #expect(database.history.addFuelEntry(vin: "BACKUP", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))

        // First export takes the moveItem branch; a second export takes replaceItemAt. Neither
        // may inherit a world-readable mode from the destination.
        try database.exportSQLiteBackup(to: exported)
        #expect(try permissions(at: exported) == 0o600)
        try manager.setAttributes([.posixPermissions: 0o644], ofItemAtPath: exported.path)
        try database.exportSQLiteBackup(to: exported)
        #expect(try permissions(at: exported) == 0o600)
    }

    @Test
    func sqliteBackupRestoreRejectsTruncatedTamperedAndForeignFiles() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let source = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "BACKUP", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))
        try source.exportSQLiteBackup(to: exported)
        let valid = try Data(contentsOf: exported)

        let destination = VehicleDatabase.inMemory()
        #expect(destination.history.addFuelEntry(vin: "CURRENT", date: Date(), liters: 22, pricePerLiter: 2, odometerKm: 888))

        let truncated = directory.appendingPathComponent("truncated.sqlite")
        try valid.prefix(valid.count / 2).write(to: truncated)
        #expect(throws: VehicleDatabase.DatabaseBackupError.invalidBackup) {
            try destination.restoreSQLiteBackup(from: truncated)
        }

        let tampered = directory.appendingPathComponent("tampered.sqlite")
        try manager.copyItem(at: exported, to: tampered)
        let tamperedHandle = try SQLiteDatabase(path: tampered.path)
        try tamperedHandle.execute(sql: "DROP TABLE telemetry_logs; PRAGMA wal_checkpoint(TRUNCATE);")
        tamperedHandle.close()
        #expect(throws: VehicleDatabase.DatabaseBackupError.invalidBackup) {
            try destination.restoreSQLiteBackup(from: tampered)
        }

        // A well-formed SQLite file carrying the marker and the version, but none of the history.
        let foreign = directory.appendingPathComponent("foreign.sqlite")
        let foreignHandle = try SQLiteDatabase(path: foreign.path)
        try foreignHandle.execute(sql: """
            CREATE TABLE notes (body TEXT);
            PRAGMA application_id = \(VehicleDatabase.backupApplicationID);
            PRAGMA user_version = \(VehicleDatabase.latestSchemaVersion);
            """)
        foreignHandle.close()
        #expect(throws: VehicleDatabase.DatabaseBackupError.invalidBackup) {
            try destination.restoreSQLiteBackup(from: foreign)
        }

        #expect(destination.history.recentFuelEntries(for: "CURRENT").count == 1,
                "a refused restore must leave the live database alone")
    }

    @Test
    func sqliteBackupFromAnOlderSchemaRestoresAndUpgrades() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let source = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "OLDER", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))
        try source.exportSQLiteBackup(to: exported)

        let older = try SQLiteDatabase(path: exported.path)
        try older.execute(sql: "PRAGMA user_version = \(VehicleDatabase.latestSchemaVersion - 1);")
        try older.execute(sql: "PRAGMA wal_checkpoint(TRUNCATE);")
        older.close()

        let destination = VehicleDatabase.inMemory()
        try destination.restoreSQLiteBackup(from: exported)
        #expect(destination.schemaVersion() == VehicleDatabase.latestSchemaVersion,
                "an older backup must land on this build's schema")
        #expect(destination.history.recentFuelEntries(for: "OLDER").first?.liters == 12)
    }

    @Test
    func sqliteBackupRestoreKeepsSettingsAndCacheTables() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let source = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "BACKUP", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))
        try source.exportSQLiteBackup(to: exported)

        let destination = VehicleDatabase.inMemory()
        #expect(destination.history.addFuelEntry(vin: "CURRENT", date: Date(), liters: 22, pricePerLiter: 2, odometerKm: 888))
        #expect(destination.images.saveVehicleImage(vin: "CURRENT", angle: 0, data: Data([1, 2, 3])))
        try destination.db.execute(sql: """
            INSERT INTO custom_themes (id, definition, created_at, updated_at) VALUES ('reader', '{}', 0, 0);
            INSERT INTO electricity_prices (zone, start_at, end_at, sek_per_kwh) VALUES ('SE3', 0, 1, 0.5);
            INSERT INTO electricity_price_fetches (zone, fetched_at) VALUES ('SE3', 0);
            INSERT INTO provider_backoff (subject, vin, blocked_until, reason) VALUES ('volvo', 'CURRENT', 0, 'rate');
            """)

        try destination.restoreSQLiteBackup(from: exported)

        #expect(destination.history.recentFuelEntries(for: "BACKUP").first?.liters == 12)
        #expect(destination.history.recentFuelEntries(for: "CURRENT").isEmpty)
        #expect(try rowCount(of: "custom_themes", in: destination) == 1)
        #expect(try rowCount(of: "electricity_prices", in: destination) == 1)
        #expect(try rowCount(of: "electricity_price_fetches", in: destination) == 1)
        #expect(try rowCount(of: "provider_backoff", in: destination) == 1)
        #expect(destination.images.loadVehicleImage(for: "CURRENT", angle: 0) != nil)
    }

    @Test
    func sqliteBackupRestoreWritesAReadablePreRestoreSnapshot() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let source = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "BACKUP", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))
        try source.exportSQLiteBackup(to: exported)

        let liveURL = directory.appendingPathComponent("hisingen.sqlite3")
        let live = VehicleDatabase(database: try SQLiteDatabase(path: liveURL.path))
        #expect(live.history.addFuelEntry(vin: "CURRENT", date: Date(), liters: 22, pricePerLiter: 2, odometerKm: 888))

        try live.restoreSQLiteBackup(from: exported)

        let snapshot = directory.appendingPathComponent(
            "hisingen.sqlite3.pre-restore-\(VehicleDatabase.latestSchemaVersion).bak")
        #expect(manager.fileExists(atPath: snapshot.path))
        #expect(try permissions(at: snapshot) == 0o600)
        let snapshotHandle = try SQLiteDatabase(path: snapshot.path)
        let preserved = try snapshotHandle.query(
            sql: "SELECT COUNT(*) FROM fuel_entries WHERE vin = 'CURRENT';"
        ) { _ in } process: { statement in
            try statement.stepOrThrow() ? Int(statement.columnInt64(at: 0) ?? 0) : 0
        }
        snapshotHandle.close()
        #expect(preserved == 1, "the snapshot must hold the database as it was before the restore")
        #expect(live.history.recentFuelEntries(for: "BACKUP").first?.liters == 12)
    }

    @Test
    func sqliteBackupExportRefusesTheLiveDatabase() throws {
        let manager = FileManager.default
        let directory = try makeBackupDirectory()
        defer { try? manager.removeItem(at: directory) }

        let liveURL = directory.appendingPathComponent("hisingen.sqlite3")
        let live = VehicleDatabase(database: try SQLiteDatabase(path: liveURL.path))
        for target in [liveURL,
                       URL(fileURLWithPath: liveURL.path + "-wal"),
                       URL(fileURLWithPath: liveURL.path + "-shm")] {
            #expect(throws: VehicleDatabase.DatabaseBackupError.destinationIsLiveDatabase) {
                try live.exportSQLiteBackup(to: target)
            }
        }
    }

    private func makeBackupDirectory() throws -> URL {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("Hisingen-backup-test-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        return directory
    }

    private func permissions(at url: URL) throws -> Int? {
        try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int
    }

    private func rowCount(of table: String, in database: VehicleDatabase) throws -> Int {
        try database.db.query(sql: "SELECT COUNT(*) FROM \(table);") { _ in } process: { statement in
            try statement.stepOrThrow() ? Int(statement.columnInt64(at: 0) ?? 0) : 0
        }
    }

    @Test
    func historyBackupHasAnExplicitReadOnlySchema() throws {
        let database = VehicleDatabase.inMemory()
        let vin = "SETTINGS_BACKUP_TEST"
        let sessionID = database.charging.startChargingSession(vin: vin, startSoc: 30, location: "Home/Garage")
        database.charging.recordChargingSample(
            sessionId: sessionID, vin: vin, soc: 31, powerKw: 11,
            voltage: 230, current: 16
        )
        #expect(database.history.recordConnectivity(vin: vin, networkType: "LTE", signalBars: 4, wakeReason: "app"))
        #expect(database.history.recordCabinClimate(vin: vin, interiorCelsius: 20, requestedCelsius: 21))
        #expect(database.history.addFuelEntry(vin: vin, date: Date(), liters: 10, pricePerLiter: 2, odometerKm: 500))
        #expect(database.history.recordTelemetry(
            vin: vin, odometerKm: 500, tripManualKm: nil, tripAutoKm: nil, avgConsumption: nil,
            ambientTempC: nil, latitude: 57.7, longitude: 11.9
        ))
        for includeCoordinates in [false, true] {
            let data = try database.exportBackupJSON(includeCoordinates: includeCoordinates)
            let payload = try #require(JSONSerialization.jsonObject(with: data) as? [String: Any])
            #expect(payload["schema"] as? String == "hisingen-backup-v1")
            #expect(payload["includesCoordinates"] as? Bool == includeCoordinates)
            #expect((payload["chargingSamples"] as? [[String: Any]])?.count == 1)
            #expect((payload["connectivity"] as? [[String: Any]])?.count == 1)
            #expect((payload["cabinClimate"] as? [[String: Any]])?.count == 1)
            #expect((payload["fuelEntries"] as? [[String: Any]])?.count == 1)
            let session = try #require((payload["chargingSessions"] as? [[String: Any]])?.first)
            let telemetry = try #require((payload["telemetry"] as? [[String: Any]])?.first)
            #expect(session["locationName"] as? String == (includeCoordinates ? "Home/Garage" : nil))
            #expect(telemetry["latitude"] as? Double == (includeCoordinates ? 57.7 : nil))
            #expect(telemetry["longitude"] as? Double == (includeCoordinates ? 11.9 : nil))
        }
    }
}
