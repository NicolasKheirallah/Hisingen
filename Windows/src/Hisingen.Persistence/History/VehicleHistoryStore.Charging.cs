using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.History;

internal readonly record struct ChargingObservation(
    DateTimeOffset At,
    DomainChargingState State,
    double? PowerWatts,
    double? BatteryPercent,
    double? CurrentAmps = null,
    double? VoltageVolts = null,
    string? LocationName = null,
    double? WallboxEnergyKwh = null,
    double? WallboxCost = null,
    double? SpotCost = null,
    double? StoredCost = null,
    double? TariffPricePerKwh = null,
    string? CurrencySymbol = null,
    string? Note = null,
    double? OverstayFee = null,
    double? UsableBatteryCapacityKwh = null,
    bool? CostManuallyEdited = null,
    string? PricingBasis = null);

/// <summary>
/// Optional facts a host knows about one charging session beyond the car's own telemetry. A null
/// member is not stored as zero; it simply leaves that field absent for the History reader. An
/// empty note clears a previously stored note.
/// </summary>
public readonly record struct ChargingSessionMetadata(
    string? LocationName = null,
    double? WallboxEnergyKwh = null,
    double? WallboxCost = null,
    double? SpotCost = null,
    double? StoredCost = null,
    double? TariffPricePerKwh = null,
    string? CurrencySymbol = null,
    string? Note = null,
    double? OverstayFee = null,
    ChargingSessionPlace? Place = null,
    bool? CostManuallyEdited = null,
    DateTimeOffset? WallboxEndedAt = null,
    string? ChargerId = null,
    ChargingSessionLifecycleState? LifecycleState = null,
    string? PricingBasis = null)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(LocationName)
        && WallboxEnergyKwh is null && WallboxCost is null && SpotCost is null
        && StoredCost is null && TariffPricePerKwh is null
        && string.IsNullOrWhiteSpace(CurrencySymbol)
        && Note is null && OverstayFee is null && Place is null
        && CostManuallyEdited is null && WallboxEndedAt is null
        && string.IsNullOrWhiteSpace(ChargerId) && LifecycleState is null
        && string.IsNullOrWhiteSpace(PricingBasis);
}

/// <summary>The in-flight charging session a store holds between refreshes.</summary>
public sealed record ActiveChargingSession(
    string Id,
    DateTimeOffset StartedAt,
    DateTimeOffset LastObservedAt,
    double? EnergyKwh,
    double? LastPowerWatts,
    int IdleReports,
    ChargingSessionMetadata Metadata);

public sealed partial class VehicleHistoryStore
{
    private sealed record ActiveCharge(
        string Id, DateTimeOffset StartedAt, DateTimeOffset LastActiveAt, bool WasActive,
        double? LastPowerWatts, double? EnergyKwh, int IdleReports,
        string? LocationName = null,
        double? WallboxEnergyKwh = null,
        double? WallboxCost = null,
        double? SpotCost = null,
        double? StoredCost = null,
        double? TariffPricePerKwh = null,
        string? CurrencySymbol = null,
        string? Note = null,
        double? OverstayFee = null,
        ChargingSessionPlace Place = ChargingSessionPlace.Home,
        bool CostManuallyEdited = false,
        DateTimeOffset? WallboxEndedAt = null,
        string? ChargerId = null,
        string? PricingBasis = null)
    {
        public ChargingSessionMetadata Metadata => new(
            LocationName, WallboxEnergyKwh, WallboxCost, SpotCost, StoredCost,
            TariffPricePerKwh, CurrencySymbol, Note, OverstayFee, Place, CostManuallyEdited,
            WallboxEndedAt, ChargerId, PricingBasis: PricingBasis);

        public double? StartBatteryPercent { get; init; }
        public double? LastBatteryPercent { get; init; }
        public double? UsableBatteryCapacityKwh { get; init; }
        public double CoveredSeconds { get; init; }
        public double? PeakPowerWatts { get; init; }
        public int SamplesObserved { get; init; }
        public double? IntegratedCost { get; init; }
    }

