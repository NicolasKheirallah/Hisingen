namespace Hisingen.Domain;

/// <summary>
/// Remembers the last tray signals the host reported and the charging-to-idle transition they
/// imply. Window activation, show and hide re-evaluate the tray without new signals; they must
/// get the same answer back rather than a resting car or an invented charging completion.
/// </summary>
public sealed class TrayStatusTracker
{
    private TrayStatusInputs last;
    private bool wasCharging;
    private DateTimeOffset? chargingCompletedAt;
    private string? vehicleId;

    /// <summary>Records fresh signals and returns the status they resolve to at <paramref name="now"/>.</summary>
    public TrayStatus Update(TrayStatusInputs inputs, DateTimeOffset now, string? selectedVehicleId = null)
    {
        if (!string.Equals(vehicleId, selectedVehicleId, StringComparison.Ordinal))
        {
            vehicleId = selectedVehicleId;
            wasCharging = false;
            chargingCompletedAt = null;
        }

        if (inputs.Offline)
        {
            // An outage breaks the sequence of observations needed to infer a completion.
            wasCharging = false;
            chargingCompletedAt = null;
        }
        else if (inputs.IsCharging)
        {
            wasCharging = true;
            chargingCompletedAt = null;
        }
        else if (inputs.ChargingUnconfirmed)
        {
            // Still waiting for evidence either way: keep wasCharging so a later stop counts.
            chargingCompletedAt = null;
        }
        else if (wasCharging)
        {
            wasCharging = false;
            chargingCompletedAt = now;
        }

        last = inputs;
        return Current(now);
    }

    /// <summary>The status for the last recorded signals; only the completion dwell can age.</summary>
    public TrayStatus Current(DateTimeOffset now) =>
        TrayStatusResolver.Resolve(
            last with { ChargingCompletedAt = last.ChargingCompletedAt ?? chargingCompletedAt },
            now);

    public DateTimeOffset? NextChange(DateTimeOffset now)
    {
        var completionExpiry = (last.ChargingCompletedAt ?? chargingCompletedAt)
            + TrayStatusResolver.ChargingCompleteDwell;
        var commandExpiry = last.RemoteOperationUntil;
        if (completionExpiry > now && (!(commandExpiry > now) || completionExpiry < commandExpiry))
        {
            return completionExpiry;
        }

        return commandExpiry > now ? commandExpiry : null;
    }
}
