using Hisingen.Domain.Trips;
using Hisingen.Persistence.Storage;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Trips;

public sealed partial class TripHistoryStore
{
    private const int ApplicationId = 0x48535448;
    private const int SchemaVersion = 2;
    private const int TripReadPageSize = 2_000;
    private const int MaximumTripsPerRead = 10_000;
    private const string ScopeFilter = "provider = $provider AND account_id = $account AND vin = $vin";
    private const string NewestFirst = " ORDER BY recorded_ticks DESC, id DESC LIMIT $limit";
    private const string ReadingColumns =
        "id, recorded_ticks, odometer_km, auto_km, manual_km, consumption, ambient_c, latitude, longitude";
    private static readonly TimeSpan Heartbeat = TimeSpan.FromHours(24);
    private readonly string connectionString;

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

        using var connection = OpenConnection(connectionString);
        var requestedLimit = Math.Min(limit, MaximumTripsPerRead);
        var trips = new List<DetectedTrip>(Math.Min(requestedLimit, 1_000));
        var accumulator = new ReverseTripAccumulator(scope.Vin, completed =>
        {
            trips.Add(completed);
            return trips.Count >= requestedLimit;
        });
        (long Ticks, long Id)? cursor = null;
        while (true)
        {
            var readings = ReadTripPage(connection, scope, since, cursor);
            if (readings.Count == 0)
            {
                accumulator.Finish();
                break;
            }

            foreach (var reading in readings)
            {
                if (accumulator.Add(reading))
                {
                    return trips;
                }
            }

            var last = readings[^1];
            cursor = (last.Timestamp.UtcTicks, last.Id);
            if (readings.Count < TripReadPageSize)
            {
                accumulator.Finish();
                break;
            }
        }

        return trips;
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
        TripHistoryScope scope,
        DateTimeOffset? since,
        (long Ticks, long Id)? cursor)
    {
        var cursorFilter = cursor.HasValue
            ? " AND (recorded_ticks < $cursorTicks OR (recorded_ticks = $cursorTicks AND id < $cursorId))"
            : string.Empty;
        var timeFilter = since.HasValue ? " AND recorded_ticks >= $since" : string.Empty;
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            WITH privacy AS (
                SELECT persist_location, pending_erase FROM trip_privacy WHERE {ScopeFilter}
            )
            SELECT id, recorded_ticks, odometer_km, auto_km, manual_km, consumption, ambient_c,
                CASE WHEN (SELECT persist_location FROM privacy) = 1 THEN latitude END,
                CASE WHEN (SELECT persist_location FROM privacy) = 1 THEN longitude END
            FROM trip_samples WHERE {ScopeFilter}{timeFilter}{cursorFilter}
                AND COALESCE((SELECT pending_erase FROM privacy), 0) <> 2
            ORDER BY recorded_ticks DESC, id DESC LIMIT $limit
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

    private sealed class ReverseTripAccumulator
    {
        private const double MinimumDistanceKm = 0.05;
        private const double MaximumDistanceKm = 2_000;
        private static readonly TimeSpan MaximumGap = TimeSpan.FromMinutes(45);
        private readonly Func<DetectedTrip, bool> completed;
        private readonly string vin;
        private TripReading? oldest;
        private TripReading? newest;
        private bool hasMovement;
        private double distanceKm;
        private SampleAverage consumption;
        private SampleAverage temperature;

        public ReverseTripAccumulator(string vin, Func<DetectedTrip, bool> completed)
        {
            this.vin = vin;
            this.completed = completed;
        }

        public bool Add(TripReading reading)
        {
            if (oldest is not { } newer)
            {
                oldest = newest = reading;
                return false;
            }

            var gap = newer.Timestamp - reading.Timestamp;
            var distance = PlausibleDelta(reading.OdometerKm, newer.OdometerKm)
                ?? PlausibleDelta(reading.TripAutomaticKm, newer.TripAutomaticKm)
                ?? PlausibleDelta(reading.TripManualKm, newer.TripManualKm);
            if (distance is null || gap < TimeSpan.Zero || gap > MaximumGap)
            {
                var enough = Finish();
                oldest = newest = reading;
                return enough;
            }

            hasMovement = true;
            distanceKm += distance.Value;
            if (gap > TimeSpan.Zero)
            {
                consumption.Add(newer.AverageConsumption ?? reading.AverageConsumption);
                temperature.Add(newer.AmbientTemperatureCelsius ?? reading.AmbientTemperatureCelsius);
            }

            oldest = reading;
            return false;
        }

        public bool Finish()
        {
            if (!hasMovement || oldest is not { } first || newest is not { } last)
            {
                Reset();
                return false;
            }

            var trip = new DetectedTrip(
                FormattableString.Invariant($"{first.Id}-{last.Id}"), vin,
                first.Timestamp, last.Timestamp, distanceKm, consumption.Value, temperature.Value,
                first.Latitude, first.Longitude, last.Latitude, last.Longitude);
            Reset();
            return completed(trip);
        }

        private void Reset()
        {
            oldest = newest = null;
            hasMovement = false;
            distanceKm = 0;
            consumption = default;
            temperature = default;
        }

        private static double? PlausibleDelta(double? start, double? end)
        {
            var delta = end - start;
            return delta is >= MinimumDistanceKm and < MaximumDistanceKm ? delta : null;
        }

        private struct SampleAverage
        {
            private double total;
            private int count;

            public readonly double? Value => count > 0 ? total / count : null;

            public void Add(double? sample)
            {
                if (sample is { } value)
                {
                    total += value;
                    count++;
                }
            }
        }
    }
}