    /// <summary>
    /// Drops the in-flight session marker for a scope. Called when charging history is switched
    /// off so re-enabling it cannot stitch a new session onto one that was started before the
    /// opt-out. Existing completed sessions are left for the reader's erase action.
    /// </summary>
    public bool ClearChargingRecording(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        BindScope(command, scope);
        command.CommandText = $"DELETE FROM charging_recording WHERE {ScopeFilter}";
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// The session still in progress for a scope, or null. The marker survives restarts so Log can
    /// show the live session before a completion refresh files it as a history row.
    /// </summary>
    public ActiveChargingSession? ReadActiveChargingSession(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        BindScope(command, scope);
        command.CommandText = $"SELECT last_ticks, active_session FROM charging_recording WHERE {ScopeFilter}";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(1))
        {
            return null;
        }

        try
        {
            var active = JsonSerializer.Deserialize<ActiveCharge>(reader.GetString(1));
            return active is null
                ? null
                : new ActiveChargingSession(
                    active.Id,
                    active.StartedAt,
                    new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero),
                    active.EnergyKwh,
                    active.LastPowerWatts,
                    active.IdleReports,
                    active.Metadata);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal bool RecordCharging(TripHistoryScope scope, string revision, ChargingObservation observation)
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        command.CommandText = "SELECT revision, erased_ticks FROM recording_epoch WHERE id = 1";
        using (var epoch = command.ExecuteReader())
        {
            if (!epoch.Read() || !string.Equals(epoch.GetString(0), revision, StringComparison.Ordinal)
                || observation.At.UtcTicks <= epoch.GetInt64(1))
            {
                return false;
            }
        }

        if (GetPendingErase(connection, command, scope) is not null)
        {
            return false;
        }

        command.CommandText = $"SELECT last_ticks, active_session FROM charging_recording WHERE {ScopeFilter}";
        var lastAt = DateTimeOffset.MinValue;
        ActiveCharge? active = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                lastAt = new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero);
                active = reader.IsDBNull(1) ? null : JsonSerializer.Deserialize<ActiveCharge>(reader.GetString(1));
            }
        }

        if (observation.At <= lastAt)
        {
            return false;
        }

        var charging = observation.State.IsActivelyCharging();
        var idle = observation.State is DomainChargingState.Idle or DomainChargingState.Discharging;
        var continuous = observation.At - lastAt <= TimeSpan.FromHours(12);
        var completed = observation.State is DomainChargingState.Complete or DomainChargingState.Fault
            || (idle && active?.IdleReports >= 1);
        string? finishingSession = null;
        if (active is { } previous && (completed || !continuous))
        {
            var endedAt = !continuous ? lastAt : observation.At;
            var estimate = EstimateEnergy(previous, observation, lastAt, endedAt,
                includeObservation: continuous);
            command.CommandText = """
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                VALUES ($provider, $account, $vin, $kind, $start, $payload)
                """;
            command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
            command.Parameters.AddWithValue("$start", previous.StartedAt.UtcTicks);
            var metadata = previous.Metadata;
            var hasWallbox = metadata.WallboxEnergyKwh is not null || metadata.WallboxCost is not null;
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(new
            {
                id = previous.Id,
                startedAt = previous.StartedAt,
                endedAt,
                energyKwh = estimate.EnergyKwh,
                energyKwhKnown = estimate.EnergyKwh is not null,
                energySource = estimate.Source,
                confidence = estimate.Confidence,
                sampleCoverage = estimate.SampleCoverage,
                estimatedCost = estimate.EstimatedCost,
                peakPowerKw = estimate.PeakPowerWatts is { } peak ? peak / 1000 : (double?)null,
                usableCapacityKwh = estimate.UsableCapacityKwh,
                locationName = metadata.LocationName,
                wallboxEnergyKwh = metadata.WallboxEnergyKwh,
                wallboxCost = metadata.WallboxCost,
                hasWallbox,
                spotCost = metadata.SpotCost,
                spotCostIsRate = true,
                storedCost = metadata.StoredCost,
                tariffPricePerKwh = metadata.TariffPricePerKwh,
                currencySymbol = metadata.CurrencySymbol,
                note = metadata.Note,
                overstayFee = metadata.OverstayFee,
                place = metadata.Place?.ToStorageValue() ?? "home",
                costManuallyEdited = metadata.CostManuallyEdited ?? false,
                pricingBasis = metadata.PricingBasis,
                wallboxEndedAt = metadata.WallboxEndedAt,
                wallboxChargerID = metadata.ChargerId,
                lifecycleState = "completed",
                source = "vehicleTelemetry"
            }));
            command.ExecuteNonQuery();
            finishingSession = continuous && !idle ? previous.Id : null;
            active = null;
        }

        if (charging)
        {
            if (active is null)
            {
                active = new ActiveCharge(Guid.NewGuid().ToString("N"), observation.At, observation.At,
                    true, observation.PowerWatts, null, 0,
                    observation.LocationName, observation.WallboxEnergyKwh, observation.WallboxCost,
                    observation.SpotCost, observation.StoredCost, observation.TariffPricePerKwh,
                    observation.CurrencySymbol, observation.Note, observation.OverstayFee)
                {
                    StartBatteryPercent = observation.BatteryPercent,
                    LastBatteryPercent = observation.BatteryPercent,
                    UsableBatteryCapacityKwh = observation.UsableBatteryCapacityKwh,
                    PeakPowerWatts = observation.PowerWatts,
                    SamplesObserved = 1,
                    IntegratedCost = observation.TariffPricePerKwh is not null ? 0 : null,
                    CostManuallyEdited = observation.CostManuallyEdited ?? false,
                    PricingBasis = observation.PricingBasis
                };
            }
            else
            {
                var (energy, covered, integratedCost) = AddInterval(active, observation, lastAt);
                active = active with
                {
                    LastActiveAt = observation.At,
                    WasActive = true,
                    LastPowerWatts = observation.PowerWatts,
                    IdleReports = 0,
                    EnergyKwh = energy,
                    CoveredSeconds = covered,
                    IntegratedCost = integratedCost,
                    StartBatteryPercent = active.StartBatteryPercent ?? observation.BatteryPercent,
                    LastBatteryPercent = Max(active.LastBatteryPercent, observation.BatteryPercent),
                    UsableBatteryCapacityKwh = active.UsableBatteryCapacityKwh
                        ?? observation.UsableBatteryCapacityKwh,
                    PeakPowerWatts = Max(active.PeakPowerWatts, observation.PowerWatts),
                    SamplesObserved = active.SamplesObserved + 1,
                    LocationName = observation.LocationName ?? active.LocationName,
                    WallboxEnergyKwh = observation.WallboxEnergyKwh ?? active.WallboxEnergyKwh,
                    WallboxCost = observation.WallboxCost ?? active.WallboxCost,
                    SpotCost = observation.SpotCost ?? active.SpotCost,
                    StoredCost = observation.StoredCost ?? active.StoredCost,
                    TariffPricePerKwh = observation.TariffPricePerKwh ?? active.TariffPricePerKwh,
                    CurrencySymbol = observation.CurrencySymbol ?? active.CurrencySymbol,
                    Note = observation.Note ?? active.Note,
                    OverstayFee = observation.OverstayFee ?? active.OverstayFee,
                    CostManuallyEdited = observation.CostManuallyEdited ?? active.CostManuallyEdited,
                    PricingBasis = observation.PricingBasis ?? active.PricingBasis
                };
            }
        }
        else if (active is not null)
        {
            var (energy, covered, integratedCost) = active.WasActive
                ? AddInterval(active, observation, lastAt)
                : (active.EnergyKwh, active.CoveredSeconds, active.IntegratedCost);
            active = active with
            {
                WasActive = false,
                LastPowerWatts = observation.PowerWatts,
                IdleReports = idle ? active.IdleReports + 1 : 0,
                EnergyKwh = energy,
                CoveredSeconds = covered,
                IntegratedCost = integratedCost,
                StartBatteryPercent = active.StartBatteryPercent ?? observation.BatteryPercent,
                LastBatteryPercent = Max(active.LastBatteryPercent, observation.BatteryPercent),
                UsableBatteryCapacityKwh = active.UsableBatteryCapacityKwh
                    ?? observation.UsableBatteryCapacityKwh,
                PeakPowerWatts = Max(active.PeakPowerWatts, observation.PowerWatts),
                SamplesObserved = active.SamplesObserved + 1,
                LocationName = observation.LocationName ?? active.LocationName,
                WallboxEnergyKwh = observation.WallboxEnergyKwh ?? active.WallboxEnergyKwh,
                WallboxCost = observation.WallboxCost ?? active.WallboxCost,
                SpotCost = observation.SpotCost ?? active.SpotCost,
                StoredCost = observation.StoredCost ?? active.StoredCost,
                TariffPricePerKwh = observation.TariffPricePerKwh ?? active.TariffPricePerKwh,
                CurrencySymbol = observation.CurrencySymbol ?? active.CurrencySymbol,
                Note = observation.Note ?? active.Note,
                OverstayFee = observation.OverstayFee ?? active.OverstayFee,
                PricingBasis = observation.PricingBasis ?? active.PricingBasis
            };
        }

        if ((active?.Id ?? finishingSession) is { } sessionId)
        {
            command.Parameters.Clear();
            BindScope(command, scope);
            command.CommandText = """
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                VALUES ($provider, $account, $vin, $kind, $observed, $payload)
                """;
            command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSample);
            command.Parameters.AddWithValue("$observed", observation.At.UtcTicks);
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(new
            {
                sessionId,
                batteryPercent = observation.BatteryPercent,
                powerWatts = observation.PowerWatts,
                chargingType = observation.PowerWatts is > 50_000 ? "dc"
                    : observation.PowerWatts is > 0 ? "ac" : null,
                currentAmps = observation.CurrentAmps,
                voltageVolts = observation.VoltageVolts,
                paused = observation.State is DomainChargingState.Paused or DomainChargingState.Scheduled
            }));
            command.ExecuteNonQuery();
        }

        command.Parameters.Clear();
        BindScope(command, scope);
        command.CommandText = """
            INSERT INTO charging_recording (provider, account_id, vin, last_ticks, active_session)
            VALUES ($provider, $account, $vin, $last, $session)
            ON CONFLICT (provider, account_id, vin) DO UPDATE SET
                last_ticks = excluded.last_ticks, active_session = excluded.active_session
            """;
        command.Parameters.AddWithValue("$last", observation.At.UtcTicks);
        command.Parameters.AddWithValue("$session", active is null ? DBNull.Value : JsonSerializer.Serialize(active));
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    /// <summary>
    /// Updates the in-flight session's metadata while it is still charging. The completion row
    /// carries the merged values forward because the active marker holds the same fields.
    /// </summary>
    public bool UpdateActiveChargingSessionMetadata(
        TripHistoryScope scope, string sessionId, ChargingSessionMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (metadata.IsEmpty)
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

        command.CommandText = $"SELECT active_session FROM charging_recording WHERE {ScopeFilter}";
        if (command.ExecuteScalar() is not string payload)
        {
            transaction.Commit();
            return false;
        }

        ActiveCharge? active;
        try
        {
            active = JsonSerializer.Deserialize<ActiveCharge>(payload);
        }
        catch (JsonException)
        {
            transaction.Commit();
            return false;
        }

        if (active is null || !string.Equals(active.Id, sessionId, StringComparison.Ordinal))
        {
            transaction.Commit();
            return false;
        }

        var updated = ApplyMetadata(active, metadata);
        command.CommandText = $"UPDATE charging_recording SET active_session = $session WHERE {ScopeFilter}";
        command.Parameters.AddWithValue("$session", JsonSerializer.Serialize(updated));
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    private static ActiveCharge ApplyMetadata(ActiveCharge active, ChargingSessionMetadata metadata) =>
        active with
        {
            LocationName = metadata.LocationName ?? active.LocationName,
            WallboxEnergyKwh = metadata.WallboxEnergyKwh ?? active.WallboxEnergyKwh,
            WallboxCost = metadata.WallboxCost ?? active.WallboxCost,
            SpotCost = metadata.SpotCost ?? active.SpotCost,
            StoredCost = metadata.StoredCost ?? active.StoredCost,
            TariffPricePerKwh = metadata.TariffPricePerKwh ?? active.TariffPricePerKwh,
            CurrencySymbol = metadata.CurrencySymbol ?? active.CurrencySymbol,
            Note = metadata.Note ?? active.Note,
            OverstayFee = metadata.OverstayFee ?? active.OverstayFee,
            Place = metadata.Place ?? active.Place,
            CostManuallyEdited = metadata.CostManuallyEdited ?? active.CostManuallyEdited,
            PricingBasis = metadata.PricingBasis ?? active.PricingBasis,
            WallboxEndedAt = metadata.WallboxEndedAt ?? active.WallboxEndedAt,
            ChargerId = metadata.ChargerId ?? active.ChargerId
        };

    /// <summary>
    /// Merges facts a host learned after a session was filed, such as a charger's metered total or
    /// a reader's correction. A null member leaves the stored value unchanged; a non-null member
    /// replaces it. Returns whether the scoped session was found and rewritten.
    /// </summary>
    public bool UpdateChargingSessionMetadata(
        TripHistoryScope scope, string sessionId, ChargingSessionMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (metadata.IsEmpty)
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

        var useJsonFilter = JsonExtractAvailable(connection, transaction);
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
        if (useJsonFilter)
        {
            command.Parameters.AddWithValue("$sessionId", sessionId);
        }

        // json_extract('$.id') reproduces the managed predicate for every payload the managed
        // parser accepts as a string id: a numeric or otherwise non-text id compares unequal
        // to the text parameter in SQLite just as GetValue<string>() refuses it in managed
        // code, and MergeSessionMetadata revalidates the id of every candidate before any
        // rewrite. The json_valid guard keeps malformed payloads from raising. When JSON1 is
        // unavailable (or a filtered scan errors) the original unfiltered scan runs instead.
        List<(long Id, string Payload)> ReadRewrites(bool filtered)
        {
            command.CommandText = filtered
                ? $"""
                    SELECT id, payload FROM history_records
                    WHERE {ScopeFilter} AND kind = $kind
                    AND (CASE WHEN json_valid(payload)
                        THEN json_extract(payload, '$.id') = $sessionId ELSE 0 END)
                    """
                : $"""
                    SELECT id, payload FROM history_records
                    WHERE {ScopeFilter} AND kind = $kind
                    """;
            var rows = new List<(long Id, string Payload)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (MergeSessionMetadata(reader.GetString(1), sessionId, metadata) is { } payload)
                {
                    rows.Add((reader.GetInt64(0), payload));
                }
            }

            return rows;
        }

        List<(long Id, string Payload)> rewrites;
        try
        {
            rewrites = ReadRewrites(useJsonFilter);
        }
        catch (SqliteException) when (useJsonFilter)
        {
            MarkJsonExtractUnavailable();
            command.Parameters.RemoveAt("$sessionId");
            rewrites = ReadRewrites(false);
        }

        if (rewrites.Count == 0)
        {
            transaction.Commit();
            return false;
        }

        command.Parameters.Clear();
        command.CommandText = "UPDATE history_records SET payload = $payload WHERE id = $id";
        var id = command.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
        var payloadParameter = command.Parameters.Add("$payload", Microsoft.Data.Sqlite.SqliteType.Text);
        foreach (var (recordId, value) in rewrites)
        {
            id.Value = recordId;
            payloadParameter.Value = value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    private static string? MergeSessionMetadata(
        string payload, string sessionId, ChargingSessionMetadata metadata)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(payload) is not System.Text.Json.Nodes.JsonObject root
                || root["id"]?.GetValue<string>() != sessionId)
            {
                return null;
            }

            if (metadata.LocationName is { } location)
            {
                root["locationName"] = location;
            }

            if (metadata.WallboxEnergyKwh is { } wallboxEnergy)
            {
                root["wallboxEnergyKwh"] = wallboxEnergy;
            }

            if (metadata.WallboxCost is { } wallboxCost)
            {
                root["wallboxCost"] = wallboxCost;
            }

            if (metadata.SpotCost is { } spotCost)
            {
                root["spotCost"] = spotCost;
            }

            if (metadata.StoredCost is { } storedCost)
            {
                root["storedCost"] = storedCost;
            }

            if (metadata.TariffPricePerKwh is { } tariff)
            {
                root["tariffPricePerKwh"] = tariff;
            }

            if (metadata.CurrencySymbol is { } currency)
            {
                root["currencySymbol"] = currency;
            }

            if (metadata.Note is { } note)
            {
                root["note"] = note;
            }

            if (metadata.OverstayFee is { } overstay)
            {
                root["overstayFee"] = overstay;
            }

            if (metadata.Place is { } place)
            {
                root["place"] = place.ToStorageValue();
            }

            if (metadata.CostManuallyEdited is { } manuallyEdited)
            {
                root["costManuallyEdited"] = manuallyEdited;
            }

            if (metadata.PricingBasis is { Length: > 0 } basis)
            {
                root["pricingBasis"] = basis;
            }

            if (metadata.WallboxEndedAt is { } wallboxEndedAt)
            {
                root["wallboxEndedAt"] = wallboxEndedAt;
            }

            if (metadata.ChargerId is { Length: > 0 } chargerId)
            {
                root["wallboxChargerID"] = chargerId;
            }

            if (metadata.LifecycleState is { } lifecycle)
            {
                root["lifecycleState"] = lifecycle.ToStorageValue();
            }

            root["hasWallbox"] = root["wallboxEnergyKwh"] is not null || root["wallboxCost"] is not null;
            return root.ToJsonString();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException
            or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static readonly TimeSpan MaximumIntegratableGap = HistoryInsights.ChargingCurveGapThreshold;

    private static (double? EnergyKwh, double CoveredSeconds, double? Cost) AddInterval(
        ActiveCharge active, ChargingObservation observation, DateTimeOffset lastAt)
    {
        var elapsed = observation.At - lastAt;
        if (elapsed <= TimeSpan.Zero || elapsed > MaximumIntegratableGap
            || active.LastPowerWatts is not { } previousWatts
            || observation.PowerWatts is not { } watts
            || !double.IsFinite(previousWatts) || !double.IsFinite(watts))
        {
            // A gap or a missing power sample is uncovered time, not zero energy. Keep what was
            // already integrated and let the SoC fallback cover the remainder.
            return (active.EnergyKwh, active.CoveredSeconds, active.IntegratedCost);
        }

        var energy = (active.EnergyKwh ?? 0)
            + (Math.Max(0, previousWatts) + Math.Max(0, watts)) / 2_000 * elapsed.TotalHours;
        var added = (Math.Max(0, previousWatts) + Math.Max(0, watts)) / 2_000 * elapsed.TotalHours;
        double? cost = active.IntegratedCost;
        if (active.Metadata.TariffPricePerKwh is { } previousRate
            && observation.TariffPricePerKwh is { } currentRate
            && double.IsFinite(previousRate) && double.IsFinite(currentRate))
        {
            // Each observation carries the retail rate that applied when it was read, so a
            // session crossing a night-tariff boundary is costed from its own samples.
            cost = (cost ?? 0) + (previousRate + currentRate) / 2 * added;
        }

        return (energy, active.CoveredSeconds + elapsed.TotalSeconds, cost);
    }

    /// <summary>
    /// The completed session energy and the provenance that explains it. Observed power
    /// integration wins only when it covers enough of the session and does not undercount the
    /// charge-level change; otherwise the SoC gain is used, matching
    /// <c>ChargingSessionSummaryCalculator</c> on macOS. A known total is never replaced by null.
    /// A stale session is closed at its last observation, so the state that arrived after the gap
    /// cannot contribute energy it never saw.
    /// </summary>
    private static EnergyEstimate EstimateEnergy(
        ActiveCharge active, ChargingObservation observation, DateTimeOffset lastAt,
        DateTimeOffset endedAt, bool includeObservation)
    {
        var integrated = active.EnergyKwh;
        var coveredSeconds = active.CoveredSeconds;
        var integratedCost = active.IntegratedCost;
        if (active.WasActive && includeObservation)
        {
            (integrated, coveredSeconds, integratedCost) = AddInterval(active, observation, lastAt);
        }

        var duration = Math.Max(0, (endedAt - active.StartedAt).TotalSeconds);
        var coverage = duration > 0 ? Math.Min(1, coveredSeconds / duration) : 0;
        var capacity = active.UsableBatteryCapacityKwh ?? observation.UsableBatteryCapacityKwh;
        var startSoc = active.StartBatteryPercent;
        var endSoc = includeObservation
            ? Max(Max(active.LastBatteryPercent, observation.BatteryPercent),
                active.StartBatteryPercent)
            : Max(active.LastBatteryPercent, active.StartBatteryPercent);
        double? socEnergy = startSoc is { } start && endSoc is { } end
            && capacity is > 0 and { } usable && double.IsFinite(usable)
                ? Math.Max(0, end - start) / 100 * usable
                : null;
        var peak = includeObservation
            ? Max(active.PeakPowerWatts, observation.PowerWatts)
            : active.PeakPowerWatts;

        var undercounts = coverage < 0.90 && socEnergy is { } estimate
            && integrated < estimate * 0.85;
        if (integrated is > 0 && coverage >= 0.70 && !undercounts)
        {
            return new EnergyEstimate(integrated, coverage, "observedPowerIntegration",
                coverage >= 0.90 ? "high" : "medium", peak, capacity, integratedCost);
        }

        var gain = startSoc is { } from && endSoc is { } to ? to - from : 0;
        var confidence = active.SamplesObserved >= 3 && gain >= 1 ? "medium" : "low";
        var fallbackEnergy = socEnergy ?? integrated;
        var fallbackCost = integratedCost is { } total && integrated is > 0 and { } observed
            && fallbackEnergy is { } fallback
                ? total * fallback / observed
                : (double?)null;
        return new EnergyEstimate(fallbackEnergy, coverage, "socCapacityEstimate",
            confidence, peak, capacity, fallbackCost);
    }

    private readonly record struct EnergyEstimate(
        double? EnergyKwh, double SampleCoverage, string Source, string Confidence,
        double? PeakPowerWatts, double? UsableCapacityKwh, double? EstimatedCost);

    private static double? Max(double? first, double? second) => (first, second) switch
    {
        ({ } a, { } b) => Math.Max(a, b),
        ({ } a, null) => a,
        (null, { } b) => b,
        _ => null
    };
}
