namespace Hisingen.Domain;

/// <summary>
/// Pure battery-to-bar arithmetic for the taskbar charging indicator. Missing, non-finite or
/// out-of-range targets are unknown, not "fully charged"; clamped readings still map into 0..100.
/// </summary>
public readonly record struct ChargingProgress(int Percent, bool IsActive);

public static class TaskbarProgressMapping
{
    /// <summary>Maps one value against a maximum to a whole percentage; non-positive max is unknown.</summary>
    public static int MapPercent(int value, int max)
    {
        if (max <= 0)
        {
            return 0;
        }

        var clamped = Math.Clamp(value, 0, max);
        return (int)Math.Round(clamped * 100.0 / max, MidpointRounding.AwayFromZero);
    }

    /// <summary>Maps a battery reading and its charge target to 0..100, or to an inactive result.</summary>
    public static ChargingProgress FromReadings(double? batteryPercent, double? targetPercent)
    {
        if (batteryPercent is not double battery || targetPercent is not double target
            || double.IsNaN(battery) || double.IsNaN(target)
            || double.IsInfinity(battery) || double.IsInfinity(target)
            || target <= 0 || target > 100)
        {
            return new ChargingProgress(0, false);
        }

        var reading = (int)Math.Round(Math.Clamp(battery, 0, 100), MidpointRounding.AwayFromZero);
        var goal = (int)Math.Round(Math.Clamp(target, 0, 100), MidpointRounding.AwayFromZero);
        return new ChargingProgress(MapPercent(reading, goal), true);
    }
}
