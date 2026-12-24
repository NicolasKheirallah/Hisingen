import Foundation
import OSLog
@testable import HisingenSupport

/// High-level vehicle database repository coordinating SQLite tables and schema migrations.
final class VehicleDatabase: @unchecked Sendable {
    static let shared = VehicleDatabase()

    let db: SQLiteDatabase
    struct HistoryToken: Equatable, Sendable {
        let vin: String
        let fleetGeneration: UInt64
        let vehicleGeneration: UInt64
    }
    let pendingBaselines = PendingVehicleWrites<ChargingBaseline>()
    let pendingReceipts = PendingVehicleWrites<StoredCommandReceipts>()
    let vehicleRowWriter = DispatchQueue(label: "com.hisingen.vehicle-row-writer", qos: .utility)
    private let historyBarrier = NSRecursiveLock()
    private let historyAdmission = NSLock()
    private var fleetHistoryGeneration: UInt64 = 0
    private var vehicleHistoryGenerations: [String: UInt64] = [:]
    private var fleetEraseCount = 0
    private var vehicleEraseCounts: [String: Int] = [:]

    private func historyKey(_ vin: String) -> String {
        vin.normalizedVIN
    }

    func historyToken(for vin: String) -> HistoryToken? {
        historyAdmission.lock()
        defer { historyAdmission.unlock() }
        let key = historyKey(vin)
        guard fleetEraseCount == 0, vehicleEraseCounts[key, default: 0] == 0 else { return nil }
        return HistoryToken(vin: key, fleetGeneration: fleetHistoryGeneration,
                            vehicleGeneration: vehicleHistoryGenerations[key, default: 0])
    }

    @discardableResult
    func recordHistory(ifCurrent token: HistoryToken, _ work: () -> Void) -> Bool {
        historyBarrier.lock()
        defer { historyBarrier.unlock() }
        historyAdmission.lock()
        let admitted = fleetEraseCount == 0 && vehicleEraseCounts[token.vin, default: 0] == 0
            && token.fleetGeneration == fleetHistoryGeneration
            && token.vehicleGeneration == vehicleHistoryGenerations[token.vin, default: 0]
        historyAdmission.unlock()
        guard admitted else { return false }
        work()
        return true
    }

    struct HistoryEraseLease {
        let vehicles: VehicleScope
        /// A location erase keeps the baselines and receipts, so writes queued for them still land.
        let coversQueuedRows: Bool
    }

    func beginHistoryErase(scope: LocalDataEraser.Scope) -> HistoryEraseLease? {
        let vehicles: VehicleScope
        var coversQueuedRows = true
        switch scope {
        case .everything(let target), .locations(let target), .session(let target), .detach(let target):
            vehicles = target
        case .samples, .compact: return nil
        }
        if case .locations = scope { coversQueuedRows = false }
        if coversQueuedRows {
            pendingBaselines.beginErase(vehicles)
            pendingReceipts.beginErase(vehicles)
        }
        historyAdmission.lock()
        defer { historyAdmission.unlock() }
        switch vehicles {
        case .all:
            fleetEraseCount += 1
            fleetHistoryGeneration &+= 1
        case .vehicle(let vin):
            let key = historyKey(vin)
            vehicleEraseCounts[key, default: 0] += 1
            vehicleHistoryGenerations[key, default: 0] &+= 1
        }
        return HistoryEraseLease(vehicles: vehicles, coversQueuedRows: coversQueuedRows)
    }

    func endHistoryErase(_ lease: HistoryEraseLease?) {
        guard let lease else { return }
        let vehicles = lease.vehicles
        if lease.coversQueuedRows {
            pendingBaselines.endErase(vehicles)
            pendingReceipts.endErase(vehicles)
        }
        historyAdmission.lock()
        defer { historyAdmission.unlock() }
        switch vehicles {
        case .all: fleetEraseCount -= 1
        case .vehicle(let vin):
            let key = historyKey(vin)
            let remaining = vehicleEraseCounts[key, default: 0] - 1
            if remaining == 0 { vehicleEraseCounts.removeValue(forKey: key) }
            else { vehicleEraseCounts[key] = remaining }
        }
    }

