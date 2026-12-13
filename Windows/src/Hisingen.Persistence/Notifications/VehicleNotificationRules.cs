using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;

namespace Hisingen.Persistence.Notifications;

/// <summary>
/// Everything a notification rule may consult beyond the two readings. Thresholds are supplied by
/// the Settings controls; sustained conditions are measured by the host; provider data that is not
/// a single number travels here already decoded. A missing value is unknown and never triggers.
/// </summary>
public sealed record VehicleNotificationContext
{
    public int LowBatteryThreshold { get; init; } = 20;
    public int PluginThreshold { get; init; } = 40;
    public int OpeningsDelayMinutes { get; init; } = 15;
    public int EveningStartHour { get; init; } = 21;
    public bool PrivateDetails { get; init; }
    public bool HasElectricRange { get; init; } = true;

    /// <summary>How long the current reading has shown an opening open or ajar.</summary>
    public TimeSpan OpeningsOpenFor { get; init; }

    /// <summary>True once this opening episode has produced a banner; cleared when it closes.</summary>
    public bool OpeningsNotified { get; init; }

    /// <summary>How long the current reading has shown active charging below 2 kW.</summary>
    public TimeSpan SlowChargingFor { get; init; }

    /// <summary>True once this slow-charging episode has produced a banner; cleared when it ends.</summary>
    public bool SlowChargingNotified { get; init; }

    public string? SoftwareState { get; init; }
    public string? PreviousSoftwareState { get; init; }
    public string? SoftwareVersion { get; init; }
    public Service? Service { get; init; }
    public bool ServiceWasDue { get; init; }

    /// <summary>The reader's distance unit for service-distance copy.</summary>
    public DistanceUnit DistanceUnit { get; init; } = DistanceUnit.Kilometers;

    /// <summary>Weather code from the same reading window, when weather sharing is allowed.</summary>
    public int? WeatherCode { get; init; }
    public int? PreviousWeatherCode { get; init; }

    /// <summary>The reader's home-zone hour for this reading and the previous one.</summary>
    public int? LocalHour { get; init; }
    public int? PreviousLocalHour { get; init; }

    public NotificationLocalizer? Localize { get; init; }
}

/// <summary>
/// Pure edge-triggered rules that compare the previous and current vehicle reading and return
/// notification candidates. Candidates are not filtered by preferences or quiet hours; the caller
/// passes them through the publish policy, which applies the master switch, mute, quiet hours and
/// the once-per-day latch.
/// </summary>
/// <remarks>
/// A key that is missing or non-finite is unknown and never triggers. The first reading never
/// triggers an edge, but a service countdown already inside its threshold can still be reported.
/// Titles and bodies never contain the VIN or coordinates. The caller supplies the VIN only as
/// <paramref name="vehicleId"/>, which travels in <see cref="NotificationDraft.VehicleId"/>.
/// </remarks>
public static class VehicleNotificationRules
{
    public const string BatteryKey = "battery";
    public const string ChargingPowerKey = "chargingPowerWatts";
    public const string TargetSocKey = "targetSoc";
    private const string VolvoTargetKey = "targetChargeLevelPercent";
    private const string VolvoBatteryKey = "batteryChargeLevelPercent";

    public const int MinimumLowBatteryThreshold = 5;
    public const int MaximumLowBatteryThreshold = 50;
    public const int MinimumPluginThreshold = 10;
    public const int MaximumPluginThreshold = 80;
    public const int MinimumOpeningsDelayMinutes = 5;
    public const int MaximumOpeningsDelayMinutes = 60;
    public const int MinimumEveningStartHour = 18;
    public const int MaximumEveningStartHour = 23;

    public static readonly TimeSpan SlowChargingWindow = TimeSpan.FromMinutes(15);
    private const int MorningHour = 6;

    private const double SlowChargingWatts = 2_000;

    // Mirrors VehicleState.isComplete: without a reported target, a battery at 99.5% or more is full.
    private const double FallbackFullChargePercentage = 99.5;
    private const double TargetTolerancePercentage = 0.5;

