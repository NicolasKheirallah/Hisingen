using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Refresh;

/// <summary>
/// What a cold start can show before discovery answers: the last reading cached for a car whose
/// account can still be restored. It is always marked cached, so no surface presents it as live.
/// </summary>
public static class StartupLanding
{
    public static SessionRefreshResult? Find(
        IEnumerable<TripHistoryScope> newestFirst,
        IReadOnlyList<ConnectedAccount> restorable,
        ISnapshotCache cache,
        Func<TripHistoryScope, bool> isVisible)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        ArgumentNullException.ThrowIfNull(restorable);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(isVisible);
        foreach (var scope in newestFirst)
        {
            if (!restorable.Any(account => account.AccountId == scope.AccountId
                    && string.Equals(account.Provider, scope.Provider, StringComparison.OrdinalIgnoreCase))
                || !isVisible(scope)
                || cache.Read(scope) is not { } snapshot)
            {
                continue;
            }

            var result = new SessionRefreshResult(
                scope, RefreshStatus.Stale,
                new CachedReading(RefreshStatus.Stale, snapshot, snapshot.FetchedAt, 0),
                snapshot.Missing.ToArray(), default, false, true, false);
            return result with { Powertrain = PowertrainOf(result) };
        }

        return null;
    }

    /// <summary>Only what the cached reading itself proves; used for layout until discovery answers.</summary>
    private static VehiclePowertrain PowertrainOf(SessionRefreshResult result)
    {
        var battery = VehicleReadouts.From(result).BatteryPercentage is not null;
        var fuel = result.Reading?.Snapshot is { } snapshot
            && snapshot.Values.TryGetValue(VolvoProvider.FuelLevelKey, out var level) && level is not null;
        return (battery, fuel) switch
        {
            (true, true) => VehiclePowertrain.PlugInHybrid,
            (true, false) => VehiclePowertrain.BatteryElectric,
            (false, true) => VehiclePowertrain.Combustion,
            _ => VehiclePowertrain.Unknown
        };
    }
}
