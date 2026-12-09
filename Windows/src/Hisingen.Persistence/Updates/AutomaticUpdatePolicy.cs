using Hisingen.Persistence.Release;

namespace Hisingen.Persistence.Updates;

/// <summary>Stored interval values shared by the settings surface and the automatic checker.</summary>
public static class UpdateCheckIntervals
{
    public const string DefaultKey = "daily";

    public static TimeSpan Duration(string? key) => key switch
    {
        "hour" => TimeSpan.FromHours(1),
        "six_hours" => TimeSpan.FromHours(6),
        "weekly" => TimeSpan.FromDays(7),
        "monthly" => TimeSpan.FromDays(30),
        "manual" => Timeout.InfiniteTimeSpan,
        _ => TimeSpan.FromDays(1)
    };

    /// <summary>Canonicalizes a stored value. Unknown and manual values never schedule a timer.</summary>
    public static string Normalize(string? key) => key switch
    {
        "hour" => "hour",
        "six_hours" => "six_hours",
        "daily" => "daily",
        "weekly" => "weekly",
        "monthly" => "monthly",
        "manual" => "manual",
        _ => DefaultKey
    };

    public static bool IsManual(string? key) =>
        string.Equals(Normalize(key), "manual", StringComparison.Ordinal);
}

/// <summary>What the automatic checker should do at one tick.</summary>
public readonly record struct AutomaticUpdateDecision(
    bool Check,
    bool Install,
    DateTimeOffset? NextCheckAt,
    string Reason)
{
    public bool IsNoOp => !Check && !Install;
}

/// <summary>
/// Pure policy for the automatic update tick. It never opens a channel itself; the caller supplies
/// the updater availability and the stored preferences, so fixture and unpackaged runs share the
/// same no-op answer as a disabled preference.
/// </summary>
public static class AutomaticUpdatePolicy
{
    public static AutomaticUpdateDecision Decide(
        bool updaterAvailable,
        bool featureEnabled,
        bool automaticallyCheck,
        bool automaticallyDownload,
        bool environmentAllows,
        bool suspended,
        bool checkInFlight,
        bool installInFlight,
        WindowsUpdateState state,
        DateTimeOffset? lastCompletedCheck,
        DateTimeOffset now,
        string? intervalKey)
    {
        if (!environmentAllows)
        {
            return NoOp("This build does not run automatic update checks.");
        }

        if (!updaterAvailable)
        {
            return NoOp("No packaged update channel is installed.");
        }

        if (!featureEnabled)
        {
            return NoOp("Update checks are turned off in Settings.");
        }

        if (!automaticallyCheck)
        {
            return NoOp("Automatic update checks are turned off.");
        }

        if (suspended)
        {
            return NoOp("The device is suspended.");
        }

        if (checkInFlight || installInFlight)
        {
            return NoOp("An update task is already running.");
        }

        if (state is WindowsUpdateState.Installing or WindowsUpdateState.Submitted)
        {
            // Handing a second download to the package manager would duplicate the first one.
            return NoOp("An update is already being installed.");
        }

        if (automaticallyDownload && state is WindowsUpdateState.UpdateAvailable
            or WindowsUpdateState.Deferred)
        {
            return new AutomaticUpdateDecision(
                false, true, null, "An available update may be installed automatically.");
        }

        if (UpdateCheckIntervals.IsManual(intervalKey))
        {
            return NoOp("Update checks are manual only.");
        }

        var interval = UpdateCheckIntervals.Duration(intervalKey);
        var next = lastCompletedCheck is { } completed ? completed + interval : (DateTimeOffset?)null;
        if (next is { } due && now < due)
        {
            return new AutomaticUpdateDecision(
                false, false, due, "The next update check is not due yet.");
        }

        return new AutomaticUpdateDecision(true, false, null, "An update check is due.");
    }

    private static AutomaticUpdateDecision NoOp(string reason) =>
        new(false, false, null, reason);
}
