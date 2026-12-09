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
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, int.MaxValue));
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
    /// Offers one direct-charger session to history. An exact source key names the row it already
    /// wrote, and a report that covers most of a stored window is the same charge. A direct row and
    /// an overlapping vehicle row for one charge are folded into the vehicle row; neither the
    /// import nor a later report leaves two rows behind. Returns true only when a row was added.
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

        // One physical charge is one row: an exact key is the strongest match, then a report that
        // covers at least half of the shorter window. Every matched row collapses into one
        // canonical row, so an exact-key direct row and a vehicle row cannot both survive.
        var exact = stored.Where(row => row.MatchesKey(session)).ToArray();
        var matched = new List<StoredChargingRow>();
        var matchedIds = new HashSet<long>();
        foreach (var row in exact.Concat(stored.Where(row => row.Overlaps(session))))
        {
            if (matchedIds.Add(row.RecordId))
            {
                matched.Add(row);
            }
        }

        if (matched.Count > 0)
        {
            var canonical = ChooseCanonical(matched, exact);
            var payload = canonical.Payload;
            foreach (var other in matched.Where(row => row.RecordId != canonical.RecordId))
            {
                payload = StoredChargingRow.MergeMissing(payload, other.Payload);
            }

            payload = canonical.EnrichedWith(payload, session);
            var unchanged = matched.Count == 1 && canonical.HasSameFigures(session);
            if (!unchanged)
            {
                command.Parameters.Clear();
                command.CommandText = "UPDATE history_records SET payload = $payload WHERE id = $id";
                command.Parameters.AddWithValue("$id", canonical.RecordId);
                command.Parameters.AddWithValue("$payload", payload);
                command.ExecuteNonQuery();
            }

            if (matched.Count > 1)
            {
                command.Parameters.Clear();
                command.CommandText = "DELETE FROM history_records WHERE id = $id";
                var id = command.Parameters.Add("$id", SqliteType.Integer);
                foreach (var duplicate in matched.Where(row => row.RecordId != canonical.RecordId))
                {
                    id.Value = duplicate.RecordId;
                    command.ExecuteNonQuery();
                }
            }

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
        command.Parameters.AddWithValue("$payload", StoredChargingRow.NewPayload(session));
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    /// <summary>A vehicle row keeps the battery-side figures a direct row cannot supply; the
    /// exact-key row wins when no vehicle row took part.</summary>
    private static StoredChargingRow ChooseCanonical(
        IReadOnlyList<StoredChargingRow> matched, IReadOnlyList<StoredChargingRow> exact)
    {
        var vehicle = matched.FirstOrDefault(row => !row.IsDirectCharger);
        if (vehicle.RecordId != 0)
        {
            return vehicle;
        }

        var keyed = exact.FirstOrDefault();
        return keyed.RecordId != 0 ? keyed : matched[0];
    }

    private readonly record struct StoredChargingRow(
        long RecordId,
        string Payload,
        DateTimeOffset StartedAt,
        DateTimeOffset EndedAt,
        DateTimeOffset? WallboxStartedAt,
        DateTimeOffset? WallboxEndedAt,
        string? ChargerId,
        double? WallboxEnergyKwh,
        string? SessionKey,
        string? Source,
        double? WallboxCost,
        string? Currency,
        DateTimeOffset? WallboxMeasuredAt,
        string? EnergySource,
        int IntervalCount)
    {
        public bool IsDirectCharger =>
            string.Equals(Source, "directCharger", StringComparison.Ordinal);

        public static StoredChargingRow? TryRead(long recordId, string payload)
        {
            try
            {
                using var document = JsonDocument.Parse(payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || Time(root, "startedAt") is not { } started
                    || Time(root, "endedAt") is not { } ended
                    || ended <= started)
                {
                    return null;
                }

                return new StoredChargingRow(
                    recordId,
                    payload,
                    started,
                    ended,
                    Time(root, "wallboxStartedAt"),
                    Time(root, "wallboxEndedAt", "pluggedUntil", "chargerSessionEndedAt"),
                    Text(root, "wallboxChargerID", "wallboxChargerId", "chargerId", "chargerID"),
                    Number(root, "wallboxEnergyKwh", "chargerEnergyKwh", "measuredEnergyKwh"),
                    Text(root, "sessionKey", "key", "wallboxSessionKey"),
                    Text(root, "source"),
                    Number(root, "wallboxCost", "chargerCost"),
                    Text(root, "currencySymbol", "currency"),
                    Time(root, "wallboxMeasuredAt", "measuredAt"),
                    Text(root, "wallboxEnergySource", "energySource"),
                    Count(root, "wallboxIntervals", "intervals"));
            }
            catch (Exception exception) when (exception is JsonException
                or InvalidOperationException or FormatException)
            {
                return null;
            }
        }

        public bool MatchesKey(NormalizedChargingSession session) =>
            session.Key.Length > 0
            && SessionKey is { Length: > 0 } storedKey
            && string.Equals(storedKey, session.Key, StringComparison.Ordinal);

        /// <summary>A vehicle row has no charger id and accepts the report from this plug-in;
        /// two different non-null charger ids are different physical chargers. The report must
        /// cover at least half of the shorter window, checked against the vehicle window and the
        /// charger's own window when its end extends past the vehicle's.</summary>
        public bool Overlaps(NormalizedChargingSession session)
        {
            if (ChargerId is not null
                && !string.Equals(ChargerId, session.ChargerId, StringComparison.Ordinal))
            {
                return false;
            }

            if (OverlapFraction(StartedAt, EndedAt, session) >= 0.5)
            {
                return true;
            }

            if (WallboxEndedAt is not { } wallboxEnd)
            {
                return false;
            }

            var wallboxStart = WallboxStartedAt is { } started && started < wallboxEnd
                ? started
                : StartedAt;
            return wallboxEnd > wallboxStart
                && OverlapFraction(wallboxStart, wallboxEnd, session) >= 0.5;
        }

        private static double OverlapFraction(
            DateTimeOffset startedAt, DateTimeOffset endedAt, NormalizedChargingSession session)
        {
            var overlap = (Earlier(endedAt, session.EndedAt) - Later(startedAt, session.StartedAt))
                .TotalSeconds;
            if (overlap <= 0)
            {
                return 0;
            }

            var shorter = Math.Max(60, Math.Min(
                (endedAt - startedAt).TotalSeconds,
                (session.EndedAt - session.StartedAt).TotalSeconds));
            return overlap / shorter;
        }

        public bool HasSameFigures(NormalizedChargingSession session)
        {
            if (!string.Equals(ChargerId, session.ChargerId, StringComparison.Ordinal)
                || (session.Key.Length > 0
                    && !string.Equals(SessionKey, session.Key, StringComparison.Ordinal))
                || WallboxEnergyKwh is not { } energy
                || Math.Abs(energy - session.EnergyKwh) >= 0.0005
                || WallboxStartedAt != session.StartedAt
                || WallboxEndedAt != session.EndedAt)
            {
                return false;
            }

            if (session.Cost is { } cost
                && (WallboxCost is not { } storedCost
                    || Math.Abs(storedCost - cost) >= 0.0005))
            {
                return false;
            }

            if (session.Currency is { Length: > 0 } currency
                && !string.Equals(Currency, currency, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (session.MeasuredAt is { } measuredAt && WallboxMeasuredAt != measuredAt)
            {
                return false;
            }

            if (session.EnergySource is { Length: > 0 } energySource
                && !string.Equals(EnergySource, energySource, StringComparison.Ordinal))
            {
                return false;
            }

            return session.Intervals.Count == 0 || IntervalCount == session.Intervals.Count;
        }

        public string EnrichedWith(string payload, NormalizedChargingSession session)
        {
            if (JsonNode.Parse(payload) is not JsonObject root)
            {
                throw new InvalidDataException("The charging session payload is not an object.");
            }

            var direct = string.Equals(Text(root["source"]), "directCharger",
                StringComparison.Ordinal);
            if (session.Key.Length > 0)
            {
                root["sessionKey"] = session.Key;
            }

            if (session.KeyKind is { Length: > 0 } keyKind)
            {
                root["sessionKeyKind"] = keyKind;
            }

            root["wallboxEnergyKwh"] = session.EnergyKwh;
            root["wallboxChargerID"] = session.ChargerId;
            root["wallboxStartedAt"] = session.StartedAt;
            root["wallboxEndedAt"] = session.EndedAt;
            root["hasWallbox"] = true;
            if (session.Cost is { } cost)
            {
                root["wallboxCost"] = cost;
            }

            if (session.Currency is { Length: > 0 } currency)
            {
                root["currencySymbol"] = currency;
                root["currency"] = currency;
            }

            if (session.MeasuredAt is { } measuredAt)
            {
                root["wallboxMeasuredAt"] = measuredAt;
            }

            if (session.EnergySource is { Length: > 0 } energySource)
            {
                root["wallboxEnergySource"] = energySource;
            }

            if (session.Intervals.Count > 0)
            {
                root["wallboxIntervals"] = IntervalsNode(session.Intervals);
            }

            var hasEnergy = Number(root["energyKwh"]) is { } current && current > 0;
            if (!hasEnergy || direct)
            {
                root["energyKwh"] = session.EnergyKwh;
                root["energyKwhKnown"] = true;
                if (session.EnergySource is { Length: > 0 } reportSource)
                {
                    root["energySource"] = reportSource;
                }

                if (session.Confidence is { Length: > 0 } confidence)
                {
                    root["confidence"] = confidence;
                }

                if (session.SampleCoverage is { } coverage)
                {
                    root["sampleCoverage"] = coverage;
                }

                if (session.MeasuredAt is { } reportMeasuredAt)
                {
                    root["measuredAt"] = reportMeasuredAt;
                }
            }

            if (direct)
            {
                root["startedAt"] = session.StartedAt;
                root["endedAt"] = session.EndedAt;
            }

            root["place"] ??= "home";
            return root.ToJsonString();
        }

        private static readonly string[] MergeableFields =
        [
            "sessionKey", "sessionKeyKind", "wallboxEnergyKwh", "wallboxEnergySource",
            "wallboxMeasuredAt", "wallboxStartedAt", "wallboxEndedAt", "wallboxChargerID",
            "wallboxCost", "currencySymbol", "currency", "wallboxIntervals"
        ];

        /// <summary>Copies fields the canonical row does not have from a row being retired, so
        /// collapsing a duplicate never loses the charger's measurement.</summary>
        public static string MergeMissing(string canonicalPayload, string otherPayload)
        {
            JsonObject canonical;
            JsonObject other;
            try
            {
                if (JsonNode.Parse(canonicalPayload) is not JsonObject first
                    || JsonNode.Parse(otherPayload) is not JsonObject second)
                {
                    return canonicalPayload;
                }

                canonical = first;
                other = second;
            }
            catch (JsonException)
            {
                return canonicalPayload;
            }

            foreach (var field in MergeableFields)
            {
                if (IsMissing(canonical[field]) && other[field] is { } value)
                {
                    canonical[field] = value.DeepClone();
                }
            }

            return canonical.ToJsonString();
        }

        public static string NewPayload(NormalizedChargingSession session) =>
            JsonSerializer.Serialize(new
            {
                id = Guid.NewGuid().ToString("N"),
                sessionKey = session.Key,
                sessionKeyKind = session.KeyKind,
                startedAt = session.StartedAt,
                endedAt = session.EndedAt,
                energyKwh = session.EnergyKwh,
                energyKwhKnown = true,
                energySource = session.EnergySource,
                confidence = session.Confidence,
                sampleCoverage = session.SampleCoverage,
                measuredAt = session.MeasuredAt,
                wallboxEnergyKwh = session.EnergyKwh,
                wallboxEnergySource = session.EnergySource,
                wallboxMeasuredAt = session.MeasuredAt,
                wallboxStartedAt = session.StartedAt,
                wallboxEndedAt = session.EndedAt,
                wallboxChargerID = session.ChargerId,
                wallboxCost = session.Cost,
                currencySymbol = session.Currency,
                currency = session.Currency,
                wallboxIntervals = session.Intervals.Select(interval => new
                {
                    start = interval.Start,
                    end = interval.End,
                    kwh = interval.Kwh
                }),
                hasWallbox = true,
                place = "home",
                costManuallyEdited = false,
                lifecycleState = "completed",
                source = "directCharger"
            });

        private static JsonArray IntervalsNode(IReadOnlyList<ChargingEnergyInterval> intervals)
        {
            var array = new JsonArray();
            foreach (var interval in intervals)
            {
                array.Add(new JsonObject
                {
                    ["start"] = interval.Start,
                    ["end"] = interval.End,
                    ["kwh"] = interval.Kwh
                });
            }

            return array;
        }

        private static string? Text(JsonElement root, params string[] names)
        {
            foreach (var name in names)
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } text)
                {
                    return text;
                }
            }

            return null;
        }

        private static double? Number(JsonElement root, params string[] names)
        {
            foreach (var name in names)
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.Number
                    && value.TryGetDouble(out var number)
                    && double.IsFinite(number))
                {
                    return number;
                }
            }

            return null;
        }

        private static DateTimeOffset? Time(JsonElement root, params string[] names)
        {
            foreach (var name in names)
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var at))
                {
                    return at;
                }
            }

            return null;
        }

        private static int Count(JsonElement root, params string[] names)
        {
            foreach (var name in names)
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.Array)
                {
                    return value.GetArrayLength();
                }
            }

            return 0;
        }

        private static string? Text(JsonNode? node)
        {
            if (node is not JsonValue value)
            {
                return null;
            }

            try
            {
                return value.TryGetValue<string>(out var text) ? text : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static double? Number(JsonNode? node)
        {
            if (node is not JsonValue value)
            {
                return null;
            }

            try
            {
                return value.TryGetValue<double>(out var number) && double.IsFinite(number)
                    ? number
                    : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static bool IsMissing(JsonNode? node)
        {
            if (node is null)
            {
                return true;
            }

            if (node is not JsonValue value)
            {
                return false;
            }

            try
            {
                return value.TryGetValue<string>(out var text) && string.IsNullOrEmpty(text);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static DateTimeOffset Earlier(DateTimeOffset first, DateTimeOffset second) =>
            first < second ? first : second;

        private static DateTimeOffset Later(DateTimeOffset first, DateTimeOffset second) =>
            first > second ? first : second;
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
    /// Counts every stored kind plus the SQLite page and journal figures the Local Data panel
    /// reports. The counts are read from the same database file the panel names, so the displayed
    /// totals cannot drift from the store.
    /// </summary>
    public LocalDatabaseStatistics GetStatistics()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind, COUNT(*) FROM history_records GROUP BY kind";
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var kind = (HistoryKind)reader.GetInt32(0);
                counts[kind.ToString()] = reader.GetInt64(1);
            }
        }

        return LocalDatabaseStatistics.Read(DatabasePath, counts);
    }

    /// <summary>Rebuilds the history file and truncates its journal so pruned rows leave the disk.</summary>
    public void Vacuum()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        Compact(command);
    }

    /// <summary>Flushes the write-ahead log into the main file and truncates it.</summary>
    public void Checkpoint()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)command.ExecuteScalar()! != 0)
        {
            throw new IOException("The history journal could not be truncated.");
        }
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
    /// Replaces the payload of one row this scope owns. The kind and recording time stay fixed so
    /// the ledger key and retention policy cannot change under an edit.
    /// </summary>
    public bool UpdatePayload(TripHistoryScope scope, long id, string payload)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText =
            $"UPDATE history_records SET payload = $payload WHERE {ScopeFilter} AND id = $id";
        BindScope(command, scope);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$payload", payload);
        return command.ExecuteNonQuery() != 0;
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

