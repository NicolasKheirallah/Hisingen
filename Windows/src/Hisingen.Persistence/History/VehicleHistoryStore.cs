using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Storage;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.History;

public enum HistoryKind
{
    ChargingSession = 0,
    ChargingSample = 1,
    ConsumptionUnit = 2,
    Activity = 3,
    Warning = 4,
    Diagnostic = 5,
    Health = 6,
    Fuel = 7,
    Maintenance = 8,
    TripPurpose = 9,
    HiddenTrip = 10,
    Cache = 11,
    TyrePressure = 12,
    AirQuality = 13,
    CabinClimate = 14,
    Connectivity = 15,
    SoftwareVersion = 16,
    BatteryLevel = 17,
    EnergyBreakdown = 18
}

public enum HistoryEraseKind
{
    Samples = 1,
    Everything = 2,
    Locations = 3
}

public readonly record struct HistoryRecord(long Id, HistoryKind Kind, DateTimeOffset RecordedAt, string Payload);

public readonly record struct PendingErase(HistoryEraseKind Kind, string Revision);

internal readonly record struct CoordinatedErase(
    TripHistoryScope Scope, HistoryEraseKind Kind, string Revision);

/// <summary>
/// Durable history, cache and metadata records scoped by provider, account and VIN. An erase
/// commits its opt-out and a fresh revision before touching rows; if compaction fails the
/// pending state survives reopen and no further record can be admitted until a retry succeeds.
/// </summary>
public sealed partial class VehicleHistoryStore
{
    private const int ApplicationId = 0x48534853;
    private const int SchemaVersion = 4;
    private const string ScopeFilter = "provider = $provider AND account_id = $account AND vin = $vin";
    private readonly string connectionString;