    /// <summary>
    /// Returns the notification candidates for one transition between two readings.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> Evaluate(
        ReadingSnapshot? previous,
        ReadingSnapshot current,
        string vehicleId,
        int lowBatteryThreshold,
        bool privateDetails) =>
        Evaluate(previous, current, vehicleId, new VehicleNotificationContext
        {
            LowBatteryThreshold = lowBatteryThreshold,
            PrivateDetails = privateDetails
        });

    public static IReadOnlyList<NotificationDraft> Evaluate(
        ReadingSnapshot? previous,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        ArgumentNullException.ThrowIfNull(context);

        var copy = NotificationCopy.OrEnglish(context.Localize);
        var drafts = new List<NotificationDraft>(capacity: 8);
        AddServiceDue(drafts, current, vehicleId, context, copy);
        if (previous is not { } before)
        {
            return drafts;
        }

        var threshold = Math.Clamp(
            context.LowBatteryThreshold, MinimumLowBatteryThreshold, MaximumLowBatteryThreshold);
        var wasCharging = IsCharging(before);
        var isCharging = IsCharging(current);
        var beforeState = VehicleReadouts.ChargingStateOf(before);
        var currentState = VehicleReadouts.ChargingStateOf(current);
        var battery = Battery(current);
        var previousBattery = Battery(before);

        if (wasCharging == false && isCharging == true)
        {
            var body = context.PrivateDetails || battery is not { } level
                ? copy("Notification.ChargingStartedBodyPrivate", "Started charging.")
                : Format(copy, "Notification.ChargingStartedBody",
                    "Started charging at {0}.", Percent(level));
            drafts.Add(Draft(
                NotificationKind.ChargingStarted,
                copy("Settings.Notifications.ChargingStarted", "Charging started"),
                body,
                vehicleId));
        }

        if (wasCharging == true && isCharging == false && battery is { } full
            && IsFullyCharged(current, full))
        {
            var body = context.PrivateDetails
                ? copy("Notification.ChargingCompleteBodyPrivate", "Finished charging.")
                : Format(copy, "Notification.ChargingCompleteBody",
                    "Finished charging at {0}.", Percent(full));
            drafts.Add(Draft(
                NotificationKind.ChargingComplete,
                copy("Settings.Notifications.ChargingComplete", "Charging complete"),
                body,
                vehicleId));
        }

        if (currentState == DomainChargingState.Fault && beforeState != DomainChargingState.Fault)
        {
            drafts.Add(Draft(
                NotificationKind.ChargingProblem,
                copy("Settings.Notifications.ChargingProblem", "Charging problem"),
                copy("Notification.ChargingProblemBody", "The vehicle reported a charging fault."),
                vehicleId));
        }

        if (battery is { } low && previousBattery is { } priorLow
            && priorLow > threshold && low <= threshold && isCharging == false)
        {
            var body = context.PrivateDetails
                ? copy("Notification.LowBatteryBodyPrivate", "Battery is low.")
                : Format(copy, "Notification.LowBatteryBody",
                    "Battery is low at {0}.", Percent(low));
            drafts.Add(Draft(
                NotificationKind.LowBattery,
                copy("Settings.Notifications.LowBattery", "Low battery"),
                body,
                vehicleId));
        }

        AddPluginReminder(drafts, before, current, battery, isCharging, vehicleId, context, copy);
        AddSoftwareUpdate(drafts, before, current, vehicleId, context, copy);
        AddVehicleWarnings(drafts, before, current, vehicleId, copy);
        AddOpenings(drafts, current, vehicleId, context, copy);
        AddSlowCharging(drafts, current, vehicleId, context, copy);
        AddRain(drafts, current, vehicleId, context, copy);
        AddEveningUnlocked(drafts, before, current, vehicleId, context, copy);
        AddChargerConnection(drafts, before, current, battery, vehicleId, context, copy);
        AddClimateChange(drafts, before, current, vehicleId, copy);
        return drafts;
    }

    /// <summary>The offline notice. Its publisher keeps one banner per outage episode.</summary>
    public static NotificationDraft StaleTelemetry(
        string vehicleId, NotificationLocalizer? localize = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        var copy = NotificationCopy.OrEnglish(localize);
        return Draft(
            NotificationKind.StaleTelemetry,
            copy("Settings.Notifications.Stale", "Stale vehicle data"),
            copy("Notification.StaleBody", "The vehicle's readings are temporarily unavailable."),
            vehicleId);
    }

    private static void AddPluginReminder(
        List<NotificationDraft> drafts,
        ReadingSnapshot before,
        ReadingSnapshot current,
        double? battery,
        bool? isCharging,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        if (!context.HasElectricRange)
        {
            return;
        }

        var threshold = Math.Clamp(
            context.PluginThreshold, MinimumPluginThreshold, MaximumPluginThreshold);
        var wasDue = PlugInReminderCondition(before, threshold);
        var isDue = PlugInReminderCondition(current, threshold);
        if (isDue == false || wasDue == true || battery is not { } level)
        {
            return;
        }

        if (isCharging == true)
        {
            return;
        }

        var body = context.PrivateDetails
            ? copy("Notification.PluginReminderBodyPrivate",
                "Parked and unplugged. Connect to a charger to ensure departure range.")
            : Format(copy, "Notification.PluginReminderBody",
                "Parked at {0} and unplugged. Connect to a charger to ensure departure range.",
                Percent(level));
        drafts.Add(Draft(
            NotificationKind.PluginReminder,
            copy("Settings.Notifications.PluginReminder", "Plug-in reminder"),
            body,
            vehicleId));
    }

    private static bool PlugInReminderCondition(ReadingSnapshot snapshot, int threshold) =>
        Battery(snapshot) is { } battery && battery <= threshold
        && PlugStateOf(snapshot) == PlugState.Disconnected
        && IsCharging(snapshot) is not true;

    private static void AddSoftwareUpdate(
        List<NotificationDraft> drafts,
        ReadingSnapshot before,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        var currentState = Clean(context.SoftwareState);
        var previousState = Clean(context.PreviousSoftwareState);
        var stateChanged = currentState.Length > 0
            && previousState.Length > 0
            && !string.Equals(currentState, previousState, StringComparison.OrdinalIgnoreCase);

        var warningAppeared = Flag(current, "softwareWarning") == true
            && Flag(before, "softwareWarning") != true;

        if (!stateChanged && !warningAppeared)
        {
            return;
        }

        var state = !stateChanged && warningAppeared
            ? "warning"
            : currentState.Length == 0 ? "warning" : currentState;
        var body = SoftwareBody(state, context.SoftwareVersion, copy);

        drafts.Add(Draft(
            NotificationKind.SoftwareUpdate,
            copy("Settings.Notifications.Software", "Vehicle software update"),
            body,
            vehicleId));
    }

    private static string SoftwareBody(
        string state, string? version, NotificationLocalizer copy)
    {
        if (state.Contains("fail", StringComparison.OrdinalIgnoreCase)
            || state.Contains("abort", StringComparison.OrdinalIgnoreCase))
        {
            return version is { } failedVersion
                ? Format(copy, "Notification.SoftwareFailedBody", "Update to {0} failed.", failedVersion)
                : copy("Notification.SoftwareFailedBodyGeneric",
                    "The vehicle reported that the software update failed.");
        }

        if (state.Contains("install", StringComparison.OrdinalIgnoreCase))
        {
            return version is { } installVersion
                ? Format(copy, "Notification.SoftwareInstallingBody",
                    "Installing version {0}.", installVersion)
                : copy("Notification.SoftwareInstallingBodyGeneric",
                    "The vehicle is installing a software update.");
        }

        if (state.Contains("download authorized", StringComparison.OrdinalIgnoreCase)
            || state.Contains("update announced", StringComparison.OrdinalIgnoreCase)
            || state.Contains("downloaded", StringComparison.OrdinalIgnoreCase)
            || state.Contains("deferred", StringComparison.OrdinalIgnoreCase))
        {
            return version is { } availableVersion
                ? Format(copy, "Notification.SoftwareAvailableBody",
                    "Version {0} is available.", availableVersion)
                : copy("Notification.SoftwareAvailableBodyGeneric",
                    "A vehicle software update is available.");
        }

        if (state.Contains("download", StringComparison.OrdinalIgnoreCase))
        {
            return version is { } downloadVersion
                ? Format(copy, "Notification.SoftwareDownloadingBody",
                    "Downloading version {0}.", downloadVersion)
                : copy("Notification.SoftwareDownloadingBodyGeneric",
                    "The vehicle is downloading a software update.");
        }

        if (state.Contains("scheduled", StringComparison.OrdinalIgnoreCase))
        {
            return copy("Notification.SoftwareScheduledBody",
                "The vehicle has scheduled a software update.");
        }

        if (state.Contains("up to date", StringComparison.OrdinalIgnoreCase))
        {
            return copy("Notification.SoftwareUpdatedBody",
                "The vehicle completed its software update.");
        }

        return version is { } fallbackVersion
            ? Format(copy, "Notification.SoftwareAvailableBody",
                "Version {0} is available.", fallbackVersion)
            : copy("Notification.SoftwareAvailableBodyGeneric",
                "A vehicle software update is available.");
    }

    private static void AddVehicleWarnings(
        List<NotificationDraft> drafts,
        ReadingSnapshot before,
        ReadingSnapshot current,
        string vehicleId,
        NotificationLocalizer copy)
    {
        var alarm = Flag(current, TraySignals.AlarmTriggeredKey) == true
            && Flag(before, TraySignals.AlarmTriggeredKey) != true;
        var warning = NowTelemetry.Warnings.Any(key =>
            key != TraySignals.AlarmTriggeredKey && Flag(current, key) == true && Flag(before, key) != true);
        if (!alarm && !warning)
        {
            return;
        }

        drafts.Add(Draft(
            NotificationKind.VehicleWarning,
            copy("Settings.Notifications.VehicleWarning", "Vehicle warning"),
            alarm
                ? copy("Notification.VehicleAlarmBody", "The vehicle alarm was triggered.")
                : copy("Notification.VehicleWarningBody", "The vehicle reported a warning."),
            vehicleId));
    }

    private static void AddOpenings(
        List<NotificationDraft> drafts,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        if (!HasOpenOpening(current) || context.OpeningsNotified)
        {
            return;
        }

        var delay = Math.Clamp(context.OpeningsDelayMinutes,
            MinimumOpeningsDelayMinutes, MaximumOpeningsDelayMinutes);
        if (context.OpeningsOpenFor < TimeSpan.FromMinutes(delay))
        {
            return;
        }

        drafts.Add(Draft(
            NotificationKind.OpeningsLeftOpen,
            copy("Settings.Notifications.Openings", "Doors or windows left open"),
            copy("Notification.OpeningsBody", "A door or window has been left open."),
            vehicleId));
    }

    private static void AddSlowCharging(
        List<NotificationDraft> drafts,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        if (context.SlowChargingNotified
            || IsCharging(current) is not true
            || Value(current, ChargingPowerKey) is not { } watts
            || watts <= 0 || watts >= SlowChargingWatts
            || context.SlowChargingFor < SlowChargingWindow)
        {
            return;
        }

        var body = context.PrivateDetails
            ? copy("Notification.SlowChargingBodyPrivate", "Charging power is unusually low.")
            : Format(copy, "Notification.SlowChargingBody",
                "Charging power is {0} kW.", (watts / 1000d).ToString(
                    "0.#", CultureInfo.CurrentCulture));
        drafts.Add(Draft(
            NotificationKind.SlowCharging,
            copy("Settings.Notifications.SlowCharging", "Slow charging"),
            body,
            vehicleId));
    }

    private static void AddRain(
        List<NotificationDraft> drafts,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        if (!HasOpenWindow(current) || context.WeatherCode is not { } code
            || !IsPrecipitation(code)
            || context.PreviousWeatherCode is { } previous && IsPrecipitation(previous))
        {
            return;
        }

        drafts.Add(Draft(
            NotificationKind.RainWithWindows,
            copy("Settings.Notifications.Rain", "Rain with windows open"),
            copy("Notification.RainWithWindowsBody",
                "Rain was detected near the vehicle while a window is open."),
            vehicleId));
    }

    private static void AddEveningUnlocked(
        List<NotificationDraft> drafts,
        ReadingSnapshot before,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        var start = Math.Clamp(
            context.EveningStartHour, MinimumEveningStartHour, MaximumEveningStartHour);
        var currentHour = context.LocalHour;
        var previousHour = context.PreviousLocalHour;
        if (currentHour is not { } hour || previousHour is not { } priorHour)
        {
            return;
        }

        var isUnlocked = Flag(current, NowTelemetry.Locked) == false;
        var wasUnlocked = Flag(before, NowTelemetry.Locked) == false;
        var isEveningNow = isUnlocked && IsEvening(hour, start);
        var wasEveningBefore = wasUnlocked && IsEvening(priorHour, start);
        if (!isEveningNow || wasEveningBefore)
        {
            return;
        }

        var body = context.PrivateDetails
            ? copy("Notification.EveningUnlockedBodyPrivate", "Parked and currently unlocked.")
            : copy("Notification.EveningUnlockedBody",
                "The vehicle is parked and currently unlocked.");
        drafts.Add(Draft(
            NotificationKind.EveningUnlocked,
            copy("Settings.Notifications.EveningUnlocked", "Unlocked in the evening"),
            body,
            vehicleId));
    }

    private static void AddChargerConnection(
        List<NotificationDraft> drafts,
        ReadingSnapshot before,
        ReadingSnapshot current,
        double? battery,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        var was = PlugStateOf(before);
        var now = PlugStateOf(current);
        if (was == now || was == PlugState.Unknown || now == PlugState.Unknown)
        {
            return;
        }

        var connected = now == PlugState.Connected && was == PlugState.Disconnected;
        var disconnected = now == PlugState.Disconnected && was == PlugState.Connected;
        if (!connected && !disconnected)
        {
            return;
        }

        var body = connected
            ? context.PrivateDetails || battery is not { } level
                ? copy("Notification.CableConnectedBody", "Charging cable connected.")
                : Format(copy, "Notification.CableConnectedBodyBattery",
                    "Charging cable connected at {0}.", Percent(level))
            : copy("Notification.CableDisconnectedBody", "Charging cable disconnected.");
        drafts.Add(Draft(
            NotificationKind.ChargerConnection,
            copy("Settings.Notifications.ChargerConnection", "Charger connection"),
            body,
            vehicleId));
    }

    private static void AddClimateChange(
        List<NotificationDraft> drafts,
        ReadingSnapshot before,
        ReadingSnapshot current,
        string vehicleId,
        NotificationLocalizer copy)
    {
        var wasActive = TraySignals.From(before).ClimateActive;
        var isActive = TraySignals.From(current).ClimateActive;
        if (wasActive == isActive)
        {
            return;
        }

        drafts.Add(Draft(
            NotificationKind.ClimateChange,
            copy("Settings.Notifications.Climate", "Climate change"),
            isActive
                ? copy("Notification.ClimateStartedBody", "Cabin climate started.")
                : copy("Notification.ClimateStoppedBody", "Cabin climate stopped."),
            vehicleId));
    }

    private static void AddServiceDue(
        List<NotificationDraft> drafts,
        ReadingSnapshot current,
        string vehicleId,
        VehicleNotificationContext context,
        NotificationLocalizer copy)
    {
        var due = ServiceDueSoon(current, context.Service);
        if (!due || context.ServiceWasDue)
        {
            return;
        }

        var details = new List<string>();
        if (context.Service?.DaysToService is { } days)
        {
            details.Add(Format(copy, "Notification.ServiceDays", "{0} days", days));
        }

        if (context.Service?.DistanceToServiceKm is { } distance)
        {
            var format = new FormatPolicy(
                LocaleCatalog.Resolve(CultureInfo.CurrentUICulture.Name),
                DistanceUnit: context.DistanceUnit);
            details.Add(Format(copy, "Notification.ServiceDistance", "{0}",
                format.FormatDistance(distance, 0)));
        }

        var body = context.PrivateDetails || details.Count == 0
            ? copy("Notification.ServiceDueBody", "Service is due soon.")
            : string.Join(" · ", details);
        drafts.Add(Draft(
            NotificationKind.ServiceDue,
            copy("Settings.Notifications.ServiceDue", "Service due"),
            body,
            vehicleId));
    }

    private static bool ServiceDueSoon(ReadingSnapshot current, Service? service) =>
        Flag(current, "serviceWarning") == true
        || service?.DaysToService is <= 30
        || service?.DistanceToServiceKm is <= 1_000;

    public static bool IsServiceDueSoon(ReadingSnapshot current, Service? service) =>
        ServiceDueSoon(current, service);

    private static bool IsEvening(int hour, int startHour) =>
        hour >= startHour || hour < MorningHour;

    private static NotificationDraft Draft(
        NotificationKind kind, string title, string body, string vehicleId) =>
        new(kind, title, body, NotificationPolicy.IsUrgent(kind), vehicleId);

    private static bool IsFullyCharged(ReadingSnapshot snapshot, double battery)
    {
        // Polestar and Volvo report the target under different keys.
        var target = Value(snapshot, TargetSocKey) ?? Value(snapshot, VolvoTargetKey);
        var floor = target is { } reported
            ? reported - TargetTolerancePercentage
            : FallbackFullChargePercentage;
        return battery >= floor;
    }

    private static double? Battery(ReadingSnapshot snapshot) =>
        Value(snapshot, BatteryKey) ?? Value(snapshot, VolvoBatteryKey);

    /// <summary>True or false when charging power is known; null when it is missing.</summary>
    private static bool? IsCharging(ReadingSnapshot snapshot)
    {
        if (Value(snapshot, ChargingPowerKey) is not { } watts)
        {
            return null;
        }

        return watts > 0;
    }

    private static bool HasOpenOpening(ReadingSnapshot snapshot) =>
        NowTelemetry.Openings.Any(opening => NowTelemetry.Opening(snapshot, opening)
            is DomainOpeningState.Open or DomainOpeningState.Ajar);

    private static bool HasOpenWindow(ReadingSnapshot snapshot) =>
        NowTelemetry.Openings.Where(opening => opening.Contains("Window", StringComparison.Ordinal)
                || opening.Equals("sunroof", StringComparison.OrdinalIgnoreCase))
            .Any(opening => NowTelemetry.Opening(snapshot, opening)
                is DomainOpeningState.Open or DomainOpeningState.Ajar);

    private static bool IsPrecipitation(int code) =>
        code is >= 51 and <= 67 or >= 71 and <= 77 or >= 80 and <= 86 or >= 95 and <= 99;

    private static PlugState PlugStateOf(ReadingSnapshot snapshot)
    {
        if (Value(snapshot, NowTelemetry.ChargerConnection) is { } connection)
        {
            return connection switch
            {
                (double)DomainChargerConnection.Connected => PlugState.Connected,
                (double)DomainChargerConnection.Disconnected => PlugState.Disconnected,
                (double)DomainChargerConnection.Fault => PlugState.Fault,
                _ => PlugState.Unknown
            };
        }

        return Value(snapshot, TraySignals.PluggedInKey) switch
        {
            1d => PlugState.Connected,
            0d => PlugState.Disconnected,
            _ => PlugState.Unknown
        };
    }

    private static bool? Flag(ReadingSnapshot snapshot, string key) => Value(snapshot, key) switch
    {
        1d => true,
        0d => false,
        _ => null
    };

    /// <summary>The numeric reading, or null when it is missing, absent or non-finite.</summary>
    private static double? Value(ReadingSnapshot snapshot, string key)
    {
        if (snapshot.Missing.Contains(key))
        {
            return null;
        }

        if (!snapshot.Values.TryGetValue(key, out var value) || value is not { } number)
        {
            return null;
        }

        return double.IsFinite(number) ? number : null;
    }

    private static string Percent(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static string Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : value.Trim();

    private static string Format(
        NotificationLocalizer localize, string key, string fallback, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, localize(key, fallback), arguments);

    private enum PlugState
    {
        Unknown,
        Connected,
        Disconnected,
        Fault
    }
}
