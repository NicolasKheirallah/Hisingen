using Hisingen.Domain.Trips;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Storage;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Trips;

public sealed partial class TripHistoryStore
{
    private const int ApplicationId = 0x48535448;
    private const int SchemaVersion = 2;
    private const int TripReadPageSize = 2_000;
    private const int MaximumTripsPerRead = 10_000;
    private const int MaximumCachedTripReads = 16;
    private const string ScopeFilter = "provider = $provider AND account_id = $account AND vin = $vin";
    private const string NewestFirst = " ORDER BY recorded_ticks DESC, id DESC LIMIT $limit";
    private const string ReadingColumns =
        "id, recorded_ticks, odometer_km, auto_km, manual_km, consumption, ambient_c, latitude, longitude";
    private static readonly TimeSpan Heartbeat = TimeSpan.FromHours(24);
    private readonly string connectionString;
    private readonly object tripReadCacheGate = new();
    private readonly Dictionary<TripReadCacheKey, TripReadCacheEntry> tripReadCache = [];
    private readonly Queue<TripReadCacheKey> tripReadCacheOrder = new();
    private long tripReadCacheVersion;
    private int segmentedTripReadCount;

    public TripHistoryStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        DatabasePath = Path.GetFullPath(filePath);
        GuardResult = DatabaseGuard.PrepareForOpen(DatabasePath, SchemaVersion, "trip history");
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(filePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 5,
            Pooling = false
        };

        using var connection = OpenConnection(options.ToString());
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "PRAGMA application_id";
            var applicationId = (long)command.ExecuteScalar()!;
            command.CommandText = "PRAGMA user_version";
            var version = (long)command.ExecuteScalar()!;
            if (applicationId == 0 && version == 0)
            {
                command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
                if ((long)command.ExecuteScalar()! != 0)
                {
                    throw new InvalidDataException("The file already contains a different database.");
                }

                command.CommandText = FormattableString.Invariant($"""
                    CREATE TABLE trip_samples (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        provider TEXT NOT NULL,
                        account_id TEXT NOT NULL,
                        vin TEXT NOT NULL,
                        recorded_ticks INTEGER NOT NULL,
                        odometer_km REAL,
                        auto_km REAL,
                        manual_km REAL,
                        consumption REAL,
                        ambient_c REAL,
                        latitude REAL,
                        longitude REAL
                    ) STRICT;
                    CREATE INDEX trip_samples_by_scope
                        ON trip_samples (provider, account_id, vin, recorded_ticks DESC, id DESC);
                    PRAGMA application_id = {ApplicationId};
                    """);
                command.ExecuteNonQuery();
            }
            else if (applicationId != ApplicationId || version is < 1 or > SchemaVersion)
            {
                throw new InvalidDataException("This trip history database has an unsupported format or version.");
            }

            if (version < 2)
            {
                command.CommandText = """
                    CREATE TABLE trip_privacy (
                        provider TEXT NOT NULL,
                        account_id TEXT NOT NULL,
                        vin TEXT NOT NULL,
                        revision TEXT NOT NULL,
                        persist_location INTEGER NOT NULL CHECK (persist_location IN (0, 1)),
                        pending_erase INTEGER NOT NULL CHECK (pending_erase IN (0, 1, 2)),
                        PRIMARY KEY (provider, account_id, vin)
                    ) STRICT;
                    INSERT INTO trip_privacy
                        (provider, account_id, vin, revision, persist_location, pending_erase)
                    SELECT provider, account_id, vin, lower(hex(randomblob(16))), 0, 1
                    FROM trip_samples WHERE latitude IS NOT NULL OR longitude IS NOT NULL
                    GROUP BY provider, account_id, vin;
                    PRAGMA user_version = 2;
                    """;
                command.ExecuteNonQuery();
            }

