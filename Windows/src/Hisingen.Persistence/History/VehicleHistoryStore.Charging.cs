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
    double? VoltageVolts = null);

public sealed partial class VehicleHistoryStore
{
    private sealed record ActiveCharge(
        string Id, DateTimeOffset StartedAt, DateTimeOffset LastActiveAt, bool WasActive,
        double? LastPowerWatts, double? EnergyKwh, int IdleReports);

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
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(new
            {
                id = previous.Id,
                startedAt = previous.StartedAt,
                endedAt,
                energyKwh = endEstimate,
                energyKwhKnown = endEstimate is not null,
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
                    true, observation.PowerWatts, 0, 0);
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
                        ? Integrate(active, observation, lastAt) : active.EnergyKwh
                };
            }
        }
        else if (active is not null)
        {
            active = active with
            {
                WasActive = false,
                IdleReports = idle ? active.IdleReports + 1 : 0,
                EnergyKwh = active.WasActive ? Integrate(active, observation, lastAt) : active.EnergyKwh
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

    private static double? Integrate(ActiveCharge active, ChargingObservation observation, DateTimeOffset lastAt)
    {
        var elapsed = observation.At - lastAt;
        return active.EnergyKwh is { } total && elapsed <= TimeSpan.FromMinutes(15)
            && active.LastPowerWatts is { } previousWatts && observation.PowerWatts is { } watts
            ? total + (previousWatts + watts) / 2_000 * elapsed.TotalHours : null;
    }
}