    func eraseWithHistoryBarrier<T>(_ work: () throws -> T) rethrows -> T {
        historyBarrier.lock()
        defer { historyBarrier.unlock() }
        return try work()
    }
    let logger = AppLog.logger("database")
    // JSON coders and date formatters are created per operation rather than shared: this type
    // is `@unchecked Sendable` and its methods run on many threads, and `saveSnapshot` encodes
    // outside the SQLite lock, so a shared `JSONEncoder`/`ISO8601DateFormatter` was an
    // unsynchronised mutable instance (the backup path even reconfigured a shared encoder).
    // Allocation cost is negligible next to the SQLite round trips these sit beside.

    var storageAvailable: Bool { db.isOpen }

    /// The highest `PRAGMA user_version` this build knows how to migrate to. Bump it in
    /// lockstep with a new block in `runMigrations(from:)`.
    static let latestSchemaVersion = 14

    /// A store on disk whose `PRAGMA user_version` is past this build's ceiling. It was written
    /// by a newer Hisingen, so its tables and columns are not what this build's SQL assumes.
    /// The handle is closed instead of read: half-reading a newer store would return rows that
    /// decode into wrong or missing readings, and the file must stay byte-identical for the
    /// next launch of the build that wrote it.
    struct SchemaIncompatibility: Equatable, Sendable {
        let storeVersion: Int
        let supportedVersion: Int

        /// The sentence used by both the log fault and the settings card, so the refusal is
        /// described the same way wherever a reader meets it.
        var message: String {
            L10n.format(
                "A newer version of Hisingen wrote this history database (database schema %d; this build reads up to %d). Your data is untouched. Update Hisingen to read it.",
                storeVersion, supportedVersion)
        }
    }

    /// Non-nil when this launch refused the store because a newer build wrote it. Every
    /// persistence call then fails closed through the closed handle; nothing is deleted.
    private(set) var schemaIncompatibility: SchemaIncompatibility?

    /// The Charging Session ledger owns all domain reads and writes over the
    /// `charging_sessions` and `charging_samples` tables; this repository keeps only their
    /// schema, migrations, and cross-table operations (wipe, prune, backup, counts).
    let charging: ChargingSessionLedger
    /// The planner's own plans and what became of them.
    let chargingPlans: ChargingPlanLedger
    /// Dated electricity terms, imported receipts and imported bill lines.
    let costs: CostAccountingLedger

    /// The Vehicle History ledger owns all domain reads, writes, and CSV exports over the
    /// remaining history tables (battery health, air quality, telemetry, trips, audits,
    /// connectivity, cabin climate, fuel, activities).
    let history: VehicleHistoryLedger
    let snapshots: VehicleSnapshotLedger
    let baselines: ChargingBaselineLedger
    let images: VehicleImageLedger
    let commandReceipts: CommandReceiptStore
    let providerBackoffs: ProviderBackoffLedger
    /// The reader's own themes. Settings, not history: never wiped or pruned with vehicle data.
    let customThemes: CustomThemeLedger

    /// SQLite persistence for the Charging Planner's fetched spot-price series. Market
    /// data, not user history: excluded from wipes, prunes, and backups because a fresh
    /// fetch replaces it wholesale.
    let electricityPrices: ElectricityPriceStore

    /// Whether the database file already existed when this process opened it. Gates the
    /// one-shot pre-migration backup and the corruption quarantine – neither is meaningful
    /// for a database this launch just created.
    let databaseFilePreexisted: Bool

    init(database: SQLiteDatabase? = nil) {
        var handle: SQLiteDatabase
        var filePreexisted = false
        if let database {
            handle = database
        } else {
            (handle, filePreexisted) = Self.openDatabase(logger: logger)
        }

        // Refuse a newer build's store before a single ledger reads it. This has to happen
        // here rather than after `createTables()`: the baseline DDL and the migrator both
        // assume they are looking at a schema at or below `latestSchemaVersion`.
        var incompatibility: SchemaIncompatibility?
        if let storedVersion = Self.storedSchemaVersion(in: handle),
           storedVersion > Self.latestSchemaVersion {
            let refusal = SchemaIncompatibility(
                storeVersion: storedVersion, supportedVersion: Self.latestSchemaVersion)
            logger.fault("Refusing a database from a newer build: \(refusal.message, privacy: .public)")
            handle.close()
            handle = .unavailable(path: handle.path)
            incompatibility = refusal
        }

        self.db = handle
        self.databaseFilePreexisted = filePreexisted
        self.schemaIncompatibility = incompatibility
        let chargingLedger = ChargingSessionLedger(sql: handle)
        self.charging = chargingLedger
        self.chargingPlans = ChargingPlanLedger(sql: handle)
        self.costs = CostAccountingLedger(sql: handle)
        self.history = VehicleHistoryLedger(sql: handle, charging: chargingLedger)
        self.electricityPrices = ElectricityPriceStore(sql: handle)
        self.snapshots = VehicleSnapshotLedger(sql: handle)
        self.baselines = ChargingBaselineLedger(sql: handle)
        self.images = VehicleImageLedger(sql: handle)
        self.commandReceipts = CommandReceiptStore(sql: handle)
        self.providerBackoffs = ProviderBackoffLedger(sql: handle)
        self.customThemes = CustomThemeLedger(sql: handle)
        if incompatibility == nil {
            createTables()
        }
    }

