using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;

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
    double? OverstayFee = null);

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
    ChargingSessionLifecycleState? LifecycleState = null)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(LocationName)
        && WallboxEnergyKwh is null && WallboxCost is null && SpotCost is null
        && StoredCost is null && TariffPricePerKwh is null
        && string.IsNullOrWhiteSpace(CurrencySymbol)
        && Note is null && OverstayFee is null && Place is null
        && CostManuallyEdited is null && WallboxEndedAt is null
        && string.IsNullOrWhiteSpace(ChargerId) && LifecycleState is null;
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
        string? ChargerId = null)
    {
        public ChargingSessionMetadata Metadata => new(
            LocationName, WallboxEnergyKwh, WallboxCost, SpotCost, StoredCost,
            TariffPricePerKwh, CurrencySymbol, Note, OverstayFee, Place, CostManuallyEdited,
            WallboxEndedAt, ChargerId);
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
                    active.EnergyKwh is > 0 ? active.EnergyKwh : null,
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
            var endedAt = !continuous ? previous.LastActiveAt : idle ? lastAt : observation.At;
            var endEstimate = continuous && previous.WasActive
                ? Integrate(previous, observation, lastAt) : previous.EnergyKwh;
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
                energyKwh = endEstimate,
                energyKwhKnown = endEstimate is not null,
                locationName = metadata.LocationName,
                wallboxEnergyKwh = metadata.WallboxEnergyKwh,
                wallboxCost = metadata.WallboxCost,
                hasWallbox,
                spotCost = metadata.SpotCost,
                storedCost = metadata.StoredCost,
                tariffPricePerKwh = metadata.TariffPricePerKwh,
                currencySymbol = metadata.CurrencySymbol,
                note = metadata.Note,
                overstayFee = metadata.OverstayFee,
                place = metadata.Place?.ToStorageValue() ?? "home",
                costManuallyEdited = metadata.CostManuallyEdited ?? false,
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
                    true, observation.PowerWatts, 0, 0,
                    observation.LocationName, observation.WallboxEnergyKwh, observation.WallboxCost,
                    observation.SpotCost, observation.StoredCost, observation.TariffPricePerKwh,
                    observation.CurrencySymbol, observation.Note, observation.OverstayFee);
            }
            else
            {
                active = active with
                {
                    LastActiveAt = observation.At,
                    WasActive = true,
                    LastPowerWatts = observation.PowerWatts,
                    IdleReports = 0,
                    EnergyKwh = active.WasActive
                        ? Integrate(active, observation, lastAt) : active.EnergyKwh,
                    LocationName = observation.LocationName ?? active.LocationName,
                    WallboxEnergyKwh = observation.WallboxEnergyKwh ?? active.WallboxEnergyKwh,
                    WallboxCost = observation.WallboxCost ?? active.WallboxCost,
                    SpotCost = observation.SpotCost ?? active.SpotCost,
                    StoredCost = observation.StoredCost ?? active.StoredCost,
                    TariffPricePerKwh = observation.TariffPricePerKwh ?? active.TariffPricePerKwh,
                    CurrencySymbol = observation.CurrencySymbol ?? active.CurrencySymbol,
                    Note = observation.Note ?? active.Note,
                    OverstayFee = observation.OverstayFee ?? active.OverstayFee
                };
            }
        }
        else if (active is not null)
        {
            active = active with
            {
                WasActive = false,
                IdleReports = idle ? active.IdleReports + 1 : 0,
                EnergyKwh = active.WasActive ? Integrate(active, observation, lastAt) : active.EnergyKwh,
                LocationName = observation.LocationName ?? active.LocationName,
                WallboxEnergyKwh = observation.WallboxEnergyKwh ?? active.WallboxEnergyKwh,
                WallboxCost = observation.WallboxCost ?? active.WallboxCost,
                SpotCost = observation.SpotCost ?? active.SpotCost,
                StoredCost = observation.StoredCost ?? active.StoredCost,
                TariffPricePerKwh = observation.TariffPricePerKwh ?? active.TariffPricePerKwh,
                CurrencySymbol = observation.CurrencySymbol ?? active.CurrencySymbol,
                Note = observation.Note ?? active.Note,
                OverstayFee = observation.OverstayFee ?? active.OverstayFee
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

        command.CommandText = $"""
            SELECT id, payload FROM history_records
            WHERE {ScopeFilter} AND kind = $kind
            """;
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
        var rewrites = new List<(long Id, string Payload)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (MergeSessionMetadata(reader.GetString(1), sessionId, metadata) is { } payload)
                {
                    rewrites.Add((reader.GetInt64(0), payload));
                }
            }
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

    private static double? Integrate(ActiveCharge active, ChargingObservation observation, DateTimeOffset lastAt)
    {
        var elapsed = observation.At - lastAt;
        return active.EnergyKwh is { } total && elapsed <= TimeSpan.FromMinutes(15)
            && active.LastPowerWatts is { } previousWatts && observation.PowerWatts is { } watts
            ? total + (previousWatts + watts) / 2_000 * elapsed.TotalHours : null;
    }
}