            // DB-side per-scope write revision for the trip-read fingerprint. Triggers bump it
            // inside the writing transaction, so inserts (Record, any store instance on this
            // file), the locations scrub's in-place latitude/longitude rewrite and deletes
            // (prune, erases) all move it; privacy transitions move the trip_privacy components
            // read beside it. Additive and idempotent: older builds opening this file simply
            // keep firing the triggers, and rows seeded before they existed start at 0 because
            // the in-memory read cache starts empty at every process start.
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS trip_write_revision (
                    provider TEXT NOT NULL,
                    account_id TEXT NOT NULL,
                    vin TEXT NOT NULL,
                    revision INTEGER NOT NULL,
                    PRIMARY KEY (provider, account_id, vin)
                ) STRICT;
                CREATE TRIGGER IF NOT EXISTS trip_samples_after_insert
                AFTER INSERT ON trip_samples BEGIN
                    INSERT INTO trip_write_revision (provider, account_id, vin, revision)
                    VALUES (NEW.provider, NEW.account_id, NEW.vin, 1)
                    ON CONFLICT (provider, account_id, vin)
                    DO UPDATE SET revision = revision + 1;
                END;
                CREATE TRIGGER IF NOT EXISTS trip_samples_after_update
                AFTER UPDATE ON trip_samples BEGIN
                    INSERT INTO trip_write_revision (provider, account_id, vin, revision)
                    VALUES (OLD.provider, OLD.account_id, OLD.vin, 1)
                    ON CONFLICT (provider, account_id, vin)
                    DO UPDATE SET revision = revision + 1;
                    INSERT INTO trip_write_revision (provider, account_id, vin, revision)
                    VALUES (NEW.provider, NEW.account_id, NEW.vin, 1)
                    ON CONFLICT (provider, account_id, vin)
                    DO UPDATE SET revision = revision + 1;
                END;
                CREATE TRIGGER IF NOT EXISTS trip_samples_after_delete
                AFTER DELETE ON trip_samples BEGIN
                    INSERT INTO trip_write_revision (provider, account_id, vin, revision)
                    VALUES (OLD.provider, OLD.account_id, OLD.vin, 1)
                    ON CONFLICT (provider, account_id, vin)
                    DO UPDATE SET revision = revision + 1;
                END;
                """;
            command.ExecuteNonQuery();

            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The trip history database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The trip history database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
    }

    public DatabaseGuardResult GuardResult { get; }

    public string DatabasePath { get; }

    /// <summary>Full sample scans segmented so far (diagnostic seam); cache hits do not increment it.</summary>
    internal int SegmentedTripReadCount => Volatile.Read(ref segmentedTripReadCount);

    public bool Record(Refresh refresh, TripSample sample)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(sample);
        if (!ReferenceEquals(refresh.Store, this))
        {
            return false;
        }

        var odometer = Finite(sample.OdometerKm);
        var automatic = Finite(sample.TripAutomaticKm);
        var manual = Finite(sample.TripManualKm);
        if (odometer is null && automatic is null && manual is null)
        {
            return false;
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, refresh.Scope);
        var privacy = ReadPrivacy(command);
        if (privacy.Revision != refresh.Revision || privacy.Pending != EraseKind.None)
        {
            return false;
        }

        command.CommandText = $"SELECT {ReadingColumns} FROM trip_samples WHERE {ScopeFilter}{NewestFirst}";
        command.Parameters.AddWithValue("$limit", 2);
        var checkDuplicate = false;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                var latest = ReadSample(reader);
                checkDuplicate = sample.Timestamp <= latest.Timestamp;
                var unchanged = latest.OdometerKm == odometer && latest.TripAutomaticKm == automatic
                    && latest.TripManualKm == manual;
                if (unchanged && sample.Timestamp - latest.Timestamp < Heartbeat)
                {
                    var followsMovement = reader.Read() && CountersDiffer(latest, ReadSample(reader));
                    if (sample.Timestamp == latest.Timestamp || !followsMovement)
                    {
                        return false;
                    }
                }
            }
        }

        command.Parameters.RemoveAt("$limit");
        command.Parameters.AddWithValue("$timestamp", sample.Timestamp.UtcTicks);
        BindNumber(command, "$odometer", odometer);
        BindNumber(command, "$automatic", automatic);
        BindNumber(command, "$manual", manual);
        if (checkDuplicate)
        {
            command.CommandText = $"""
                SELECT 1 FROM trip_samples
                WHERE {ScopeFilter} AND recorded_ticks = $timestamp
                    AND odometer_km IS $odometer AND auto_km IS $automatic AND manual_km IS $manual
                LIMIT 1
                """;
            if (command.ExecuteScalar() is not null)
            {
                return false;
            }
        }

        var keepLocation = privacy.PersistLocation && sample.Latitude is >= -90 and <= 90
            && sample.Longitude is >= -180 and <= 180;
        command.CommandText = """
            INSERT INTO trip_samples
                (provider, account_id, vin, recorded_ticks, odometer_km, auto_km, manual_km,
                 consumption, ambient_c, latitude, longitude)
            VALUES ($provider, $account, $vin, $timestamp, $odometer, $automatic, $manual,
                    $consumption, $ambient, $latitude, $longitude)
            """;
        BindNumber(command, "$consumption", Finite(sample.AverageConsumption));
        BindNumber(command, "$ambient", Finite(sample.AmbientTemperatureCelsius));
        BindNumber(command, "$latitude", keepLocation ? sample.Latitude : null);
        BindNumber(command, "$longitude", keepLocation ? sample.Longitude : null);
        command.ExecuteNonQuery();
        transaction.Commit();
        InvalidateTripReadCache();
        return true;
    }

    public IReadOnlyList<DetectedTrip> ReadTrips(TripHistoryScope scope, int limit = 100, DateTimeOffset? since = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if (limit == 0)
        {
            return [];
        }

        var requestedLimit = Math.Min(limit, MaximumTripsPerRead);
        // includeReconciledGaps is pinned to true by this method, so it is part of the key
        // with that constant value rather than a caller-supplied dimension.
        var cacheKey = new TripReadCacheKey(scope.Provider, scope.AccountId, scope.Vin,
            since?.UtcTicks ?? long.MinValue, requestedLimit, IncludeReconciledGaps: true);
        long cacheVersion;
        lock (tripReadCacheGate)
        {
            cacheVersion = tripReadCacheVersion;
        }

        using var connection = OpenConnection(connectionString);
        // One read snapshot covers both the cache fingerprint and the page scan, so a
        // concurrent writer cannot leave cached trips describing a torn mixture of pages.
        using var transaction = connection.BeginTransaction(deferred: true);
        var fingerprint = ReadTripFingerprint(connection, transaction, scope);
        lock (tripReadCacheGate)
        {
            if (tripReadCache.TryGetValue(cacheKey, out var cached)
                && cached.Version == cacheVersion
                && cached.Fingerprint.Equals(fingerprint))
            {
                return (DetectedTrip[])cached.Trips.Clone();
            }
        }

        var readings = new List<TripReading>(Math.Min(requestedLimit * 32, 32_768));
        (long Ticks, long Id)? cursor = null;
        while (true)
        {
            var page = ReadTripPage(connection, transaction, scope, since, cursor);
            if (page.Count == 0)
            {
                break;
            }

            readings.AddRange(page);
            var last = page[^1];
            cursor = (last.Timestamp.UtcTicks, last.Id);
            if (page.Count < TripReadPageSize)
            {
                break;
            }
        }

        Interlocked.Increment(ref segmentedTripReadCount);
        // A fingerprint miss always pays a full re-segmentation. An incremental checkpoint
        // (cached prefix + tail window) is deliberately not used: the segmenter's chosen
        // distance source carries across segment boundaries, Record admits backdated samples
        // that can land before any watermark, and the requested limit truncates the emitted
        // trips — so a cached prefix is not provably stable under appends alone. See the
        // fix-agent report for the full analysis.
        // The domain segmenter owns the counter-source rules: it keeps one distance source
        // across whole-kilometre odometer ticks, reconciles long movement gaps and only emits
        // consumption when a counter actually advanced.
        var detected = TripSegmentation.Detect(readings, scope.Vin, requestedLimit, includeReconciledGaps: true);
        transaction.Commit();
        var storedTrips = detected.ToArray();
        lock (tripReadCacheGate)
        {
            StoreTripReadCache(cacheKey, new TripReadCacheEntry(cacheVersion, fingerprint, storedTrips));
        }

        return (DetectedTrip[])storedTrips.Clone();
    }

    public int Prune(TripHistoryScope scope, DateTimeOffset cutoff)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        command.CommandText = $"DELETE FROM trip_samples WHERE {ScopeFilter} AND recorded_ticks < $cutoff";
        BindScope(command, scope);
        command.Parameters.AddWithValue("$cutoff", cutoff.UtcTicks);
        var changed = command.ExecuteNonQuery();
        if (changed > 0)
        {
            InvalidateTripReadCache();
            // Pruned coordinates must leave the file, not sit on the free list or in the WAL.
            using var compact = connection.CreateCommand();
            compact.CommandText = "VACUUM";
            compact.ExecuteNonQuery();
            compact.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            if ((long)compact.ExecuteScalar()! != 0)
            {
                throw new IOException("Trip history rows were pruned, but the SQLite journal could not be truncated.");
            }
        }

        return changed;
    }

    /// <summary>Row counts and SQLite page figures for the Local Data panel.</summary>
    public LocalDatabaseStatistics GetStatistics()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        command.CommandText = "SELECT COUNT(*) FROM trip_samples";
        counts["samples"] = (long)command.ExecuteScalar()!;
        command.CommandText = "SELECT COUNT(*) FROM trip_privacy";
        counts["scopes"] = (long)command.ExecuteScalar()!;
        return LocalDatabaseStatistics.Read(DatabasePath, counts);
    }

    /// <summary>Rebuilds the trip file and truncates its journal.</summary>
    public void Vacuum()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "VACUUM";
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)command.ExecuteScalar()! != 0)
        {
            throw new IOException("The trip history journal could not be truncated.");
        }
    }

    /// <summary>Flushes the write-ahead log into the main file and truncates it.</summary>
    public void Checkpoint()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)command.ExecuteScalar()! != 0)
        {
            throw new IOException("The trip history journal could not be truncated.");
        }
    }

    // The fingerprint is derived from the database itself, not from an in-memory version
    // counter alone: erases and privacy changes live in TripHistoryStore.Privacy.cs, coordinated
    // erases enter through HistoryEraseCoordinator, and another TripHistoryStore instance on the
    // same file never bumps this instance's counter. Every mutation path therefore has to move
    // at least one component, and all of them do: the per-scope write revision in
    // trip_write_revision is bumped by triggers inside the writing transaction for every
    // trip_samples insert (Record), in-place rewrite (the locations scrub nulling coordinates)
    // and delete (prune, erases), whichever instance or code path wrote; and every privacy
    // transition (revision, location consent, pending erase, privacy-row deletion) rewrites or
    // removes the trip_privacy row read below. Reading the fingerprint is one primary-key probe
    // plus the privacy row, instead of a COUNT/MIN/MAX scan over every in-scope sample.
    private static TripReadFingerprint ReadTripFingerprint(
        SqliteConnection connection, SqliteTransaction transaction, TripHistoryScope scope)
    {
        long writeRevision;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            BindScope(command, scope);
            command.CommandText = $"SELECT revision FROM trip_write_revision WHERE {ScopeFilter}";
            writeRevision = command.ExecuteScalar() as long? ?? 0;
        }

        PrivacyState privacy;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            BindScope(command, scope);
            privacy = ReadPrivacy(command);
        }

        return new TripReadFingerprint(writeRevision,
            privacy.Revision, privacy.PersistLocation, (int)privacy.Pending);
    }

    private void InvalidateTripReadCache()
    {
        lock (tripReadCacheGate)
        {
            tripReadCacheVersion++;
            tripReadCache.Clear();
            tripReadCacheOrder.Clear();
        }
    }

    // Caller holds tripReadCacheGate. FIFO eviction keeps at most
    // MaximumCachedTripReads entries, each holding at most MaximumTripsPerRead trips.
    private void StoreTripReadCache(TripReadCacheKey key, TripReadCacheEntry entry)
    {
        if (!tripReadCache.ContainsKey(key))
        {
            while (tripReadCache.Count >= MaximumCachedTripReads
                && tripReadCacheOrder.TryDequeue(out var oldest))
            {
                tripReadCache.Remove(oldest);
            }

            if (tripReadCache.Count >= MaximumCachedTripReads)
            {
                tripReadCache.Clear();
                tripReadCacheOrder.Clear();
            }

            tripReadCacheOrder.Enqueue(key);
        }

        tripReadCache[key] = entry;
    }

    private static SqliteConnection OpenConnection(string options)
    {
        var connection = new SqliteConnection(options);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static IReadOnlyList<TripReading> ReadTripPage(
        SqliteConnection connection,
        SqliteTransaction transaction,
        TripHistoryScope scope,
        DateTimeOffset? since,
        (long Ticks, long Id)? cursor)
    {
        var cursorFilter = cursor.HasValue
            ? " AND (recorded_ticks > $cursorTicks OR (recorded_ticks = $cursorTicks AND id > $cursorId))"
            : string.Empty;
        var timeFilter = since.HasValue ? " AND recorded_ticks >= $since" : string.Empty;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            WITH privacy AS (
                SELECT persist_location, pending_erase FROM trip_privacy WHERE {ScopeFilter}
            )
            SELECT id, recorded_ticks, odometer_km, auto_km, manual_km, consumption, ambient_c,
                CASE WHEN (SELECT persist_location FROM privacy) = 1 THEN latitude END,
                CASE WHEN (SELECT persist_location FROM privacy) = 1 THEN longitude END
            FROM trip_samples WHERE {ScopeFilter}{timeFilter}{cursorFilter}
                AND COALESCE((SELECT pending_erase FROM privacy), 0) <> 2
            ORDER BY recorded_ticks ASC, id ASC LIMIT $limit
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$limit", TripReadPageSize);
        if (since is { } threshold)
        {
            command.Parameters.AddWithValue("$since", threshold.UtcTicks);
        }

        if (cursor is { } key)
        {
            command.Parameters.AddWithValue("$cursorTicks", key.Ticks);
            command.Parameters.AddWithValue("$cursorId", key.Id);
        }

        var readings = new List<TripReading>(TripReadPageSize);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            readings.Add(ReadSample(reader));
        }

        return readings;
    }

    private static void BindScope(SqliteCommand command, TripHistoryScope scope)
    {
        command.Parameters.AddWithValue("$provider", scope.Provider);
        command.Parameters.AddWithValue("$account", scope.AccountId);
        command.Parameters.AddWithValue("$vin", scope.Vin);
    }

    private static void BindNumber(SqliteCommand command, string parameter, double? value)
    {
        command.Parameters.Add(parameter, SqliteType.Real).Value = (object?)value ?? DBNull.Value;
    }

    private static TripReading ReadSample(SqliteDataReader reader)
    {
        return new TripReading(reader.GetInt64(0), new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
            ReadNumber(reader, 2), ReadNumber(reader, 3), ReadNumber(reader, 4),
            ReadNumber(reader, 5), ReadNumber(reader, 6), ReadNumber(reader, 7), ReadNumber(reader, 8));
    }

    private static double? ReadNumber(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetDouble(column);

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;

    private static bool CountersDiffer(TripReading first, TripReading second) =>
        first.OdometerKm != second.OdometerKm || first.TripAutomaticKm != second.TripAutomaticKm
        || first.TripManualKm != second.TripManualKm;

    private readonly record struct TripReadCacheKey(
        string Provider, string AccountId, string Vin, long SinceTicks, int Limit,
        bool IncludeReconciledGaps);

    private readonly record struct TripReadFingerprint(
        long WriteRevision,
        string? PrivacyRevision, bool PersistLocation, int PendingErase);

    private sealed record TripReadCacheEntry(
        long Version, TripReadFingerprint Fingerprint, DetectedTrip[] Trips);
}
