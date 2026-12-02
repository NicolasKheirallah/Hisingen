namespace Hisingen.Persistence.Refresh;

public static class VehicleRefreshInterval
{
    /// <summary>The offline/asleep cadence shared with the scheduler's availability policy.</summary>
    public static readonly TimeSpan OfflineInterval = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Two minutes while charging or climatising, ten minutes otherwise, and thirty minutes while
    /// offline. These are the same cadences <see cref="RefreshCadence"/> uses for a healthy vehicle.
    /// </summary>
    public static TimeSpan For(SessionRefreshResult result) => result.IsOffline
        ? OfflineInterval
        : RefreshCadence.Regular(result.Tray.IsCharging, result.Tray.ClimateActive);
}