/// <summary>
/// What one SQLite store occupies on disk and how many rows its tables hold. Page figures come
/// from the file itself, so the Local Data panel can show real free space rather than a guess.
/// </summary>
public sealed record LocalDatabaseStatistics(
    string DatabasePath,
    long FileBytes,
    long JournalBytes,
    long PageSize,
    long PageCount,
    long FreePageCount,
    IReadOnlyDictionary<string, long> RowCounts)
{
    public long TotalRows => RowCounts.Values.Sum();

    public long PageBytes => PageSize * PageCount;

    public long FreeBytes => PageSize * FreePageCount;

    /// <summary>Reads page and journal figures for an existing database file.</summary>
    public static LocalDatabaseStatistics Read(
        string path, IReadOnlyDictionary<string, long> rowCounts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(rowCounts);
        var full = Path.GetFullPath(path);
        long pageSize = 0;
        long pageCount = 0;
        long freePages = 0;
        if (File.Exists(full))
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = full,
                Mode = SqliteOpenMode.ReadWrite,
                DefaultTimeout = 5,
                Pooling = false
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA page_size";
            pageSize = (long)(command.ExecuteScalar() ?? 0L);
            command.CommandText = "PRAGMA page_count";
            pageCount = (long)(command.ExecuteScalar() ?? 0L);
            command.CommandText = "PRAGMA freelist_count";
            freePages = (long)(command.ExecuteScalar() ?? 0L);
        }

        var fileBytes = File.Exists(full) ? new FileInfo(full).Length : 0;
        var journalBytes = new[] { "-wal", "-shm" }
            .Select(suffix => File.Exists(full + suffix) ? new FileInfo(full + suffix).Length : 0)
            .Sum();
        return new LocalDatabaseStatistics(
            full, fileBytes, journalBytes, pageSize, pageCount, freePages, rowCounts);
    }
}