    /// `PRAGMA user_version` read before a handle is adopted. `nil` means the handle cannot be
    /// read at all (closed or unavailable), which is not a downgrade.
    static func storedSchemaVersion(in database: SQLiteDatabase) -> Int? {
        guard database.isOpen else { return nil }
        return try? database.query(sql: "PRAGMA user_version;") { _ in } process: { statement in
            try statement.stepOrThrow() ? Int(statement.columnInt64(at: 0) ?? 0) : 0
        }
    }

    /// Opens the default database location, creating the directory if needed. Returns the
    /// handle and whether the database file already existed when this process opened it
    /// (gates the one-shot pre-migration backup and the corruption quarantine – neither is
    /// meaningful for a database this launch just created).
    private static func openDatabase(logger: Logger) -> (SQLiteDatabase, Bool) {
        guard let baseDirectory = FileManager.default
            .urls(for: .applicationSupportDirectory, in: .userDomainMask).first else {
            // No writable Application Support means no durable storage. Use a closed handle –
            // every write degrades and is logged – rather than a temporary directory macOS
            // purges, which previously made "my history vanished" indistinguishable from an
            // OS housekeeping sweep.
            logger.fault("Application Support is unavailable; persistent storage is disabled for this launch")
            return (.unavailable(path: ":unavailable:"), false)
        }

        let appSupport = baseDirectory.appendingPathComponent("Hisingen", isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: appSupport, withIntermediateDirectories: true)
        } catch {
            logger.error("Could not create database directory: \(error, privacy: .public)")
        }
        let dbURL = appSupport.appendingPathComponent("hisingen.sqlite3")
        let filePreexisted = FileManager.default.fileExists(atPath: dbURL.path)
        let checksNow = Self.checksIntegrityBeforeOpening(dbURL)
        let handle = Self.openQuarantiningCorruption(
            at: dbURL, preexisting: filePreexisted, checksIntegrity: checksNow, logger: logger)
        if !checksNow {
            Task.detached(priority: .utility) { Self.checkIntegrityAfterOpening(dbURL) }
        }
        Self.applyRestrictivePermissions(at: dbURL)
        return (handle, filePreexisted)
    }

    private static func applyRestrictivePermissions(at dbURL: URL) {
        let fileManager = FileManager.default
        for suffix in ["", "-wal", "-shm"] {
            let path = dbURL.path + suffix
            guard fileManager.fileExists(atPath: path) else { continue }
            try? fileManager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: path)
        }
    }

    /// Opens the database, and if a pre-existing file is damaged, moves it (with its
    /// `-wal`/`-shm` siblings) aside to `hisingen.sqlite3.corrupt-<timestamp>` and starts from a
    /// clean file. Damage means either a failed `PRAGMA quick_check` on a file that still opens,
    /// or a file that cannot be opened as a database at all (garbage, a truncated header).
    /// The data stays recoverable by hand instead of the schema layer silently recreating an
    /// empty database over it. Failures that may clear up on their own (a lock, a read-only
    /// volume) leave the file alone and return an unavailable handle.
    ///
    /// Internal so `VehicleDatabaseOpenGuardTests` can drive this exact path against a
    /// temporary file; it never runs against the real store from a test.
    static func openQuarantiningCorruption(
        at dbURL: URL, preexisting: Bool, checksIntegrity: Bool = true, logger: Logger
    ) -> SQLiteDatabase {
        var openFailure: Error?
        func openHandle() -> SQLiteDatabase? {
            do { return try SQLiteDatabase(path: dbURL.path) }
            catch {
                openFailure = error
                logger.fault("Could not open database at \(dbURL.path, privacy: .private): \(error, privacy: .public)")
                return nil
            }
        }
        if let handle = openHandle() {
            guard preexisting, checksIntegrity, !handle.passesQuickCheck() else { return handle }
            logger.fault("Database failed PRAGMA quick_check; quarantining \(dbURL.lastPathComponent, privacy: .public) and starting fresh")
            handle.close()
        } else {
            guard preexisting, let openFailure,
                  Self.isDamagedStoreFailure(openFailure) else {
                return .unavailable(path: dbURL.path)
            }
            logger.fault("Database is not a readable SQLite file; quarantining \(dbURL.lastPathComponent, privacy: .public) and starting fresh")
        }
        let baseStamp = Format.iso8601.string(from: Date()).replacingOccurrences(of: ":", with: "-")
        let uniqueSuffix: String = {
            let ms = Int(Date().timeIntervalSince1970 * 1000) % 1000
            return String(format: "%03d-%08X", ms, UInt32.random(in: 0...UInt32.max))
        }()
        let stamp = "\(baseStamp)-\(uniqueSuffix)"
        let fileManager = FileManager.default
        for suffix in ["", "-wal", "-shm"] {
            let source = URL(fileURLWithPath: dbURL.path + suffix)
            guard fileManager.fileExists(atPath: source.path) else { continue }
            var destination = URL(fileURLWithPath: dbURL.path + ".corrupt-\(stamp)" + suffix)
            if fileManager.fileExists(atPath: destination.path) {
                let fallback = URL(fileURLWithPath: dbURL.path + ".corrupt-\(stamp)-\(UUID().uuidString.prefix(8))" + suffix)
                destination = fallback
            }
            do {
                try fileManager.moveItem(at: source, to: destination)
                try? fileManager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: destination.path)
            } catch {
                logger.error("Could not quarantine \(source.lastPathComponent, privacy: .public): \(error, privacy: .public)")
            }
        }
        return openHandle() ?? .unavailable(path: dbURL.path)
    }

    /// `PRAGMA quick_check` reads the whole file, and the database opens on the main thread during
    /// launch. Up to this size the check costs well under a tenth of a second.
    private static let launchIntegrityCheckLimit = 128 * 1_024 * 1_024
    private static let failedIntegrityCheckKey = "history_database_failed_integrity_check"

    /// A larger file is checked after launch instead, unless the last such check found damage. Then
    /// it is checked here, where a damaged file can still be moved aside before anything reads it.
    static func checksIntegrityBeforeOpening(
        _ dbURL: URL, limit: Int = launchIntegrityCheckLimit, defaults: UserDefaults = .standard
    ) -> Bool {
        let size = (try? FileManager.default.attributesOfItem(atPath: dbURL.path)[.size] as? Int) ?? 0
        guard size > limit else { return true }
        let failedBefore = defaults.bool(forKey: failedIntegrityCheckKey)
        defaults.removeObject(forKey: failedIntegrityCheckKey)
        return failedBefore
    }

    /// Runs on a connection of its own, so it holds neither the writer lock nor the read lock.
    static func checkIntegrityAfterOpening(_ dbURL: URL, defaults: UserDefaults = .standard) {
        guard let handle = try? SQLiteDatabase(path: dbURL.path) else { return }
        defer { handle.close() }
        guard !handle.passesQuickCheck() else { return }
        defaults.set(true, forKey: failedIntegrityCheckKey)
        AppLog.logger("database").fault("Database failed its integrity check; the next launch checks it before opening")
    }

    /// Whether an open failure says the bytes on disk are not a readable SQLite database, as
    /// opposed to a condition that can clear (a lock, a read-only volume, no disk space).
    private static func isDamagedStoreFailure(_ error: any Error) -> Bool {
        let message = (error as NSError).localizedDescription.lowercased()
        return message.contains("not a database") || message.contains("malformed")
            || message.contains("corrupt") || message.contains("disk image")
    }

    /// Convenience for in-memory database instance for testing.
    static func inMemory() -> VehicleDatabase {
        do {
            return VehicleDatabase(database: try SQLiteDatabase.inMemory())
        } catch {
            assertionFailure("In-memory database initialization failed: \(error)")
            return VehicleDatabase(database: .unavailable(path: ":memory:"))
        }
    }

    /// Baseline DDL for a fresh install, kept as one literal so `createTables` stays
    /// reviewable orchestration. `VehicleDatabaseSchemaParityTests` pins the schema a
    /// fresh install gets against the schema a migrated install gets, so this literal
    /// and the migration blocks cannot drift apart silently.
    private static let baselineSchema = """
    CREATE TABLE IF NOT EXISTS vehicle_snapshots (
        vin TEXT PRIMARY KEY NOT NULL,
        brand TEXT NOT NULL,
        model_name TEXT,
        fetched_at REAL NOT NULL,
        vehicle_reported_at REAL,
        is_cached_snapshot INTEGER NOT NULL DEFAULT 1,
        payload BLOB NOT NULL
    );

    -- One row per vehicle, like snapshots: the plist these used to live in rewrote every
    -- vehicle's entry on every save, and no erase regime could see them.
    CREATE TABLE IF NOT EXISTS charging_baselines (
        vin TEXT PRIMARY KEY NOT NULL,
        sampled_at REAL,
        vehicle_reported_at REAL,
        payload BLOB NOT NULL
    );

    CREATE TABLE IF NOT EXISTS provider_backoff (
        subject TEXT PRIMARY KEY NOT NULL,
        vin TEXT,
        blocked_until REAL NOT NULL,
        reason TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_provider_backoff_vin ON provider_backoff(vin);
    CREATE TABLE IF NOT EXISTS command_receipts (
        vin TEXT PRIMARY KEY NOT NULL,
        payload BLOB NOT NULL
    );

    CREATE TABLE IF NOT EXISTS charging_sessions (
        id TEXT PRIMARY KEY NOT NULL,
        vin TEXT NOT NULL,
        started_at REAL NOT NULL,
        ended_at REAL,
        start_soc REAL NOT NULL,
        end_soc REAL,
        energy_delivered_kwh REAL DEFAULT 0.0,
        peak_power_kw REAL DEFAULT 0.0,
        average_power_kw REAL DEFAULT 0.0,
        location_name TEXT,
        charging_place TEXT NOT NULL DEFAULT 'home',
        created_at REAL NOT NULL,
        lifecycle_state TEXT NOT NULL DEFAULT 'active',
        completion_reason TEXT,
        energy_source TEXT NOT NULL DEFAULT 'soc_capacity_estimate',
        confidence TEXT NOT NULL DEFAULT 'low',
        sample_coverage REAL,
        usable_capacity_kwh REAL,
        tariff_price_per_kwh REAL,
        night_tariff_enabled INTEGER NOT NULL DEFAULT 0,
        night_tariff_price_per_kwh REAL,
        night_tariff_start_hour INTEGER,
        night_tariff_end_hour INTEGER,
        currency_symbol TEXT,
        target_soc REAL,
        last_observed_at REAL,
        summary_version INTEGER NOT NULL DEFAULT 2,
        pending_stop_count INTEGER NOT NULL DEFAULT 0,
        estimated_cost REAL,
        cost_manually_edited INTEGER NOT NULL DEFAULT 0,
        currency_code TEXT,
        contract_cost REAL,
        contract_currency TEXT,
        immediate_spot_cost REAL
    );
    CREATE INDEX IF NOT EXISTS idx_charging_sessions_vin ON charging_sessions(vin, started_at DESC);

    CREATE TABLE IF NOT EXISTS charging_samples (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        session_id TEXT NOT NULL,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        soc REAL NOT NULL,
        power_kw REAL,
        voltage_volts REAL,
        current_amps REAL,
        charging_type TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_charging_samples_session ON charging_samples(session_id, timestamp ASC);

    CREATE TABLE IF NOT EXISTS battery_health_history (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        odometer_km REAL NOT NULL,
        state_of_health_pct REAL NOT NULL,
        degradation_pct REAL NOT NULL,
        effective_usable_kwh REAL NOT NULL,
        measurement_source TEXT NOT NULL DEFAULT 'legacy'
    );
    CREATE INDEX IF NOT EXISTS idx_battery_health_vin ON battery_health_history(vin, timestamp DESC);

    CREATE TABLE IF NOT EXISTS telemetry_logs (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        odometer_km REAL,
        trip_manual_km REAL,
        trip_auto_km REAL,
        avg_consumption REAL,
        avg_consumption_unit TEXT,
        ambient_temp_c REAL,
        latitude REAL,
        longitude REAL
    );
    CREATE INDEX IF NOT EXISTS idx_telemetry_vin ON telemetry_logs(vin, timestamp DESC);

    CREATE TABLE IF NOT EXISTS trip_tags (
        trip_id TEXT NOT NULL,
        vin TEXT NOT NULL,
        purpose TEXT NOT NULL,
        updated_at REAL NOT NULL,
        PRIMARY KEY (trip_id, vin)
    );
    CREATE INDEX IF NOT EXISTS idx_trip_tags_vin ON trip_tags(vin, updated_at DESC);

    -- Trips the reader typed in or imported, and the places and notes they put on any trip.
    -- Additive tables, so an existing install picks them up without a schema-version migration.
    CREATE TABLE IF NOT EXISTS logged_trips (
        id TEXT NOT NULL,
        vin TEXT NOT NULL,
        started_at REAL NOT NULL,
        ended_at REAL NOT NULL,
        distance_km REAL NOT NULL,
        start_odometer_km REAL,
        end_odometer_km REAL,
        average_consumption REAL,
        start_latitude REAL,
        start_longitude REAL,
        end_latitude REAL,
        end_longitude REAL,
        source TEXT NOT NULL,
        PRIMARY KEY (id, vin)
    );
    CREATE INDEX IF NOT EXISTS idx_logged_trips_vin ON logged_trips(vin, ended_at DESC);

    CREATE TABLE IF NOT EXISTS trip_details (
        trip_id TEXT NOT NULL,
        vin TEXT NOT NULL,
        start_place TEXT NOT NULL,
        end_place TEXT NOT NULL,
        note TEXT NOT NULL,
        updated_at REAL NOT NULL,
        PRIMARY KEY (trip_id, vin)
    );

    -- The reader's splits and joins of inferred trips, the mileage findings they accepted, and
    -- which imported file each trip came from. Additive tables, like the two above.
    CREATE TABLE IF NOT EXISTS named_places (
        id TEXT PRIMARY KEY NOT NULL,
        name TEXT NOT NULL,
        latitude REAL NOT NULL,
        longitude REAL NOT NULL,
        radius_m REAL NOT NULL
    );

    CREATE TABLE IF NOT EXISTS trip_corrections (
        id TEXT NOT NULL,
        vin TEXT NOT NULL,
        kind TEXT NOT NULL,
        from_at REAL NOT NULL,
        to_at REAL NOT NULL,
        created_at REAL NOT NULL,
        PRIMARY KEY (id, vin)
    );

    CREATE TABLE IF NOT EXISTS trip_log_exceptions (
        issue_id TEXT NOT NULL,
        vin TEXT NOT NULL,
        created_at REAL NOT NULL,
        PRIMARY KEY (issue_id, vin)
    );

    CREATE TABLE IF NOT EXISTS trip_import_batches (
        trip_id TEXT NOT NULL,
        vin TEXT NOT NULL,
        batch_id TEXT NOT NULL,
        file_name TEXT NOT NULL,
        imported_at REAL NOT NULL,
        PRIMARY KEY (trip_id, vin)
    );

    CREATE TABLE IF NOT EXISTS remote_commands_log (
        id TEXT PRIMARY KEY NOT NULL,
        vin TEXT NOT NULL,
        command_name TEXT NOT NULL,
        status TEXT NOT NULL,
        executed_at REAL NOT NULL,
        duration_ms INTEGER,
        error_message TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_remote_commands_vin ON remote_commands_log(vin, executed_at DESC);

    CREATE TABLE IF NOT EXISTS connectivity_history (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        network_type TEXT,
        signal_bars INTEGER,
        wake_reason TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_connectivity_vin ON connectivity_history(vin, timestamp DESC);

    CREATE TABLE IF NOT EXISTS vehicle_metric_log (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        metric TEXT NOT NULL,
        value REAL,
        text TEXT,
        ref TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_metric_log ON vehicle_metric_log(vin, metric, timestamp DESC);

    CREATE TABLE IF NOT EXISTS cabin_climate_history (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        interior_c REAL,
        requested_c REAL
    );
    CREATE INDEX IF NOT EXISTS idx_cabin_climate_vin ON cabin_climate_history(vin, timestamp DESC);

    CREATE TABLE IF NOT EXISTS fuel_entries (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        date REAL NOT NULL,
        liters REAL NOT NULL,
        price_per_liter REAL NOT NULL,
        odometer_km REAL,
        currency_code TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_fuel_vin ON fuel_entries(vin, date DESC);

    -- The reader's own maintenance log. Nothing here comes from a provider: a service visit is
    -- something they know and the car never reports. Additive table, so an existing install
    -- picks it up on the next launch without a schema-version migration.
    CREATE TABLE IF NOT EXISTS maintenance_entries (
        id TEXT PRIMARY KEY NOT NULL,
        vin TEXT NOT NULL,
        date REAL NOT NULL,
        odometer_km INTEGER,
        kind TEXT NOT NULL,
        title TEXT NOT NULL,
        notes TEXT,
        cost REAL,
        currency_code TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_maintenance_vin ON maintenance_entries(vin, date DESC);

    -- The ownership assumption depreciation is derived from. One row per vehicle, entered by
    -- the reader; there is deliberately no market value column, because Hisingen does not
    -- estimate one.
    CREATE TABLE IF NOT EXISTS vehicle_ownership (
        vin TEXT PRIMARY KEY NOT NULL,
        purchase_price REAL NOT NULL,
        purchase_date REAL NOT NULL,
        annual_decline_percent REAL NOT NULL,
        currency_code TEXT
    );

    CREATE TABLE IF NOT EXISTS vehicle_due_dates (
        vin TEXT NOT NULL,
        kind TEXT NOT NULL,
        due_date REAL NOT NULL,
        PRIMARY KEY (vin, kind)
    );

    CREATE TABLE IF NOT EXISTS ownership_records (
        vin TEXT NOT NULL,
        kind TEXT NOT NULL,
        id TEXT NOT NULL,
        payload BLOB NOT NULL,
        updated_at REAL NOT NULL,
        PRIMARY KEY (vin, kind, id)
    );

    CREATE TABLE IF NOT EXISTS trip_extras (
        vin TEXT NOT NULL,
        trip_id TEXT NOT NULL,
        kind TEXT NOT NULL,
        trip_date REAL NOT NULL,
        amount REAL NOT NULL,
        currency_code TEXT NOT NULL,
        PRIMARY KEY (vin, trip_id, kind)
    );

    CREATE TABLE IF NOT EXISTS monthly_vehicle_rollups (
        vin TEXT NOT NULL,
        month TEXT NOT NULL,
        payload BLOB NOT NULL,
        PRIMARY KEY (vin, month)
    );
    CREATE TABLE IF NOT EXISTS monthly_odometer_anchors (
        vin TEXT NOT NULL PRIMARY KEY,
        archived_before REAL NOT NULL,
        odometer_km REAL NOT NULL
    );

    CREATE TABLE IF NOT EXISTS charging_plan_records (
        id TEXT PRIMARY KEY NOT NULL,
        vin TEXT NOT NULL,
        created_at REAL NOT NULL,
        state TEXT NOT NULL,
        payload BLOB NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_charging_plan_records_vin ON charging_plan_records(vin, created_at DESC);

    -- Money the reader adds to the recorded sessions: dated electricity terms, imported public
    -- receipts and imported bill lines. None of it rewrites a recorded figure.
    CREATE TABLE IF NOT EXISTS electricity_contracts (
        id TEXT PRIMARY KEY NOT NULL,
        effective_from REAL NOT NULL,
        payload BLOB NOT NULL
    );
    CREATE TABLE IF NOT EXISTS cost_import_batches (
        id TEXT PRIMARY KEY NOT NULL,
        kind TEXT NOT NULL,
        file_name TEXT NOT NULL,
        imported_at REAL NOT NULL
    );
    CREATE TABLE IF NOT EXISTS charging_receipts (
        id TEXT PRIMARY KEY NOT NULL,
        batch_id TEXT NOT NULL,
        vin TEXT NOT NULL,
        session_id TEXT NOT NULL,
        created_session INTEGER NOT NULL DEFAULT 0,
        fingerprint TEXT NOT NULL,
        amount REAL NOT NULL,
        currency TEXT NOT NULL,
        energy_kwh REAL
    );
    CREATE INDEX IF NOT EXISTS idx_charging_receipts_session ON charging_receipts(session_id);
    CREATE TABLE IF NOT EXISTS session_attachments (
        id TEXT PRIMARY KEY NOT NULL,
        vin TEXT NOT NULL,
        session_id TEXT NOT NULL,
        file_name TEXT NOT NULL,
        added_at REAL NOT NULL,
        data BLOB NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_session_attachments_session ON session_attachments(session_id);
    CREATE TABLE IF NOT EXISTS bill_lines (
        id TEXT PRIMARY KEY NOT NULL,
        batch_id TEXT NOT NULL,
        fingerprint TEXT NOT NULL,
        started_at REAL NOT NULL,
        ended_at REAL,
        energy_kwh REAL,
        amount REAL NOT NULL,
        currency TEXT NOT NULL,
        category TEXT NOT NULL,
        description TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_bill_lines_batch ON bill_lines(batch_id);

    CREATE TABLE IF NOT EXISTS air_quality_history (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        air_quality_index REAL,
        particulate_matter_25 REAL,
        particulate_matter_10 REAL,
        filter_remaining_percent REAL
    );
    CREATE INDEX IF NOT EXISTS idx_air_quality_vin ON air_quality_history(vin, timestamp DESC);

    CREATE TABLE IF NOT EXISTS tyre_pressure_history (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        timestamp REAL NOT NULL,
        position TEXT NOT NULL,
        kilopascals REAL NOT NULL,
        reference_kpa REAL
    );
    CREATE INDEX IF NOT EXISTS idx_tyre_pressure_vin ON tyre_pressure_history(vin, position, timestamp DESC);
    -- The Log reads every position by date. This statement runs on each launch, so existing
    -- databases get the index without a schema version of its own.
    CREATE INDEX IF NOT EXISTS idx_tyre_pressure_vin_time ON tyre_pressure_history(vin, timestamp DESC);

    -- One row per warning episode: opened when the warning first appears in a report, closed
    -- when a report that covers the warning no longer shows it. `cleared_at` NULL means open.
    CREATE TABLE IF NOT EXISTS vehicle_warning_events (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        vin TEXT NOT NULL,
        warning TEXT NOT NULL,
        first_seen REAL NOT NULL,
        cleared_at REAL
    );
    CREATE INDEX IF NOT EXISTS idx_warning_events_vin ON vehicle_warning_events(vin, first_seen DESC);
    CREATE INDEX IF NOT EXISTS idx_warning_events_open ON vehicle_warning_events(vin, warning) WHERE cleared_at IS NULL;

    CREATE TABLE IF NOT EXISTS vehicle_images (
        vin TEXT NOT NULL,
        angle INTEGER NOT NULL,
        image_data BLOB NOT NULL,
        thumbnail_data BLOB,
        pixel_budget INTEGER,
        updated_at REAL NOT NULL,
        PRIMARY KEY (vin, angle)
    );
    CREATE INDEX IF NOT EXISTS idx_vehicle_images_vin ON vehicle_images(vin);

    CREATE TABLE IF NOT EXISTS electricity_prices (
        zone TEXT NOT NULL,
        start_at REAL NOT NULL,
        end_at REAL NOT NULL,
        sek_per_kwh REAL NOT NULL,
        PRIMARY KEY (zone, start_at)
    );
    CREATE INDEX IF NOT EXISTS idx_electricity_prices_zone ON electricity_prices(zone, start_at ASC);

    -- One row per zone: when that zone's series was last fetched from the API.
    CREATE TABLE IF NOT EXISTS electricity_price_fetches (
        zone TEXT PRIMARY KEY NOT NULL,
        fetched_at REAL NOT NULL
    );
    """

    private func createTables() {
        do {
            try db.execute(sql: Self.baselineSchema)
            let currentVersion = schemaVersion()
            if !backupBeforeMigration(from: currentVersion) {
                // Migrations still run: the charging ledger inserts and reads the newer columns,
                // so skipping them would stop session recording. A bad data rewrite then has no
                // recovery copy until a later launch's backup succeeds.
                logger.fault("Running schema migrations from v\(currentVersion) without a pre-migration backup")
            }
            runMigrations(from: currentVersion)
            pruneMigrationBackups()
        } catch {
            // .fault: without a schema every persistence path degrades silently.
            logger.fault("Could not initialize database schema: \(error, privacy: .public)")
        }
    }
}
