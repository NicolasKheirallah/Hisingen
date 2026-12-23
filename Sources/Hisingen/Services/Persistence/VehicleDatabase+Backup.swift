import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension VehicleDatabase {
    /// A four-byte marker this app writes into a file it exported, and the only thing that ties
    /// a backup to Hisingen. It is not a signature: any SQLite file can carry the same bytes, so
    /// restore treats it as a cheap first filter and stops there (see `validateBackupStructure`).
    static let backupApplicationID: Int64 = 0x4853_474E

    enum DatabaseBackupError: Error, Equatable, Sendable {
        /// Not a SQLite file this app can read as a Hisingen backup.
        case invalidBackup
        /// Written by a newer build than this one reads.
        case unsupportedVersion(storeVersion: Int, supportedVersion: Int)
        /// The safety copy of the current database could not be written, so nothing was restored.
        case preRestoreBackupFailed
        /// An export destination that names the live database or one of its side files.
        case destinationIsLiveDatabase
        /// An encrypted backup was given without a passphrase.
        case passphraseRequired
        /// Wrong passphrase, or an encrypted file that was damaged.
        case cannotDecrypt
    }

    struct BackupPreview: Equatable, Sendable {
        struct Summary: Equatable, Sendable {
            var carCount = 0
            var chargingSessions = 0
            var readings = 0
            var earliest: Date?
            var latest: Date?
        }
        var backupSchemaVersion: Int
        var currentSchemaVersion: Int
        var backup: Summary
        var current: Summary
        /// An older backup is upgraded to this build's schema as part of the restore.
        var needsUpgrade: Bool { backupSchemaVersion < currentSchemaVersion }
    }

    /// Tables that hold settings or cache state rather than vehicle history. A restore replaces
    /// every page, so these are copied back from the pre-restore snapshot: the export and the
    /// confirmation both promise vehicle history, and `custom_themes` is authored in Settings.
    static let restorePreservedTables = [
        "custom_themes", "electricity_prices", "electricity_price_fetches",
        "provider_backoff", "vehicle_images",
    ]

    /// History tables every restorable backup must declare, so a file that merely carries the
    /// marker pragma is not mistaken for one of ours.
    static let restoreRequiredTables = ["charging_samples", "charging_sessions", "telemetry_logs"]

    /// With a passphrase the backup is written as an encrypted archive.
    func exportSQLiteBackup(to destination: URL, passphrase: String? = nil) throws {
        let manager = FileManager.default
        let target = destination.resolvingSymlinksInPath().standardizedFileURL.path
        let livePath = URL(fileURLWithPath: db.path).resolvingSymlinksInPath().standardizedFileURL.path
        guard db.path == ":memory:" || ![livePath, livePath + "-wal", livePath + "-shm"].contains(target) else {
            throw DatabaseBackupError.destinationIsLiveDatabase
        }
        if let passphrase {
            let folder = manager.temporaryDirectory.appendingPathComponent("hisingen-export-\(UUID())")
            try manager.createDirectory(at: folder, withIntermediateDirectories: false,
                                        attributes: [.posixPermissions: 0o700])
            defer { try? manager.removeItem(at: folder) }
            let plain = folder.appendingPathComponent("history.sqlite")
            try exportSQLiteBackup(to: plain)
            try PortableBackupArchive.seal(plain, to: destination, passphrase: passphrase)
            return
        }
        let directory = try manager.url(for: .itemReplacementDirectory, in: .userDomainMask,
                                        appropriateFor: destination, create: true)
        defer { try? manager.removeItem(at: directory) }
        let staging = directory.appendingPathComponent("history.sqlite")
        try db.query(sql: "VACUUM INTO ?;") { statement in
            try statement.bindText(staging.path, at: 1)
            try statement.executeUpdate()
        } process: { _ in }
        let copy = try SQLiteDatabase(path: staging.path)
        try copy.execute(sql: "PRAGMA application_id = \(Self.backupApplicationID);")
        try copy.execute(sql: "PRAGMA wal_checkpoint(TRUNCATE);")
        copy.close()
        try manager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: staging.path)
        if manager.fileExists(atPath: destination.path) {
            _ = try manager.replaceItemAt(destination, withItemAt: staging, options: .usingNewMetadataOnly)
        } else {
            try manager.moveItem(at: staging, to: destination)
        }
    }

    /// Replaces every page of the live database with the selected backup's pages.
    ///
    /// The file is validated structurally and nothing more: `application_id` is a marker that
    /// this app writes, not a signature, so a file assembled to satisfy the checks below can
    /// still inject rows. What the checks do buy is that a truncated, foreign, or newer-build
    /// file cannot land in the live database as a half-readable schema. A backup written by an
    /// older build restores into the current schema through the ordinary migrator.
    ///
    /// Before any page is replaced the current database is copied to a `.pre-restore` snapshot,
    /// which also supplies the settings and cache tables this history restore must not replace.
    func restoreSQLiteBackup(from source: URL, passphrase: String? = nil) throws {
        try withStagedBackup(from: source, passphrase: passphrase) { copy, directory, _ in
            let blocked = beginHistoryErase(scope: .everything(.all))
            defer { endHistoryErase(blocked) }
            try eraseWithHistoryBarrier {
                let snapshot = try writePreRestoreSnapshot(in: directory)
                try Self.restorePreservedTables(from: snapshot, into: copy)
                let invalidReference = try copy.query(sql: "PRAGMA foreign_key_check;") { try $0.stepOrThrow() }
                guard !invalidReference, copy.passesQuickCheck() else { throw DatabaseBackupError.invalidBackup }
                // Rows removed before the restore belong to the history it replaces.
                try db.discardUndo()
                try db.restorePages(from: copy)
            }
        }
    }

    /// What a restore would bring in and what it would replace. It works on a temporary copy of
    /// the backup and only reads the live database.
    func previewSQLiteBackup(from source: URL, passphrase: String? = nil) throws -> BackupPreview {
        try withStagedBackup(from: source, passphrase: passphrase) { copy, _, version in
            BackupPreview(backupSchemaVersion: version,
                          currentSchemaVersion: Self.latestSchemaVersion,
                          backup: try Self.historySummary(of: copy),
                          current: try Self.historySummary(of: db))
        }
    }

    /// Restores the backup into a throwaway database and reads sample records back. The live
    /// database is not opened, and the private folder is removed whether or not the check passes.
    func verifySQLiteBackup(from source: URL, passphrase: String? = nil) throws -> BackupPreview.Summary {
        try withStagedBackup(from: source, passphrase: passphrase) { copy, directory, _ in
            let isolated = try SQLiteDatabase(path: directory.appendingPathComponent("check.sqlite").path)
            defer { isolated.close() }
            try isolated.restorePages(from: copy)
            let summary = try Self.historySummary(of: isolated)
            guard isolated.passesQuickCheck(), summary == (try Self.historySummary(of: copy)) else {
                throw DatabaseBackupError.invalidBackup
            }
            try Self.readSamples(of: isolated, table: "telemetry_logs",
                                 columns: HistoryRowDecoder.Columns.telemetry, decode: HistoryRowDecoder.telemetry)
            try Self.readSamples(of: isolated, table: "charging_samples",
                                 columns: HistoryRowDecoder.Columns.chargingSample, decode: HistoryRowDecoder.chargingSample)
            return summary
        }
    }

    /// Every one of the newest rows has to decode the way the history views read it.
    private static func readSamples<Record>(of database: SQLiteDatabase, table: String, columns: String,
                                            decode: (SQLiteStatement) -> Record?) throws {
        let newest = "FROM \(table) ORDER BY timestamp DESC LIMIT 20"
        let stored = try database.query(sql: "SELECT COUNT(*) FROM (SELECT 1 \(newest));") { statement in
            try statement.stepOrThrow() ? Int(statement.columnInt64(at: 0) ?? 0) : 0
        }
        let decoded = try database.query(sql: "SELECT \(columns) \(newest);") { statement in
            try HistoryRowDecoder.rows(statement, decode: decode).count
        }
        guard decoded == stored else { throw DatabaseBackupError.invalidBackup }
    }

    /// The cars with stored history in this scope, and how much there is.
    func storedHistory(_ scope: VehicleScope) -> (vins: [String], chargingSessions: Int, readings: Int) {
        let tables = ["charging_sessions", "telemetry_logs", "charging_samples", "fuel_entries",
                      "maintenance_entries", "vehicle_snapshots"]
        let selects: [String] = tables.map { (table: String) -> String in "SELECT vin FROM \(table)" }
        let union: String = selects.joined(separator: " UNION ")
        let vins: [String] = (try? db.query(sql: "SELECT vin FROM (\(union)) ORDER BY vin;") { statement -> [String] in
            var found: [String] = []
            while try statement.stepOrThrow() {
                if let vin = statement.columnText(at: 0), scope.covers(vin) { found.append(vin) }
            }
            return found
        }) ?? []
        func rows(_ table: String) -> Int {
            (try? db.query(sql: "SELECT vin, COUNT(*) FROM \(table) GROUP BY vin;") { statement -> Int in
                var total = 0
                while try statement.stepOrThrow() {
                    if scope.covers(statement.columnText(at: 0) ?? "") { total += Int(statement.columnInt64(at: 1) ?? 0) }
                }
                return total
            }) ?? 0
        }
        return (vins, rows("charging_sessions"), rows("telemetry_logs"))
    }

    private static func historySummary(of database: SQLiteDatabase) throws -> BackupPreview.Summary {
        let sources = [("charging_sessions", "started_at"), ("telemetry_logs", "timestamp"),
                       ("charging_samples", "timestamp")]
        let sampled: [String] = sources.map { (table: String, column: String) -> String in
            "SELECT vin, \(column) AS at FROM \(table)"
        }
        let dated: [String] = ["fuel_entries", "maintenance_entries"].map { (table: String) -> String in
            "SELECT vin, date AS at FROM \(table)"
        }
        let union: [String] = sampled + dated
        let cars = union.joined(separator: " UNION ALL ")
        var summary = BackupPreview.Summary()
        try database.query(sql: "SELECT COUNT(DISTINCT vin), MIN(at), MAX(at) FROM (\(cars));") { statement in
            if try statement.stepOrThrow() {
                summary.carCount = Int(statement.columnInt64(at: 0) ?? 0)
                summary.earliest = statement.columnDate(at: 1)
                summary.latest = statement.columnDate(at: 2)
            }
        }
        func count(_ table: String) throws -> Int {
            try database.query(sql: "SELECT COUNT(*) FROM \(table);") { statement in
                try statement.stepOrThrow() ? Int(statement.columnInt64(at: 0) ?? 0) : 0
            }
        }
        summary.chargingSessions = try count("charging_sessions")
        summary.readings = try count("telemetry_logs")
        return summary
    }

    /// Copies the backup to a private folder, checks it and upgrades it to this build's schema,
    /// then hands it to `body`. Nothing here writes to the live database.
    func withStagedBackup<Result>(
        from source: URL, passphrase: String?, _ body: (SQLiteDatabase, URL, _ originalVersion: Int) throws -> Result
    ) throws -> Result {
        let manager = FileManager.default
        let directory = manager.temporaryDirectory.appendingPathComponent("hisingen-restore-\(UUID())")
        try manager.createDirectory(at: directory, withIntermediateDirectories: false,
                                    attributes: [.posixPermissions: 0o700])
        defer { try? manager.removeItem(at: directory) }
        let staging = directory.appendingPathComponent("history.sqlite")
        let sourceFile = source.resolvingSymlinksInPath()
        guard try sourceFile.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile == true else {
            throw DatabaseBackupError.invalidBackup
        }
        if PortableBackupArchive.isArchive(sourceFile) {
            guard let passphrase else { throw DatabaseBackupError.passphraseRequired }
            do {
                try PortableBackupArchive.open(sourceFile, to: staging, passphrase: passphrase)
            } catch is PortableBackupArchive.ArchiveError {
                throw DatabaseBackupError.cannotDecrypt
            }
        } else {
            try manager.copyItem(at: sourceFile, to: staging)
        }
        let copy: SQLiteDatabase
        do {
            copy = try SQLiteDatabase(path: staging.path)
        } catch {
            // A file SQLite will not even open is not a backup this app can read.
            throw DatabaseBackupError.invalidBackup
        }
        defer { copy.close() }
        try copy.execute(sql: "PRAGMA trusted_schema = OFF;")
        guard copy.passesQuickCheck(), try Self.backupPragma("application_id", in: copy) == Self.backupApplicationID else {
            throw DatabaseBackupError.invalidBackup
        }
        let version = try Self.backupPragma("user_version", in: copy)
        guard version >= 1 else { throw DatabaseBackupError.invalidBackup }
        guard version <= Int64(Self.latestSchemaVersion) else {
            throw DatabaseBackupError.unsupportedVersion(
                storeVersion: Int(version), supportedVersion: Self.latestSchemaVersion)
        }
        let unexpectedObjects = try copy.query(
            sql: "SELECT 1 FROM sqlite_schema WHERE type IN ('trigger', 'view') OR sql LIKE 'CREATE VIRTUAL TABLE%' LIMIT 1;"
        ) { statement in
            try statement.stepOrThrow()
        }
        let brokenReferences = try copy.query(sql: "PRAGMA foreign_key_check;") { statement in
            try statement.stepOrThrow()
        }
        guard !unexpectedObjects, !brokenReferences else { throw DatabaseBackupError.invalidBackup }
        let reference = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        try Self.validateBackupStructure(of: copy, against: reference.db)

        if version < Int64(Self.latestSchemaVersion) {
            _ = VehicleDatabase(database: copy)
        }
        guard try Self.backupPragma("user_version", in: copy) == Int64(Self.latestSchemaVersion),
              try Self.backupTables(in: copy) == Self.backupTables(in: reference.db) else {
            throw DatabaseBackupError.invalidBackup
        }

        return try body(copy, directory, Int(version))
    }

    /// Structure-only validation. Every table and column the backup declares must also exist in
    /// this build's schema with the same declared type, primary-key position, and nullability,
    /// which is what an older — additive-only — schema still satisfies. A foreign SQLite file
    /// fails on the first unknown table or column, or on the missing core history tables.
    ///
    /// This proves shape, never origin: see the file-level note on `backupApplicationID`.
    private static func validateBackupStructure(of backup: SQLiteDatabase,
                                                against live: SQLiteDatabase) throws {
        let backedUp = try backupTables(in: backup)
        guard !backedUp.isEmpty else { throw DatabaseBackupError.invalidBackup }
        for required in restoreRequiredTables where backedUp[required] == nil {
            throw DatabaseBackupError.invalidBackup
        }
        let expected = try backupTables(in: live)
        for (table, columns) in backedUp {
            guard let known = expected[table] else { throw DatabaseBackupError.invalidBackup }
            let knownColumns = Set(known)
            guard columns.allSatisfy(knownColumns.contains) else {
                throw DatabaseBackupError.invalidBackup
            }
        }
    }

    /// Writes a full-size copy of the live database before `restorePages` overwrites it, and
    /// returns the temporary copy used to preserve non-history tables in staging.
    ///
    /// Mirrors the migration path's `*.pre-vN.bak`: written with `VACUUM INTO`, mode 0600, and
    /// rotated so only the snapshot for the running schema version survives. A file-backed
    /// database that cannot take a snapshot refuses the restore rather than destroy it.
    func writePreRestoreSnapshot(in directory: URL) throws -> URL {
        let staging = directory.appendingPathComponent("pre-restore.sqlite")
        do {
            try db.query(sql: "VACUUM INTO ?;") { statement in
                try statement.bindText(staging.path, at: 1)
                try statement.executeUpdate()
            } process: { _ in }
        } catch {
            logger.error("Pre-restore database snapshot failed: \(error, privacy: .public)")
            throw DatabaseBackupError.preRestoreBackupFailed
        }
        let manager = FileManager.default
        guard db.path != ":memory:", db.path != ":unavailable:", !db.path.isEmpty else { return staging }
        let target = db.path + ".pre-restore-\(schemaVersion()).bak"
        guard isSafeBackupPath(target, basePath: db.path) else {
            logger.error("Refusing pre-restore snapshot to unsafe path")
            throw DatabaseBackupError.preRestoreBackupFailed
        }
        let pending = target + ".tmp"
        do {
            try manager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: staging.path)
            try? manager.removeItem(atPath: pending)
            try manager.copyItem(atPath: staging.path, toPath: pending)
            try manager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: pending)
            try? manager.removeItem(atPath: target)
            try manager.moveItem(atPath: pending, toPath: target)
        } catch {
            try? manager.removeItem(atPath: pending)
            logger.error("Pre-restore database snapshot failed: \(error, privacy: .public)")
            throw DatabaseBackupError.preRestoreBackupFailed
        }
        pruneRestoreBackups(keeping: (target as NSString).lastPathComponent)
        logger.notice("Wrote pre-restore database snapshot to \(target, privacy: .public)")
        return staging
    }

    /// Keeps only the pre-restore snapshot for the running schema version, the way
    /// `pruneMigrationBackups` keeps only the current migration's recovery point.
    private func pruneRestoreBackups(keeping retainedName: String) {
        let directory = (db.path as NSString).deletingLastPathComponent
        let prefix = (db.path as NSString).lastPathComponent + ".pre-restore-"
        guard let entries = try? FileManager.default.contentsOfDirectory(atPath: directory) else { return }
        for entry in entries where entry.hasPrefix(prefix) && entry != retainedName
            && (entry.hasSuffix(".bak") || entry.hasSuffix(".bak.tmp")) {
            try? FileManager.default.removeItem(atPath: (directory as NSString).appendingPathComponent(entry))
        }
    }

    /// Copies the settings and cache tables from the pre-restore snapshot into the
    /// staged database, so restoring history does not replace the reader's themes, cached
    /// images, price cache, or provider backoff state.
    private static func restorePreservedTables(from snapshot: URL, into db: SQLiteDatabase) throws {
        let path = snapshot.resolvingSymlinksInPath().standardizedFileURL.path
        guard !path.isEmpty, !path.contains("\0"), !path.contains(";"), !path.contains("--") else {
            throw DatabaseBackupError.preRestoreBackupFailed
        }
        let escaped = path.replacingOccurrences(of: "'", with: "''")
        try db.execute(sql: "ATTACH DATABASE '\(escaped)' AS preserved;")
        do {
            try db.withTransaction {
                for table in Self.restorePreservedTables {
                    guard try Self.tableExists(table, in: db, schema: "preserved"),
                          try Self.tableExists(table, in: db, schema: "main") else { continue }
                    let current = Set(try Self.columnNames(of: table, in: db, schema: "main"))
                    let columns = try Self.columnNames(of: table, in: db, schema: "preserved")
                        .filter(current.contains)
                    guard !columns.isEmpty else { continue }
                    let list = columns.joined(separator: ", ")
                    try db.execute(sql: """
                        DELETE FROM main.\(table);
                        INSERT INTO main.\(table) (\(list)) SELECT \(list) FROM preserved.\(table);
                        """)
                }
            }
            try db.execute(sql: "DETACH DATABASE preserved;")
        } catch {
            try? db.execute(sql: "DETACH DATABASE preserved;")
            throw error
        }
    }

    private static func tableExists(_ table: String, in database: SQLiteDatabase,
                                    schema: String) throws -> Bool {
        try database.query(
            sql: "SELECT 1 FROM \(schema).sqlite_schema WHERE type = 'table' AND name = ?;"
        ) { statement in
            try statement.bindText(table, at: 1)
        } process: { statement in
            try statement.stepOrThrow()
        }
    }

    private static func columnNames(of table: String, in database: SQLiteDatabase,
                                    schema: String) throws -> [String] {
        try database.query(
            sql: "SELECT name FROM pragma_table_info('\(table)', '\(schema)') ORDER BY cid;"
        ) { _ in } process: { statement in
            var names: [String] = []
            while try statement.stepOrThrow() {
                if let name = statement.columnText(at: 0) { names.append(name) }
            }
            return names
        }
    }

    private static func backupPragma(_ name: String, in database: SQLiteDatabase) throws -> Int64 {
        try database.query(sql: "PRAGMA \(name);") { statement in
            try statement.stepOrThrow() ? statement.columnInt64(at: 0) ?? 0 : 0
        }
    }

    private static func backupTables(in database: SQLiteDatabase) throws -> [String: [String]] {
        try database.query(sql: """
        SELECT s.name, p.name || ':' || p.type || ':' || p.pk || ':' || p."notnull"
        FROM sqlite_schema AS s, pragma_table_info(s.name) AS p
        WHERE s.type = 'table' AND s.name NOT LIKE 'sqlite_%' ORDER BY s.name, p.name;
        """) { statement in
            var tables: [String: [String]] = [:]
            while try statement.stepOrThrow() {
                if let table = statement.columnText(at: 0), let column = statement.columnText(at: 1) {
                    tables[table, default: []].append(column)
                }
            }
            return tables
        }
    }

    /// Complete local-history export as one JSON document – every table for every vehicle.
    /// Intended for backup/migration between Macs. Coordinates are included only when the
    /// caller explicitly opts in, mirroring the location-history preference elsewhere.
    /// Note: this is a snapshot for humans/backup tooling; there is deliberately no import,
    /// to keep a tampered file from injecting fake telemetry.
    private struct BackupDocument: Encodable {
        let schema: String
        let exportedAt: String
        let includesCoordinates: Bool
        let chargingSessions: [BackupSession]
        let telemetry: [BackupTelemetry]
        let chargingSamples: [HistoricalChargingSample]
        let batteryHealth: [BackupBatteryHealth]
        let airQuality: [BackupAirQuality]
        let tyrePressure: [TyrePressureRecord]
        let warningEvents: [WarningEventRecord]
        let remoteCommands: [BackupCommandAudit]
        let connectivity: [ConnectivityRecord]
        let cabinClimate: [CabinClimateRecord]
        let fuelEntries: [FuelEntry]
        let maintenanceEntries: [BackupMaintenanceEntry]
        let ownership: [BackupOwnership]
        let tripTags: [BackupTripTag]
        let loggedTrips: [BackupLoggedTrip]
        let tripDetails: [BackupTripDetails]
        let namedPlaces: [BackupNamedPlace]
        let tripCorrections: [BackupTripCorrection]
        let tripLogExceptions: [BackupTripLogException]
        let tripImportBatches: [BackupTripImport]
        let vehicleMetrics: [BackupVehicleMetric]
        let monthlyTotals: [ArchivedMonth]
        let electricityContracts: [DatedElectricityContract]
        let importedReceipts: [BackupReceipt]
        let billLines: [BackupBillLine]
        let attachments: [BackupAttachment]
        let dueDates: [VehicleDueDate]
        let tripExtras: [TripExtra]
        let ownershipRecords: [BackupOwnershipRecord]
    }

    private struct BackupOwnershipRecord: Encodable {
        let vin: String
        let kind: String
        let id: String
        let json: String
    }

    func exportBackupJSON(includeCoordinates: Bool) throws -> Data {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]

        let document = BackupDocument(
            schema: "hisingen-backup-v1",
            exportedAt: Format.iso8601String(from: Date()),
            includesCoordinates: includeCoordinates,
            chargingSessions: try backupChargingSessions(includeCoordinates: includeCoordinates),
            telemetry: try backupTelemetry(includeCoordinates: includeCoordinates),
            chargingSamples: try chargingSamplesAll(),
            batteryHealth: try batteryHealthHistoryAll(),
            airQuality: try airQualityAll(),
            tyrePressure: try tyrePressureAll(),
            warningEvents: try warningEventsAll(),
            remoteCommands: try commandAuditsAll(),
            connectivity: try connectivityAll(),
            cabinClimate: try cabinClimateAll(),
            fuelEntries: try fuelEntriesAll(),
            maintenanceEntries: try maintenanceEntriesAll(),
            ownership: try ownershipAll(),
            tripTags: try tripTagsAll(),
            loggedTrips: try loggedTripsAll(includeCoordinates: includeCoordinates),
            tripDetails: try tripDetailsAll(includePlaces: includeCoordinates),
            namedPlaces: namedPlacesAll(includeCoordinates: includeCoordinates),
            tripCorrections: try tripCorrectionsAll(),
            tripLogExceptions: try tripLogExceptionsAll(),
            tripImportBatches: try tripImportsAll(),
            vehicleMetrics: try vehicleMetricsAll(),
            monthlyTotals: try archivedMonthsAll(),
            electricityContracts: costs.contracts(),
            importedReceipts: try receiptsAll(),
            billLines: try billLinesAll(),
            attachments: try costs.attachmentsAll().map {
                BackupAttachment(vin: $0.vin, fileName: $0.fileName, addedAt: Format.iso8601String(from: $0.addedAt))
            },
            dueDates: dueDates(),
            tripExtras: tripExtras(),
            ownershipRecords: try allOwnershipRecords().map {
                BackupOwnershipRecord(vin: $0.vin, kind: $0.kind, id: $0.id, json: $0.json)
            }
        )
        return try encoder.encode(document)
    }

    // MARK: - Backup internals

    private struct BackupReceipt: Encodable {
        let vin: String
        let sessionStartedAt: String
        let amount: Double
        let currency: String
    }

    private struct BackupBillLine: Encodable {
        let startedAt: String
        let endedAt: String?
        let energyKwh: Double?
        let amount: Double
        let currency: String
        let category: String
        let description: String
    }

    /// Names only. The files themselves travel in the full database backup.
    private struct BackupAttachment: Encodable {
        let vin: String
        let fileName: String
        let addedAt: String
    }

    private func receiptsAll() throws -> [BackupReceipt] {
        try db.query(sql: """
        SELECT r.vin, s.started_at, r.amount, r.currency
        FROM charging_receipts r JOIN charging_sessions s ON s.id = r.session_id ORDER BY s.started_at DESC;
        """) { _ in } process: { statement in
            try HistoryRowDecoder.rows(statement) { row -> BackupReceipt? in
                guard let vin = row.columnText(at: 0), let start = row.columnDate(at: 1),
                      let amount = row.columnDouble(at: 2), let currency = row.columnText(at: 3) else { return nil }
                return BackupReceipt(vin: vin, sessionStartedAt: Format.iso8601String(from: start),
                                     amount: amount, currency: currency)
            }
        }
    }

    private func billLinesAll() throws -> [BackupBillLine] {
        try db.query(sql: """
        SELECT started_at, ended_at, energy_kwh, amount, currency, category, description
        FROM bill_lines ORDER BY started_at DESC;
        """) { _ in } process: { statement in
            try HistoryRowDecoder.rows(statement) { row -> BackupBillLine? in
                guard let start = row.columnDate(at: 0), let amount = row.columnDouble(at: 3),
                      let currency = row.columnText(at: 4), let category = row.columnText(at: 5) else { return nil }
                return BackupBillLine(startedAt: Format.iso8601String(from: start),
                                      endedAt: row.columnDate(at: 1).map(Format.iso8601String(from:)),
                                      energyKwh: row.columnDouble(at: 2), amount: amount, currency: currency,
                                      category: category, description: row.columnText(at: 6) ?? "")
            }
        }
    }

    private struct BackupSession: Encodable {
        let vin: String
        let startedAt: String
        let endedAt: String?
        let startSoc: Double
        let endSoc: Double?
        let energyKwh: Double
        let peakKw: Double
        let averageKw: Double
        let locationName: String?
        let lifecycle: String
        let completionReason: String?
        let energySource: String
        let confidence: String
        let sampleCoverage: Double?
        let usableCapacityKwh: Double?
        let tariffPricePerKwh: Double?
        let nightTariffEnabled: Bool
        let nightTariffPricePerKwh: Double?
        let nightTariffStartHour: Int?
        let nightTariffEndHour: Int?
        let estimatedCost: Double?
        let currency: String?
        let targetSoc: Double?
        let summaryVersion: Int
        let wallboxChargerID: String?
        let wallboxEnergyKwh: Double?
        let wallboxEnergySource: String?
        let wallboxMeasuredAt: String?
        let wallboxCost: Double?
        let wallboxCostMethod: String?
        let wallboxPriceSource: String?
        let wallboxCurrency: String?
        let place: String
        let costManuallyEdited: Bool
        let spotEstimatedCost: Double?
    }

    private func backupChargingSessions(includeCoordinates: Bool) throws -> [BackupSession] {
        let sql = """
        SELECT vin, started_at, ended_at, start_soc, end_soc, energy_delivered_kwh,
               peak_power_kw, average_power_kw, location_name, lifecycle_state,
               completion_reason, energy_source, confidence, sample_coverage,
               usable_capacity_kwh, tariff_price_per_kwh, night_tariff_enabled,
               night_tariff_price_per_kwh, night_tariff_start_hour,
               night_tariff_end_hour, estimated_cost, currency_symbol, target_soc,
               summary_version, wallbox_charger_id, wallbox_energy_kwh, wallbox_energy_source,
               wallbox_measured_at, wallbox_cost, wallbox_cost_method, wallbox_price_source,
               charging_place, wallbox_currency, cost_manually_edited, spot_estimated_cost
        FROM charging_sessions ORDER BY started_at DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt -> [BackupSession] in
            var out: [BackupSession] = []
            while try stmt.stepOrThrow() {
                guard let vin = stmt.columnText(at: 0), let startedAt = stmt.columnDate(at: 1),
                      let startSoc = stmt.columnDouble(at: 3) else { continue }
                out.append(BackupSession(
                    vin: vin,
                    startedAt: Format.iso8601String(from: startedAt),
                    endedAt: stmt.columnDate(at: 2).map { Format.iso8601String(from: $0) },
                    startSoc: startSoc,
                    endSoc: stmt.columnDouble(at: 4),
                    energyKwh: stmt.columnDouble(at: 5) ?? 0,
                    peakKw: stmt.columnDouble(at: 6) ?? 0,
                    averageKw: stmt.columnDouble(at: 7) ?? 0,
                    locationName: includeCoordinates ? stmt.columnText(at: 8) : nil,
                    lifecycle: stmt.columnText(at: 9) ?? "legacy",
                    completionReason: stmt.columnText(at: 10),
                    energySource: stmt.columnText(at: 11) ?? "legacy_estimate",
                    confidence: stmt.columnText(at: 12) ?? "low",
                    sampleCoverage: stmt.columnDouble(at: 13),
                    usableCapacityKwh: stmt.columnDouble(at: 14),
                    tariffPricePerKwh: stmt.columnDouble(at: 15),
                    nightTariffEnabled: (stmt.columnInt64(at: 16) ?? 0) != 0,
                    nightTariffPricePerKwh: stmt.columnDouble(at: 17),
                    nightTariffStartHour: stmt.columnInt64(at: 18).map(Int.init),
                    nightTariffEndHour: stmt.columnInt64(at: 19).map(Int.init),
                    estimatedCost: stmt.columnDouble(at: 20),
                    currency: stmt.columnText(at: 21),
                    targetSoc: stmt.columnDouble(at: 22),
                    summaryVersion: Int(stmt.columnInt64(at: 23) ?? 1),
                    wallboxChargerID: stmt.columnText(at: 24),
                    wallboxEnergyKwh: stmt.columnDouble(at: 25),
                    wallboxEnergySource: stmt.columnText(at: 26),
                    wallboxMeasuredAt: stmt.columnDate(at: 27).map { Format.iso8601String(from: $0) },
                    wallboxCost: stmt.columnDouble(at: 28),
                    wallboxCostMethod: stmt.columnText(at: 29),
                    wallboxPriceSource: stmt.columnText(at: 30),
                    wallboxCurrency: stmt.columnText(at: 32),
                    place: stmt.columnText(at: 31) ?? "home",
                    costManuallyEdited: (stmt.columnInt64(at: 33) ?? 0) != 0,
                    spotEstimatedCost: stmt.columnDouble(at: 34)
                ))
            }
            return out
        }
    }

    private struct BackupTelemetry: Encodable {
        let vin: String
        let timestamp: String
        let odometerKm: Double?
        let averageConsumption: Double?
        let unit: String?
        let ambientTempC: Double?
        let latitude: Double?
        let longitude: Double?
    }

    private func backupTelemetry(includeCoordinates: Bool) throws -> [BackupTelemetry] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.telemetry)
        FROM telemetry_logs ORDER BY timestamp DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.telemetry).map { row in
                // Coordinates are dropped here rather than at the query, which is where the
                // guarantee has always lived: `includeCoordinates` decides what reaches the
                // file, and the file is what leaves the machine.
                BackupTelemetry(
                    vin: row.vin, timestamp: Format.iso8601String(from: row.timestamp),
                    odometerKm: row.odometerKm,
                    averageConsumption: row.averageConsumption,
                    unit: row.averageConsumptionUnit,
                    ambientTempC: row.ambientTemperatureCelsius,
                    latitude: includeCoordinates ? row.latitude : nil,
                    longitude: includeCoordinates ? row.longitude : nil
                )
            }
        }
    }

    private func chargingSamplesAll() throws -> [HistoricalChargingSample] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.chargingSample)
        FROM charging_samples ORDER BY timestamp ASC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.chargingSample)
        }
    }

    private func connectivityAll() throws -> [ConnectivityRecord] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.connectivity)
        FROM connectivity_history ORDER BY timestamp DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.connectivity)
        }
    }

    private func cabinClimateAll() throws -> [CabinClimateRecord] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.cabinClimate)
        FROM cabin_climate_history ORDER BY timestamp DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.cabinClimate)
        }
    }

    private func tyrePressureAll() throws -> [TyrePressureRecord] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.tyrePressure)
        FROM tyre_pressure_history ORDER BY timestamp DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.tyrePressure)
        }
    }

    private func warningEventsAll() throws -> [WarningEventRecord] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.warningEvent)
        FROM vehicle_warning_events ORDER BY first_seen DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.warningEvent)
        }
    }

    private func fuelEntriesAll() throws -> [FuelEntry] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.fuelEntry)
        FROM fuel_entries ORDER BY date DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.fuelEntry)
        }
    }

    private func maintenanceEntriesAll() throws -> [BackupMaintenanceEntry] {
        let sql = """
        SELECT vin, date, odometer_km, kind, title, notes, cost
        FROM maintenance_entries ORDER BY date DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupMaintenanceEntry] = []
            while try stmt.stepOrThrow() {
                rows.append(BackupMaintenanceEntry(
                    vin: stmt.columnText(at: 0) ?? "",
                    date: stmt.columnDate(at: 1).map { Format.iso8601String(from: $0) } ?? "",
                    odometerKm: stmt.columnInt64(at: 2).map(Int.init),
                    kind: stmt.columnText(at: 3) ?? "",
                    title: stmt.columnText(at: 4) ?? "",
                    notes: stmt.columnText(at: 5),
                    cost: stmt.columnDouble(at: 6)))
            }
            return rows
        }
    }

    private func ownershipAll() throws -> [BackupOwnership] {
        let sql = """
        SELECT vin, purchase_price, purchase_date, annual_decline_percent FROM vehicle_ownership;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupOwnership] = []
            while try stmt.stepOrThrow() {
                rows.append(BackupOwnership(
                    vin: stmt.columnText(at: 0) ?? "",
                    purchasePrice: stmt.columnDouble(at: 1) ?? 0,
                    purchaseDate: stmt.columnDate(at: 2).map { Format.iso8601String(from: $0) } ?? "",
                    annualDeclinePercent: stmt.columnDouble(at: 3) ?? 0))
            }
            return rows
        }
    }

    private struct BackupTripTag: Encodable {
        let tripID: String
        let vin: String
        let purpose: String
        let updatedAt: String
    }

    private func tripTagsAll() throws -> [BackupTripTag] {
        let sql = "SELECT trip_id, vin, purpose, updated_at FROM trip_tags ORDER BY updated_at DESC;"
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupTripTag] = []
            while try stmt.stepOrThrow() {
                guard let tripID = stmt.columnText(at: 0),
                      let vin = stmt.columnText(at: 1),
                      let purpose = stmt.columnText(at: 2) else { continue }
                rows.append(BackupTripTag(
                    tripID: tripID,
                    vin: vin,
                    purpose: purpose,
                    updatedAt: stmt.columnDate(at: 3).map { Format.iso8601String(from: $0) } ?? ""))
            }
            return rows
        }
    }

    private struct BackupLoggedTrip: Encodable {
        let id: String
        let vin: String
        let startedAt: String
        let endedAt: String
        let distanceKm: Double
        let startOdometerKm: Double?
        let endOdometerKm: Double?
        let startLatitude: Double?
        let startLongitude: Double?
        let endLatitude: Double?
        let endLongitude: Double?
        let source: String
    }

    private func loggedTripsAll(includeCoordinates: Bool) throws -> [BackupLoggedTrip] {
        try db.readQuery(sql: "SELECT \(HistoryRowDecoder.Columns.loggedTrip) FROM logged_trips ORDER BY ended_at DESC;") { _ in
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.loggedTrip)
        }.map { trip in
            BackupLoggedTrip(
                id: trip.id, vin: trip.vin, startedAt: Format.iso8601String(from: trip.startedAt),
                endedAt: Format.iso8601String(from: trip.endedAt), distanceKm: trip.distanceKm,
                startOdometerKm: trip.startOdometerKm, endOdometerKm: trip.endOdometerKm,
                startLatitude: includeCoordinates ? trip.startLatitude : nil,
                startLongitude: includeCoordinates ? trip.startLongitude : nil,
                endLatitude: includeCoordinates ? trip.endLatitude : nil,
                endLongitude: includeCoordinates ? trip.endLongitude : nil,
                source: trip.source.rawValue)
        }
    }

    private struct BackupTripDetails: Encodable {
        let tripID: String
        let vin: String
        let startPlace: String?
        let endPlace: String?
        let note: String
    }

    /// An address says where the car was as plainly as a coordinate does, so it follows the same choice.
    private func tripDetailsAll(includePlaces: Bool) throws -> [BackupTripDetails] {
        let sql = "SELECT trip_id, vin, start_place, end_place, note FROM trip_details ORDER BY updated_at DESC;"
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupTripDetails] = []
            while try stmt.stepOrThrow() {
                guard let tripID = stmt.columnText(at: 0), let vin = stmt.columnText(at: 1) else { continue }
                rows.append(BackupTripDetails(
                    tripID: tripID, vin: vin,
                    startPlace: includePlaces ? stmt.columnText(at: 2) : nil,
                    endPlace: includePlaces ? stmt.columnText(at: 3) : nil,
                    note: stmt.columnText(at: 4) ?? ""))
            }
            return rows
        }
    }

    private struct BackupNamedPlace: Encodable {
        let id: String
        let name: String
        let latitude: Double?
        let longitude: Double?
        let radiusMeters: Double
    }

    private struct BackupTripCorrection: Encodable {
        let id: String
        let vin: String
        let kind: String
        let from: String
        let to: String
    }

    private struct BackupTripLogException: Encodable {
        let issueID: String
        let vin: String
    }

    private struct BackupTripImport: Encodable {
        let tripID: String
        let vin: String
        let batchID: String
        let fileName: String
        let importedAt: String
    }

    private func namedPlacesAll(includeCoordinates: Bool) -> [BackupNamedPlace] {
        history.namedPlaces().map { place -> BackupNamedPlace in
            BackupNamedPlace(id: place.id, name: place.name,
                             latitude: includeCoordinates ? place.latitude : nil,
                             longitude: includeCoordinates ? place.longitude : nil,
                             radiusMeters: place.radiusMeters)
        }
    }

    private func tripCorrectionsAll() throws -> [BackupTripCorrection] {
        let sql = "SELECT id, vin, kind, from_at, to_at FROM trip_corrections ORDER BY created_at;"
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupTripCorrection] = []
            while try stmt.stepOrThrow() {
                guard let id = stmt.columnText(at: 0), let vin = stmt.columnText(at: 1),
                      let kind = stmt.columnText(at: 2), let from = stmt.columnDate(at: 3),
                      let to = stmt.columnDate(at: 4) else { continue }
                rows.append(BackupTripCorrection(id: id, vin: vin, kind: kind,
                                                 from: Format.iso8601String(from: from),
                                                 to: Format.iso8601String(from: to)))
            }
            return rows
        }
    }

    private func tripLogExceptionsAll() throws -> [BackupTripLogException] {
        try db.readQuery(sql: "SELECT issue_id, vin FROM trip_log_exceptions ORDER BY created_at;") { _ in } process: { stmt in
            var rows: [BackupTripLogException] = []
            while try stmt.stepOrThrow() {
                guard let issue = stmt.columnText(at: 0), let vin = stmt.columnText(at: 1) else { continue }
                rows.append(BackupTripLogException(issueID: issue, vin: vin))
            }
            return rows
        }
    }

    private func tripImportsAll() throws -> [BackupTripImport] {
        let sql = "SELECT trip_id, vin, batch_id, file_name, imported_at FROM trip_import_batches ORDER BY imported_at;"
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupTripImport] = []
            while try stmt.stepOrThrow() {
                guard let trip = stmt.columnText(at: 0), let vin = stmt.columnText(at: 1),
                      let batch = stmt.columnText(at: 2), let date = stmt.columnDate(at: 4) else { continue }
                rows.append(BackupTripImport(tripID: trip, vin: vin, batchID: batch,
                                             fileName: stmt.columnText(at: 3) ?? "",
                                             importedAt: Format.iso8601String(from: date)))
            }
            return rows
        }
    }

    private struct BackupVehicleMetric: Encodable {
        let vin: String
        let timestamp: String
        let metric: String
        let value: Double?
        let text: String?
        let ref: String?
    }

    private func vehicleMetricsAll() throws -> [BackupVehicleMetric] {
        let sql = "SELECT vin, timestamp, metric, value, text, ref FROM vehicle_metric_log ORDER BY timestamp DESC;"
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            var rows: [BackupVehicleMetric] = []
            while try stmt.stepOrThrow() {
                guard let vin = stmt.columnText(at: 0),
                      let timestamp = stmt.columnDate(at: 1),
                      let metric = stmt.columnText(at: 2) else { continue }
                rows.append(BackupVehicleMetric(
                    vin: vin,
                    timestamp: Format.iso8601String(from: timestamp),
                    metric: metric,
                    value: stmt.columnDouble(at: 3),
                    text: stmt.columnText(at: 4),
                    ref: stmt.columnText(at: 5)))
            }
            return rows
        }
    }

    private struct BackupMaintenanceEntry: Encodable {
        let vin: String
        let date: String
        let odometerKm: Int?
        let kind: String
        let title: String
        let notes: String?
        let cost: Double?
    }

    private struct BackupOwnership: Encodable {
        let vin: String
        let purchasePrice: Double
        let purchaseDate: String
        let annualDeclinePercent: Double
    }

    private struct BackupBatteryHealth: Encodable {
        let vin: String
        let timestamp: String
        let odometerKm: Double
        let stateOfHealthPct: Double
        let degradationPct: Double
        let effectiveUsableKwh: Double
        let measurementSource: String
    }

    private func batteryHealthHistoryAll() throws -> [BackupBatteryHealth] {
        try batteryHealthHistoryAllRows().map { row in
            BackupBatteryHealth(
                vin: row.vin, timestamp: Format.iso8601.string(from: row.timestamp),
                odometerKm: row.odometerKm, stateOfHealthPct: row.stateOfHealthPct,
                degradationPct: row.degradationPct, effectiveUsableKwh: row.effectiveUsableKwh,
                measurementSource: row.measurementSource)
        }
    }

    private func batteryHealthHistoryAllRows() throws -> [BatteryHealthRecord] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.batteryHealth)
        FROM battery_health_history
        WHERE \(BatteryHealthRecord.measurementSourceFilter)
        ORDER BY timestamp DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.batteryHealth)
        }
    }

    private struct BackupAirQuality: Encodable {
        let vin: String
        let timestamp: String
        let aqi: Double?
        let pm25: Double?
        let pm10: Double?
        let filterPercent: Double?
    }

    private func airQualityAll() throws -> [BackupAirQuality] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.airQuality)
        FROM air_quality_history ORDER BY timestamp DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.airQuality).map { row in
                BackupAirQuality(
                    vin: row.vin, timestamp: Format.iso8601String(from: row.timestamp),
                    aqi: row.airQualityIndex, pm25: row.particulateMatter25,
                    pm10: row.particulateMatter10, filterPercent: row.filterRemainingPercent)
            }
        }
    }

    private struct BackupCommandAudit: Encodable {
        let vin: String
        let command: String
        let status: String
        let executedAt: String
        let durationMs: Int?
        let errorMessage: String?
    }

    private func commandAuditsAll() throws -> [BackupCommandAudit] {
        let sql = """
        SELECT \(HistoryRowDecoder.Columns.commandAudit)
        FROM remote_commands_log ORDER BY executed_at DESC;
        """
        return try db.readQuery(sql: sql) { _ in } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.commandAudit).map { row in
                BackupCommandAudit(
                    vin: row.vin, command: row.command, status: row.status,
                    executedAt: Format.iso8601String(from: row.executedAt),
                    durationMs: row.durationMs, errorMessage: row.errorMessage)
            }
        }
    }
}