    public VehicleHistoryStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        DatabasePath = Path.GetFullPath(filePath);
        GuardResult = DatabaseGuard.PrepareForOpen(DatabasePath, SchemaVersion, "history");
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
            Migrate(command);
            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The history database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The history database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
    }

    public DatabaseGuardResult GuardResult { get; }

    public string DatabasePath { get; }

    public long Append(TripHistoryScope scope, HistoryKind kind, DateTimeOffset recordedAt, string payload)
        => Append(scope, kind, recordedAt, payload, null);

    internal long Append(
        TripHistoryScope scope,
        HistoryKind kind,
        DateTimeOffset recordedAt,
        string payload,
        string? expectedWriterRevision)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            {
                throw new ArgumentException("A history payload must be a JSON object or array.", nameof(payload));
            }
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("A history payload must be valid JSON.", nameof(payload), exception);
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        command.CommandText = "SELECT revision FROM pending_erasures WHERE " + ScopeFilter;
        if (command.ExecuteScalar() is not null)
        {
            return 0;
        }

        if (expectedWriterRevision is not null)
        {
            command.CommandText = "SELECT revision FROM recording_epoch WHERE id = 1";
            if (!string.Equals(command.ExecuteScalar() as string, expectedWriterRevision,
                    StringComparison.Ordinal))
            {
                return 0;
            }
        }

        command.CommandText = $"""
            INSERT INTO history_records
                (provider, account_id, vin, kind, recorded_ticks, payload)
            VALUES ($provider, $account, $vin, $kind, $ticks, $payload)
            """;
        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$ticks", recordedAt.UtcTicks);
        command.Parameters.AddWithValue("$payload", payload);
        command.ExecuteNonQuery();
        command.CommandText = "SELECT last_insert_rowid()";
        var id = (long)command.ExecuteScalar()!;
        transaction.Commit();
        return id;
    }

    internal string? BeginWriter(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        BindScope(command, scope);
        command.CommandText = "SELECT 1 FROM pending_erasures WHERE " + ScopeFilter;
        if (command.ExecuteScalar() is not null)
        {
            return null;
        }

        command.CommandText = "SELECT revision FROM recording_epoch WHERE id = 1";
        return command.ExecuteScalar() as string;
    }

    public IReadOnlyList<HistoryRecord> Read(
        TripHistoryScope scope,
        HistoryKind kind,
        DateTimeOffset? since = null,
        DateTimeOffset? until = null,
        int limit = 250)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if (limit == 0)
        {
            return [];
        }

        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var timeFilter = since.HasValue ? " AND recorded_ticks >= $since" : "";
        if (until.HasValue)
        {
            timeFilter += " AND recorded_ticks <= $until";
        }

        command.CommandText = $"""
            SELECT id, kind, recorded_ticks, payload FROM history_records
            WHERE {ScopeFilter} AND kind = $kind{timeFilter}
            ORDER BY recorded_ticks DESC, id DESC LIMIT $limit
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 10_000));
        if (since is { } lower)
        {
            command.Parameters.AddWithValue("$since", lower.UtcTicks);
        }

        if (until is { } upper)
        {
            command.Parameters.AddWithValue("$until", upper.UtcTicks);
        }

        var result = new List<HistoryRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new HistoryRecord(reader.GetInt64(0), (HistoryKind)reader.GetInt32(1),
                new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero), reader.GetString(3)));
        }

        return result;
    }

    /// <summary>
    /// Offers one direct-charger session to history. The stored charging sessions are replayed
    /// through the domain import set, so an overlapping report for the same charger is the same
    /// session and is not stored twice. Returns true only when a row was added.
    /// </summary>
    public bool ImportChargingSession(TripHistoryScope scope, NormalizedChargingSession session)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(session);
        if (!session.IsValid || !double.IsFinite(session.EnergyKwh) || session.EnergyKwh <= 0)
        {
            return false;
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        if (GetPendingErase(connection, command, scope) is not null)
        {
            return false;
        }

        command.CommandText = $"""
            SELECT id, payload FROM history_records
            WHERE {ScopeFilter} AND kind = $kind
            ORDER BY recorded_ticks DESC, id DESC LIMIT 10000
            """;
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
        var stored = new List<StoredChargingRow>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (StoredChargingRow.TryRead(reader.GetInt64(0), reader.GetString(1)) is { } row)
                {
                    stored.Add(row);
                }
            }
        }

        // One physical charge is one row: an exact key updates that row, an overlapping report
        // from this charger enriches the vehicle's row, and only a genuinely new charge inserts.
        var match = stored.FirstOrDefault(row => row.Overlaps(session));
        if (match.RecordId != 0)
        {
            if (match.HasSameFigures(session))
            {
                transaction.Commit();
                return false;
            }

            command.Parameters.Clear();
            command.CommandText = "UPDATE history_records SET payload = $payload WHERE id = $id";
            command.Parameters.AddWithValue("$id", match.RecordId);
            command.Parameters.AddWithValue("$payload", match.MergedWith(session));
            command.ExecuteNonQuery();
            transaction.Commit();
            return false;
        }

        command.Parameters.Clear();
        BindScope(command, scope);
        command.CommandText = """
            INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
            VALUES ($provider, $account, $vin, $kind, $ticks, $payload)
            """;
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
        command.Parameters.AddWithValue("$ticks", session.StartedAt.UtcTicks);
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(new
        {
            id = Guid.NewGuid().ToString("N"),
            startedAt = session.StartedAt,
            endedAt = session.EndedAt,
            energyKwh = session.EnergyKwh,
            energyKwhKnown = true,
            wallboxEnergyKwh = session.EnergyKwh,
            hasWallbox = true,
            place = "home",
            costManuallyEdited = false,
            wallboxEndedAt = session.EndedAt,
            wallboxChargerID = session.ChargerId,
            lifecycleState = "completed",
            source = "directCharger"
        }));
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    private readonly record struct StoredChargingRow(
        long RecordId,
        string Payload,
        DateTimeOffset StartedAt,
        DateTimeOffset EndedAt,
        string? ChargerId,
        double? WallboxEnergyKwh)
    {
        public static StoredChargingRow? TryRead(long recordId, string payload)
        {
            try
            {
                using var document = JsonDocument.Parse(payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("startedAt", out var startedHolder)
                    || startedHolder.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(startedHolder.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var started)
                    || !root.TryGetProperty("endedAt", out var endedHolder)
                    || endedHolder.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(endedHolder.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var ended)
                    || ended <= started)
                {
                    return null;
                }

                var charger = root.TryGetProperty("wallboxChargerID", out var chargerHolder)
                    && chargerHolder.ValueKind == JsonValueKind.String
                    && chargerHolder.GetString() is { Length: > 0 } id
                        ? id : null;
                var wallboxEnergy = root.TryGetProperty("wallboxEnergyKwh", out var energyHolder)
                    && energyHolder.ValueKind == JsonValueKind.Number
                    && energyHolder.TryGetDouble(out var kwh)
                    && double.IsFinite(kwh) && kwh > 0
                        ? kwh : (double?)null;
                return new StoredChargingRow(recordId, payload, started, ended, charger, wallboxEnergy);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>A vehicle row has no charger id and accepts the report from this plug-in;
        /// two different non-null charger ids are different physical chargers.</summary>
        public bool Overlaps(NormalizedChargingSession session) =>
            (ChargerId is null || string.Equals(ChargerId, session.ChargerId, StringComparison.Ordinal))
            && StartedAt < session.EndedAt && session.StartedAt < EndedAt;

        public bool HasSameFigures(NormalizedChargingSession session) =>
            string.Equals(ChargerId, session.ChargerId, StringComparison.Ordinal)
            && WallboxEnergyKwh is { } energy
            && Math.Abs(energy - session.EnergyKwh) < 0.0005;

        public string MergedWith(NormalizedChargingSession session)
        {
            var root = JsonNode.Parse(Payload) as JsonObject
                ?? throw new InvalidDataException("The charging session payload is not an object.");
            root["wallboxEnergyKwh"] = session.EnergyKwh;
            root["wallboxChargerID"] = session.ChargerId;
            root["wallboxEndedAt"] = session.EndedAt;
            root["hasWallbox"] = true;
            var direct = string.Equals(root["source"]?.GetValue<string>(), "directCharger",
                StringComparison.Ordinal);
            var hasEnergy = root["energyKwh"] is JsonValue energy
                && energy.TryGetValue<double>(out var current) && current > 0;
            if (!hasEnergy || direct)
            {
                root["energyKwh"] = session.EnergyKwh;
                root["energyKwhKnown"] = true;
            }

            root["place"] ??= "home";
            return root.ToJsonString();
        }
    }

    public long Count(TripHistoryScope scope, HistoryKind? kind = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var filter = kind.HasValue ? " AND kind = $kind" : "";
        command.CommandText = $"SELECT COUNT(*) FROM history_records WHERE {ScopeFilter}{filter}";
        BindScope(command, scope);
        if (kind.HasValue)
        {
            command.Parameters.AddWithValue("$kind", (int)kind.Value);
        }

        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Prunes every expiring kind with a common cutoff. Durable rows and the rank-capped cache
    /// keep their own rules. Prefer the per-kind overload for production retention.
    /// </summary>
    public long Prune(TripHistoryScope scope, DateTimeOffset cutoff)
    {
        long changed = 0;
        foreach (var kind in Enum.GetValues<HistoryKind>()
                     .Where(kind => !HistoryRetentionPolicy.IsDurable(kind) && kind != HistoryKind.Cache))
        {
            changed += PruneRows(scope, kind, cutoff);
        }

        return changed + PruneCache(scope);
    }

    /// <summary>Prunes one kind by its own cutoff; rows of other kinds in the scope are untouched.</summary>
    public long Prune(TripHistoryScope scope, HistoryKind kind, DateTimeOffset cutoff)
    {
        var changed = PruneRows(scope, kind, cutoff);
        // The production scheduler calls this overload for expiring kinds and deliberately skips
        // Cache, whose bound is rank rather than age. Couple that one special purge to Warning's
        // scheduled pass so cache retention remains connected without rescanning on every kind.
        return kind == HistoryKind.Warning ? changed + PruneCache(scope) : changed;
    }

    /// <summary>
    /// Removes coordinates and address text from every history payload that a location erase
    /// covers, then compacts the file so the old values leave it. Idempotent: a rerun after a
    /// partial failure rewrites only payloads that still hold location fields.
    /// </summary>
    public int ScrubLocations(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (CoordinatedEraseRegistry.TripsFor(this) is { } trips)
        {
            return new HistoryEraseCoordinator(this, trips).ClearLocations(scope);
        }

        return RetryPendingErase(
            scope,
            Start(scope, HistoryEraseKind.Locations, coordinated: false),
            3,
            keepPending: false);
    }

    /// <summary>
    /// Deletes one row this scope wrote. Used to back out a history row whose trip counterpart was
    /// rejected, so the two ledgers never disagree.
    /// </summary>
    public bool Remove(TripHistoryScope scope, long id)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        command.CommandText = $"DELETE FROM history_records WHERE {ScopeFilter} AND id = $id";
        BindScope(command, scope);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() != 0;
    }

    private long PruneRows(TripHistoryScope scope, HistoryKind? kind, DateTimeOffset cutoff)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (kind is { } requestedKind && (HistoryRetentionPolicy.IsDurable(requestedKind)
            || requestedKind == HistoryKind.Cache))
        {
            return requestedKind == HistoryKind.Cache ? PruneCache(scope) : 0;
        }

        using var connection = OpenConnection(connectionString);
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA secure_delete = ON";
            pragma.ExecuteNonQuery();
        }

        long changed;
        using (var command = connection.CreateCommand())
        {
            var kindFilter = kind.HasValue ? " AND kind = $kind" : "";
            command.CommandText = $"DELETE FROM history_records WHERE {ScopeFilter}{kindFilter} AND recorded_ticks < $cutoff";
            BindScope(command, scope);
            if (kind is { } value)
            {
                command.Parameters.AddWithValue("$kind", (int)value);
            }

            command.Parameters.AddWithValue("$cutoff", cutoff.UtcTicks);
            if (kind == HistoryKind.Warning)
            {
                changed = DeleteClosedWarnings(connection, scope, cutoff);
            }
            else
            {
                changed = command.ExecuteNonQuery();
            }
        }

        if (changed > 0)
        {
            // Deleted rows must leave the file, not sit on the free list.
            using var compact = connection.CreateCommand();
            Compact(compact);
        }

        return changed;
    }

    private long DeleteClosedWarnings(
        SqliteConnection connection, TripHistoryScope scope, DateTimeOffset cutoff)
    {
        var ids = new List<long>();
        using (var select = connection.CreateCommand())
        {
            select.CommandText = $"""
                SELECT id, payload FROM history_records
                WHERE {ScopeFilter} AND kind = $kind AND recorded_ticks < $cutoff
                """;
            BindScope(select, scope);
            select.Parameters.AddWithValue("$kind", (int)HistoryKind.Warning);
            select.Parameters.AddWithValue("$cutoff", cutoff.UtcTicks);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                if (!WarningRetention.IsOpen(reader.GetString(1)))
                {
                    ids.Add(reader.GetInt64(0));
                }
            }
        }

        using var delete = connection.CreateCommand();
        delete.CommandText = $"DELETE FROM history_records WHERE {ScopeFilter} AND id = $id";
        BindScope(delete, scope);
        var id = delete.Parameters.Add("$id", SqliteType.Integer);
        var changed = 0L;
        foreach (var candidate in ids)
        {
            id.Value = candidate;
            changed += delete.ExecuteNonQuery();
        }

        return changed;
    }

    /// <summary>Removes the durable reading cache for one scope, for a privacy or sign-out change.</summary>
    public long ClearCache(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        command.CommandText = $"DELETE FROM history_records WHERE {ScopeFilter} AND kind = $kind";
        BindScope(command, scope);
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.Cache);
        var changed = command.ExecuteNonQuery();
        if (changed > 0)
        {
            Compact(command);
        }

        return changed;
    }

    private long PruneCache(TripHistoryScope scope)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        command.CommandText = $"""
            DELETE FROM history_records
            WHERE id IN (
                SELECT id FROM history_records
                WHERE {ScopeFilter} AND kind = $kind
                ORDER BY recorded_ticks DESC, id DESC
                LIMIT -1 OFFSET $cap
            )
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.Cache);
        command.Parameters.AddWithValue("$cap", HistoryRetentionPolicy.CacheRowCap);
        var changed = command.ExecuteNonQuery();
        if (changed > 0)
        {
            Compact(command);
        }

        return changed;
    }

    public PendingErase? GetPendingErase(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT kind, revision FROM pending_erasures WHERE {ScopeFilter}";
        BindScope(command, scope);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new PendingErase((HistoryEraseKind)reader.GetInt32(0), reader.GetString(1))
            : null;
    }

    public int StartErase(TripHistoryScope scope, HistoryEraseKind kind)
    {
        if (CoordinatedEraseRegistry.TripsFor(this) is { } trips)
        {
            if (kind == HistoryEraseKind.Everything)
            {
                return new HistoryEraseCoordinator(this, trips).Erase(scope);
            }

            if (kind == HistoryEraseKind.Locations)
            {
                return new HistoryEraseCoordinator(this, trips).ClearLocations(scope);
            }
        }

        return RetryPendingErase(
            scope, Start(scope, kind, coordinated: false), 3, keepPending: false);
    }

    internal CoordinatedErase BeginCoordinatedErase(TripHistoryScope scope, HistoryEraseKind kind)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var pending = Start(scope, kind, coordinated: true);
        return new CoordinatedErase(scope, pending.Kind, pending.Revision);
    }

    internal int RetryCoordinatedErase(CoordinatedErase erase) =>
        RetryPendingErase(erase.Scope, new PendingErase(erase.Kind, erase.Revision), 3, keepPending: true);

    internal void CompleteCoordinatedErase(CoordinatedErase erase)
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, erase.Scope);
        command.Parameters.AddWithValue("$revision", erase.Revision);
        command.CommandText = $"DELETE FROM pending_erasures WHERE {ScopeFilter} AND revision = $revision";
        if (command.ExecuteNonQuery() == 0)
        {
            throw new IOException("A concurrent history erase replaced the coordinated revision.");
        }

        command.CommandText = $"DELETE FROM coordinated_erasures WHERE {ScopeFilter} AND revision = $revision";
        if (command.ExecuteNonQuery() == 0)
        {
            throw new IOException("The coordinated erase journal changed before completion.");
        }

        transaction.Commit();
    }

    internal IReadOnlyList<CoordinatedErase> CoordinatedErases()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, account_id, vin, kind, revision FROM coordinated_erasures
            ORDER BY provider, account_id, vin
            """;
        using var reader = command.ExecuteReader();
        var erases = new List<CoordinatedErase>();
        while (reader.Read())
        {
            erases.Add(new CoordinatedErase(
                new TripHistoryScope(reader.GetString(0), reader.GetString(1), reader.GetString(2)),
                (HistoryEraseKind)reader.GetInt32(3), reader.GetString(4)));
        }

        return erases;
    }

    internal IReadOnlyList<TripHistoryScope> StoredScopes()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, account_id, vin FROM history_records
            UNION SELECT provider, account_id, vin FROM charging_recording
            UNION SELECT provider, account_id, vin FROM pending_erasures
            UNION SELECT provider, account_id, vin FROM coordinated_erasures
            """;
        using var reader = command.ExecuteReader();
        var scopes = new List<TripHistoryScope>();
        while (reader.Read())
        {
            scopes.Add(new TripHistoryScope(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }
        return scopes;
    }

    /// <summary>Resumes erases left behind by accounts or vehicles that are no longer selected.</summary>
    public int ResumePendingErases()
    {
        var cleared = 0;
        var coordinated = CoordinatedErases();
        var tripStore = CoordinatedEraseRegistry.TripsFor(this);
        if (coordinated.Count > 0 && tripStore is null)
        {
            throw new IOException("A coordinated history erase cannot resume without the trip store.");
        }

        if (coordinated.Count > 0)
        {
            foreach (var erase in coordinated)
            {
                if (erase.Kind == HistoryEraseKind.Everything)
                {
                    tripStore!.BeginFullErase(erase.Scope);
                }
                else
                {
                    RevokePersistedLocationConsent();
                    tripStore!.BeginLocationErase(erase.Scope);
                }

                cleared += RetryCoordinatedErase(erase);
                cleared += tripStore!.RetryPendingErase(erase.Scope);
                CompleteCoordinatedErase(erase);
            }
        }

        var scopes = new List<TripHistoryScope>();
        using (var connection = OpenConnection(connectionString))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT provider, account_id, vin FROM pending_erasures ORDER BY provider, account_id, vin";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                scopes.Add(new TripHistoryScope(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        var coordinatedRevisions = CoordinatedErases()
            .ToDictionary(erase => erase.Scope, erase => erase.Revision);
        return cleared + scopes.Sum(scope =>
        {
            var pending = GetPendingErase(scope);
            var keepPending = pending is { } value
                && coordinatedRevisions.TryGetValue(scope, out var revision)
                && value.Revision == revision;
            return RetryPendingErase(scope, pending, 3, keepPending);
        });
    }

    internal void RevokePersistedLocationConsent()
    {
        var path = Path.Combine(Path.GetDirectoryName(DatabasePath)!, "preferences.sqlite3");
        if (File.Exists(path))
        {
            new PreferencesStore(path).Set(PreferenceKeys.PersistLocationHistory, false);
        }
    }

    public int EraseAllLocalData()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        int changed;
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var mutation = connection.CreateCommand())
        {
            mutation.Transaction = transaction;
            mutation.CommandText = """
                DELETE FROM history_records;
                DELETE FROM pending_erasures;
                DELETE FROM coordinated_erasures;
                """;
            changed = mutation.ExecuteNonQuery();
            mutation.CommandText = """
                DELETE FROM charging_recording;
                UPDATE recording_epoch SET revision = lower(hex(randomblob(16))), erased_ticks = $erased;
                """;
            mutation.Parameters.AddWithValue("$erased", DateTimeOffset.UtcNow.UtcTicks);
            mutation.ExecuteNonQuery();
            transaction.Commit();
        }

        Compact(command);
        return changed;
    }

    private PendingErase Start(
        TripHistoryScope scope, HistoryEraseKind kind, bool coordinated)
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        var current = GetPendingErase(connection, command, scope);
        var effective = current?.Kind == HistoryEraseKind.Everything ? current.Value : new PendingErase(kind, Guid.NewGuid().ToString("N"));
        command.CommandText = $"""
            UPDATE recording_epoch SET revision = lower(hex(randomblob(16)));
            INSERT INTO pending_erasures (provider, account_id, vin, kind, revision)
            VALUES ($provider, $account, $vin, $kind, $revision)
            ON CONFLICT (provider, account_id, vin) DO UPDATE SET
                kind = excluded.kind, revision = excluded.revision
            """;
        command.Parameters.AddWithValue("$kind", (int)effective.Kind);
        command.Parameters.AddWithValue("$revision", effective.Revision);
        command.ExecuteNonQuery();
        if (coordinated)
        {
            command.CommandText = $"""
                INSERT INTO coordinated_erasures (provider, account_id, vin, kind, revision)
                VALUES ($provider, $account, $vin, $kind, $revision)
                ON CONFLICT (provider, account_id, vin) DO UPDATE SET
                    kind = excluded.kind, revision = excluded.revision
                """;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return effective;
    }

    private int RetryPendingErase(
        TripHistoryScope scope, PendingErase? pending, int attempts, bool keepPending)
    {
        if (pending is null)
        {
            return 0;
        }

        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        if (pending.Value.Kind == HistoryEraseKind.Locations)
        {
            var rewritten = RewriteLocationPayloads(connection, scope);
            if (rewritten > 0)
            {
                Compact(command);
            }

            if (!keepPending)
            {
                if (!FinalizePendingErase(command, scope, pending.Value))
                {
                    if (attempts <= 0)
                    {
                        throw new IOException("The location erase revision remained superseded after retry.");
                    }

                    return rewritten
                        + RetryPendingErase(scope, GetPendingErase(scope), attempts - 1, keepPending);
                }
            }

            return rewritten;
        }

        int changed;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            BindScope(command, scope);
            command.CommandText = $"DELETE FROM charging_recording WHERE {ScopeFilter}";
            command.ExecuteNonQuery();
            command.CommandText = """
                INSERT INTO charging_recording (provider, account_id, vin, last_ticks, active_session)
                VALUES ($provider, $account, $vin, $erased, NULL)
                """;
            command.Parameters.AddWithValue("$erased", DateTimeOffset.UtcNow.UtcTicks);
            command.ExecuteNonQuery();
            command.CommandText = pending.Value.Kind == HistoryEraseKind.Everything
                ? $"DELETE FROM history_records WHERE {ScopeFilter}"
                : $"""
                    DELETE FROM history_records WHERE {ScopeFilter}
                        AND kind IN ({string.Join(", ", Enum.GetValues<HistoryKind>()
                            .Where(kind => HistoryEraseScope.Samples.Includes(kind))
                            .Select(kind => (int)kind))})
                    """;
            changed = command.ExecuteNonQuery();
            transaction.Commit();
            command.Transaction = null;
        }

        Compact(command);
        if (!keepPending && !FinalizePendingErase(command, scope, pending.Value))
        {
            if (attempts <= 0)
            {
                throw new IOException("The history erase revision remained superseded after retry.");
            }

            return changed + RetryPendingErase(scope, GetPendingErase(scope), attempts - 1, keepPending);
        }

        return changed;
    }

    private static bool FinalizePendingErase(
        SqliteCommand command,
        TripHistoryScope scope,
        PendingErase pending)
    {
        command.Parameters.Clear();
        BindScope(command, scope);
        command.Parameters.AddWithValue("$revision", pending.Revision);
        command.CommandText = $"DELETE FROM pending_erasures WHERE {ScopeFilter} AND revision = $revision";
        return command.ExecuteNonQuery() != 0;
    }

    private static int RewriteLocationPayloads(SqliteConnection connection, TripHistoryScope scope)
    {
        var rewrites = new List<(long Id, string Payload)>();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"SELECT id, kind, payload FROM history_records WHERE {ScopeFilter}";
                BindScope(select, scope);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    if (!HistoryEraseScope.Locations.Includes((HistoryKind)reader.GetInt32(1)))
                    {
                        continue;
                    }

                    var payload = reader.GetString(2);
                    var scrubbed = PayloadScrubber.ScrubRequired(payload);
                    if (!string.Equals(scrubbed, payload, StringComparison.Ordinal))
                    {
                        rewrites.Add((reader.GetInt64(0), scrubbed));
                    }
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = "UPDATE history_records SET payload = $payload WHERE id = $id";
                var payloadParameter = update.Parameters.Add("$payload", SqliteType.Text);
                var idParameter = update.Parameters.Add("$id", SqliteType.Integer);
                foreach (var (id, payload) in rewrites)
                {
                    payloadParameter.Value = payload;
                    idParameter.Value = id;
                    update.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }

        return rewrites.Count;
    }

    private static void Compact(SqliteCommand command)
    {
        command.CommandText = "VACUUM";
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)command.ExecuteScalar()! != 0)
        {
            throw new IOException("History rows were cleared, but the SQLite journal could not be truncated.");
        }
    }

    private static PendingErase? GetPendingErase(SqliteConnection connection, SqliteCommand command, TripHistoryScope scope)
    {
        // Scope parameters are already bound by the caller.
        command.CommandText = $"SELECT kind, revision FROM pending_erasures WHERE {ScopeFilter}";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new PendingErase((HistoryEraseKind)reader.GetInt32(0), reader.GetString(1))
            : null;
    }

    private static void Migrate(SqliteCommand command)
    {
        command.CommandText = "PRAGMA application_id";
        var applicationId = (long)command.ExecuteScalar()!;
        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        if (applicationId != 0 && applicationId != ApplicationId)
        {
            throw new InvalidDataException("This file is not a Hisingen history database.");
        }

        if (version == 0 && applicationId == 0)
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
            if ((long)command.ExecuteScalar()! != 0)
            {
                throw new InvalidDataException("The file already contains a different database.");
            }
        }
        else if (version is < 1 or > SchemaVersion)
        {
            throw new InvalidDataException("This history database has an unsupported version.");
        }

        command.CommandText = FormattableString.Invariant($"""
            CREATE TABLE IF NOT EXISTS history_records (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                provider TEXT NOT NULL,
                account_id TEXT NOT NULL,
                vin TEXT NOT NULL,
                kind INTEGER NOT NULL,
                recorded_ticks INTEGER NOT NULL,
                payload TEXT NOT NULL
            ) STRICT;
            CREATE INDEX IF NOT EXISTS history_records_by_scope
                ON history_records (provider, account_id, vin, kind, recorded_ticks DESC, id DESC);
            CREATE INDEX IF NOT EXISTS history_records_by_scope_recorded
                ON history_records (provider, account_id, vin, recorded_ticks DESC);
            CREATE TABLE IF NOT EXISTS pending_erasures (
                provider TEXT NOT NULL,
                account_id TEXT NOT NULL,
                vin TEXT NOT NULL,
                kind INTEGER NOT NULL,
                revision TEXT NOT NULL,
                PRIMARY KEY (provider, account_id, vin)
            ) STRICT;
            CREATE TABLE IF NOT EXISTS coordinated_erasures (
                provider TEXT NOT NULL,
                account_id TEXT NOT NULL,
                vin TEXT NOT NULL,
                kind INTEGER NOT NULL,
                revision TEXT NOT NULL,
                PRIMARY KEY (provider, account_id, vin)
            ) STRICT;
            CREATE TABLE IF NOT EXISTS charging_recording (
                provider TEXT NOT NULL,
                account_id TEXT NOT NULL,
                vin TEXT NOT NULL,
                last_ticks INTEGER NOT NULL,
                active_session TEXT,
                PRIMARY KEY (provider, account_id, vin)
            ) STRICT;
            CREATE TABLE IF NOT EXISTS recording_epoch (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                revision TEXT NOT NULL,
                erased_ticks INTEGER NOT NULL
            ) STRICT;
            INSERT OR IGNORE INTO recording_epoch VALUES (1, lower(hex(randomblob(16))), 0);
            PRAGMA application_id = {ApplicationId};
            PRAGMA user_version = {SchemaVersion};
            """);
        command.ExecuteNonQuery();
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

    private static void BindScope(SqliteCommand command, TripHistoryScope scope)
    {
        command.Parameters.AddWithValue("$provider", scope.Provider);
        command.Parameters.AddWithValue("$account", scope.AccountId);
        command.Parameters.AddWithValue("$vin", scope.Vin);
    }
}
