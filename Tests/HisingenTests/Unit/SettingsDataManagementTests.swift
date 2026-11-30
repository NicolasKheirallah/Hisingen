import Foundation
import Testing
@testable import Hisingen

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
        let directory = manager.temporaryDirectory.appendingPathComponent("Hisingen-backup-test-\(UUID())")
        try manager.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? manager.removeItem(at: directory) }

        let exported = directory.appendingPathComponent("history.sqlite")
        let source = VehicleDatabase.inMemory()
        let destination = VehicleDatabase.inMemory()
        #expect(source.history.addFuelEntry(vin: "BACKUP", date: Date(), liters: 12, pricePerLiter: 2, odometerKm: 922))
        #expect(destination.history.addFuelEntry(vin: "CURRENT", date: Date(), liters: 22, pricePerLiter: 2, odometerKm: 888))
        try source.exportSQLiteBackup(to: exported)
        try manager.setAttributes([.posixPermissions: 0o644], ofItemAtPath: exported.path)
        try source.exportSQLiteBackup(to: exported)
        let permissions = try manager.attributesOfItem(atPath: exported.path)[.posixPermissions] as? Int
        #expect(permissions == 0o600)
        let contents = try Data(contentsOf: exported)
        try destination.restoreSQLiteBackup(from: exported)
        #expect(destination.history.recentFuelEntries(for: "BACKUP").first?.liters == 12)
        #expect(destination.history.recentFuelEntries(for: "CURRENT").isEmpty)
        #expect(try Data(contentsOf: exported) == contents)

        let future = try SQLiteDatabase(path: exported.path)
        try future.execute(sql: "PRAGMA user_version = \(VehicleDatabase.latestSchemaVersion + 1);")
        try future.execute(sql: "PRAGMA wal_checkpoint(TRUNCATE);")
        future.close()
        #expect(throws: VehicleDatabase.DatabaseBackupError.unsupportedVersion) {
            try destination.restoreSQLiteBackup(from: exported)
        }
        #expect(destination.history.recentFuelEntries(for: "BACKUP").first?.liters == 12)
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
