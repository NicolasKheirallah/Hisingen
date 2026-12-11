using System.Globalization;

namespace Hisingen.Domain;

/// <summary>
/// The feature switches read by the Now cards and quick controls. Raw values are the persisted
/// identifiers from the source app; a switch is a permission, not evidence that a reading exists.
/// </summary>
public enum NowFeatureFlag
{
    VehicleImage = 1,
    ChargingDetails = 2,
    VehicleHealth = 3,
    ExteriorStatus = 4,
    TyreAndWarnings = 5,
    VehicleWeather = 6,
    VehicleLocation = 7,
    ChargingSchedule = 8,
    SmartChargingPlanner = 9,
    RemoteClimate = 10,
    RemotePreCleaning = 11,
    RemoteCharging = 12,
    RemoteLocks = 13,
    RemoteWindows = 14,
    RemoteHonkFlash = 15
}

/// <summary>Capabilities a vehicle must report before a command card is offered.</summary>
public enum NowCapability
{
    ChargeTarget = 1,
    ChargingCurrentLimit = 2,
    PreCleaning = 3,
    Windows = 4,
    HonkAndFlash = 5
}

/// <summary>The twelve cards that can be placed on the Now tab.</summary>
public enum NowCardKind
{
    Hero = 1,
    Receipts = 2,
    Attention = 3,
    Exceptions = 4,
    Weather = 5,
    Charging = 6,
    HomeCharger = 7,
    FuelEngine = 8,
    Readiness = 9,
    Openings = 10,
    Tyres = 11,
    Location = 12
}

/// <summary>Why a placed card can or cannot draw on this vehicle.</summary>
public enum NowCardAvailability
{
    Drawable,
    SwitchedOff,
    NotReported,
    NotSupported,
    NotSignedIn
}

/// <summary>The drivetrain and per-card support of the currently selected vehicle.</summary>
public readonly record struct NowVehicleContext(
    bool HasSelectedVehicle,
    VehiclePowertrain Powertrain,
    bool SupportsWeather = false,
    bool SupportsOpenings = false,
    bool SupportsTyres = false,
    bool SupportsLocation = false,
    bool SupportsHomeCharger = false)
{
    public bool HasElectricRange => Powertrain is VehiclePowertrain.BatteryElectric
        or VehiclePowertrain.PlugInHybrid or VehiclePowertrain.MildHybrid;

    public bool HasCombustionEngine => Powertrain is VehiclePowertrain.Combustion
        or VehiclePowertrain.PlugInHybrid or VehiclePowertrain.MildHybrid;
}

/// <summary>
/// Which readings the snapshot actually contains. These are presence facts, not numbers: an
/// absent, cached or unknown reading stays false, so a card never turns "no data" into a zero.
/// </summary>
public readonly record struct NowCardTelemetry(
    bool HasIdentity = false,
    bool HasReceipts = false,
    bool HasAttention = false,
    bool HasExceptions = false,
    bool HasWeather = false,
    bool HasCharging = false,
    bool HasHomeChargerData = false,
    bool HasFuelOrEngine = false,
    bool HasReadiness = false,
    bool HasOpenings = false,
    bool HasTyres = false,
    bool HasLocation = false);

/// <summary>The inputs placement availability reads, all captured at one instant.</summary>
public readonly record struct NowPlacementContext(
    NowVehicleContext? Vehicle,
    NowCardTelemetry Telemetry,
    bool HomeChargerSignedIn = false);

/// <summary>Stable catalog identifiers and permission checks for the Now cards.</summary>
public static class NowCardPresentation
{
    public static string StableId(this NowCardKind kind) => kind switch
    {
        NowCardKind.Hero => "vehicle-hero",
        NowCardKind.Receipts => "vehicle-receipts",
        NowCardKind.Attention => "vehicle-attention",
        NowCardKind.Exceptions => "vehicle-exceptions",
        NowCardKind.Weather => "vehicle-weather",
        NowCardKind.Charging => "vehicle-charging",
        NowCardKind.HomeCharger => "vehicle-home-charger",
        NowCardKind.FuelEngine => "vehicle-fuel-engine",
        NowCardKind.Readiness => "vehicle-readiness",
        NowCardKind.Openings => "vehicle-openings",
        NowCardKind.Tyres => "vehicle-tyres",
        NowCardKind.Location => "vehicle-location",
        _ => string.Empty
    };

    public static NowFeatureFlag? Feature(this NowCardKind kind) => kind switch
    {
        NowCardKind.Hero => NowFeatureFlag.VehicleImage,
        NowCardKind.Weather => NowFeatureFlag.VehicleWeather,
        NowCardKind.Charging => NowFeatureFlag.ChargingDetails,
        NowCardKind.Openings => NowFeatureFlag.ExteriorStatus,
        NowCardKind.Tyres => NowFeatureFlag.TyreAndWarnings,
        NowCardKind.Location => NowFeatureFlag.VehicleLocation,
        _ => null
    };

    public static NowCardAvailability PlacementAvailability(
        this NowCardKind kind,
        IReadOnlySet<NowFeatureFlag> enabledFeatures,
        NowPlacementContext context)
    {
        ArgumentNullException.ThrowIfNull(enabledFeatures);

        // The charger login is a service permission, checked before anything the car reports.
        if (kind == NowCardKind.HomeCharger && !context.HomeChargerSignedIn)
        {
            return NowCardAvailability.NotSignedIn;
        }

        if (kind.Feature() is { } feature && !enabledFeatures.Contains(feature))
        {
            return NowCardAvailability.SwitchedOff;
        }

        if (context.Vehicle is not { } vehicle || !vehicle.HasSelectedVehicle)
        {
            return NowCardAvailability.NotReported;
        }

        var telemetry = context.Telemetry;
        switch (kind)
        {
            case NowCardKind.Hero:
                return Present(telemetry.HasIdentity);
            case NowCardKind.Receipts:
                return Present(telemetry.HasReceipts);
            case NowCardKind.Attention:
                return Present(telemetry.HasAttention);
            case NowCardKind.Exceptions:
                return Present(telemetry.HasExceptions);
            case NowCardKind.Weather:
                return vehicle.SupportsWeather ? Present(telemetry.HasWeather) : NowCardAvailability.NotSupported;
            case NowCardKind.Charging:
                return vehicle.HasElectricRange ? Present(telemetry.HasCharging) : NowCardAvailability.NotSupported;
            case NowCardKind.HomeCharger:
                return vehicle.SupportsHomeCharger
                    ? Present(telemetry.HasHomeChargerData)
                    : NowCardAvailability.NotSupported;
            case NowCardKind.FuelEngine:
                return vehicle.HasCombustionEngine
                    ? Present(telemetry.HasFuelOrEngine)
                    : NowCardAvailability.NotSupported;
            case NowCardKind.Readiness:
                if (!vehicle.HasElectricRange)
                {
                    return NowCardAvailability.NotSupported;
                }

                // Readiness reads either health or exterior status; neither alone owns the card.
                if (!enabledFeatures.Contains(NowFeatureFlag.VehicleHealth)
                    && !enabledFeatures.Contains(NowFeatureFlag.ExteriorStatus))
                {
                    return NowCardAvailability.SwitchedOff;
                }

                return Present(telemetry.HasReadiness);
            case NowCardKind.Openings:
                return vehicle.SupportsOpenings ? Present(telemetry.HasOpenings) : NowCardAvailability.NotSupported;
            case NowCardKind.Tyres:
                return vehicle.SupportsTyres ? Present(telemetry.HasTyres) : NowCardAvailability.NotSupported;
            case NowCardKind.Location:
                return vehicle.SupportsLocation ? Present(telemetry.HasLocation) : NowCardAvailability.NotSupported;
            default:
                return NowCardAvailability.NotReported;
        }
    }

    private static NowCardAvailability Present(bool hasReading) =>
        hasReading ? NowCardAvailability.Drawable : NowCardAvailability.NotReported;
}

/// <summary>A control card that can be placed under the car on Now.</summary>
public enum NowQuickControl
{
    Locks = 1,
    Climate = 2,
    Charging = 3,
    ChargeLimit = 4,
    CurrentLimit = 5,
    AirCleaning = 6,
    Windows = 7,
    Locate = 8,
    Tailgate = 9
}

/// <summary>
/// The reader's saved control list and its gating. Locks and climate are car states a reader
/// expects even with remote commands off, and charging is a state wherever the car has an
/// electric range; every other card would only fail after the tap.
/// </summary>
public static class NowQuickControls
{
    public static IReadOnlyList<NowQuickControl> Defaults { get; } =
        new[] { NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging };

    /// <summary>Canonical ordering used by the settings list and the fixed display order.</summary>
    public static IReadOnlyList<NowQuickControl> All { get; } =
        new[]
        {
            NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging,
            NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit, NowQuickControl.AirCleaning,
            NowQuickControl.Windows, NowQuickControl.Locate, NowQuickControl.Tailgate
        };

    public static IReadOnlyList<NowQuickControl> AllCases => All;

    public static string RawValue(this NowQuickControl control) => control switch
    {
        NowQuickControl.Locks => "locks",
        NowQuickControl.Climate => "climate",
        NowQuickControl.Charging => "charging",
        NowQuickControl.ChargeLimit => "chargeLimit",
        NowQuickControl.CurrentLimit => "currentLimit",
        NowQuickControl.AirCleaning => "airCleaning",
        NowQuickControl.Windows => "windows",
        NowQuickControl.Locate => "locate",
        NowQuickControl.Tailgate => "tailgate",
        _ => string.Empty
    };

    public static NowFeatureFlag Feature(this NowQuickControl control) => control switch
    {
        NowQuickControl.Locks => NowFeatureFlag.RemoteLocks,
        NowQuickControl.Tailgate => NowFeatureFlag.RemoteLocks,
        NowQuickControl.Climate => NowFeatureFlag.RemoteClimate,
        NowQuickControl.Charging => NowFeatureFlag.RemoteCharging,
        NowQuickControl.ChargeLimit => NowFeatureFlag.RemoteCharging,
        NowQuickControl.CurrentLimit => NowFeatureFlag.RemoteCharging,
        NowQuickControl.AirCleaning => NowFeatureFlag.RemotePreCleaning,
        NowQuickControl.Windows => NowFeatureFlag.RemoteWindows,
        NowQuickControl.Locate => NowFeatureFlag.RemoteHonkFlash,
        _ => NowFeatureFlag.RemoteLocks
    };

    /// <summary>
    /// Read a stored comma-separated list. An absent key means the defaults; an empty value is an
    /// intentional empty list; names from a later version are dropped without losing the rest.
    /// </summary>
    public static IReadOnlyList<NowQuickControl> ParseStored(string? raw)
    {
        if (raw is null)
        {
            return Defaults;
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var result = new List<NowQuickControl>(parts.Length);
        foreach (var part in parts)
        {
            // Enum values start at one, so the default value is an unambiguous "unknown" result.
            var match = All.FirstOrDefault(control => string.Equals(control.RawValue(), part, StringComparison.Ordinal));
            if (match != 0)
            {
                result.Add(match);
            }
        }

        return result;
    }

    public static string Serialize(IEnumerable<NowQuickControl> controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        return string.Join(",", controls.Select(control => control.RawValue()));
    }

    /// <summary>Keep only controls the reader chose, the features allow and the car can use.</summary>
    public static IReadOnlyList<NowQuickControl> Applicable(
        IEnumerable<NowQuickControl> chosen,
        IReadOnlySet<NowFeatureFlag> enabledFeatures,
        bool hasElectricRange,
        IReadOnlySet<NowCapability> capabilities,
        bool supportsTrunkControl)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        ArgumentNullException.ThrowIfNull(capabilities);

        var result = new List<NowQuickControl>();
        foreach (var control in chosen)
        {
            if (!enabledFeatures.Contains(control.Feature()))
            {
                if (control is NowQuickControl.Locks or NowQuickControl.Climate
                    || (control == NowQuickControl.Charging && hasElectricRange))
                {
                    result.Add(control);
                }

                continue;
            }

            var usable = control switch
            {
                NowQuickControl.Locks or NowQuickControl.Climate => true,
                NowQuickControl.Charging => hasElectricRange,
                NowQuickControl.ChargeLimit => hasElectricRange && capabilities.Contains(NowCapability.ChargeTarget),
                NowQuickControl.CurrentLimit => hasElectricRange
                    && capabilities.Contains(NowCapability.ChargingCurrentLimit),
                NowQuickControl.AirCleaning => capabilities.Contains(NowCapability.PreCleaning),
                NowQuickControl.Windows => capabilities.Contains(NowCapability.Windows),
                NowQuickControl.Locate => capabilities.Contains(NowCapability.HonkAndFlash),
                NowQuickControl.Tailgate => supportsTrunkControl,
                _ => false
            };
            if (usable)
            {
                result.Add(control);
            }
        }

        return result;
    }

    /// <summary>
    /// The full control catalog in display order: the reader's chosen order first, then every
    /// remaining control in canonical order. Unlike <see cref="Applicable"/>, which decides what
    /// may act, this decides what the Now page draws, so a blocked control stays visible with its
    /// reason instead of silently vanishing. Drawing a card never makes it executable; command
    /// intents and the authority still gate every press.
    /// </summary>
    public static IReadOnlyList<NowQuickControlCatalogEntry> Catalog(
        IEnumerable<NowQuickControl> chosen,
        IReadOnlySet<NowFeatureFlag> enabledFeatures,
        bool hasElectricRange,
        IReadOnlySet<NowCapability> capabilities,
        bool supportsTrunkControl)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        ArgumentNullException.ThrowIfNull(capabilities);

        var chosenOrder = chosen.Where(All.Contains).Distinct().ToArray();
        var chosenSet = chosenOrder.ToHashSet();
        var ordered = chosenOrder.Concat(All.Where(control => !chosenSet.Contains(control))).ToArray();
        var applicable = Applicable(All, enabledFeatures, hasElectricRange, capabilities, supportsTrunkControl)
            .ToHashSet();

        return ordered.Select(control =>
        {
            var isChosen = chosenSet.Contains(control);
            var isApplicable = applicable.Contains(control);
            return new NowQuickControlCatalogEntry(control, isChosen, isApplicable,
                Describe(control, isChosen, isApplicable, enabledFeatures, hasElectricRange));
        }).ToArray();
    }

    private static NowQuickControlAvailability Describe(
        NowQuickControl control,
        bool isChosen,
        bool isApplicable,
        IReadOnlySet<NowFeatureFlag> enabledFeatures,
        bool hasElectricRange)
    {
        if (isApplicable)
        {
            return isChosen ? NowQuickControlAvailability.Available : NowQuickControlAvailability.NotChosen;
        }

        if (!isChosen)
        {
            return NowQuickControlAvailability.NotChosen;
        }

        var needsElectricRange = control is NowQuickControl.Charging
            or NowQuickControl.ChargeLimit or NowQuickControl.CurrentLimit;
        if (!hasElectricRange && needsElectricRange)
        {
            return NowQuickControlAvailability.NotSupported;
        }

        if (!enabledFeatures.Contains(control.Feature())
            && control is not (NowQuickControl.Locks or NowQuickControl.Climate)
            && !(control == NowQuickControl.Charging && hasElectricRange))
        {
            return NowQuickControlAvailability.FeatureOff;
        }

        return NowQuickControlAvailability.UnsupportedCapability;
    }
}

/// <summary>Why a catalogued quick control can act, or the reason it only draws.</summary>
public enum NowQuickControlAvailability
{
    Available = 1,
    NotChosen,
    FeatureOff,
    UnsupportedCapability,
    NotSupported
}

/// <summary>One catalogued quick control: chosen, applicable, and how the page should present it.</summary>
public readonly record struct NowQuickControlCatalogEntry(
    NowQuickControl Control,
    bool IsChosen,
    bool IsApplicable,
    NowQuickControlAvailability Availability);

/// <summary>The truthful summary verdict for a set of opening states. Unknown never reads as closed.</summary>
public enum NowOpeningsVerdict
{
    NotReported = 1,
    Open,
    PartiallyReported,
    AllClosedLocked,
    AllClosed
}

/// <summary>Counts behind the openings status line, classified from domain opening states only.</summary>
public readonly record struct NowOpeningsSummary(
    int OpenCount,
    int ClosedCount,
    int UnknownCount,
    bool? Locked)
{
    public int ReportedCount => OpenCount + ClosedCount;

    public NowOpeningsVerdict Verdict => OpenCount > 0
        ? NowOpeningsVerdict.Open
        : ReportedCount == 0
            ? NowOpeningsVerdict.NotReported
            : UnknownCount > 0
                ? NowOpeningsVerdict.PartiallyReported
                : Locked == true
                    ? NowOpeningsVerdict.AllClosedLocked
                    : NowOpeningsVerdict.AllClosed;
}

/// <summary>Opening-state classification shared by the Now card and its readiness consumers.</summary>
public static class NowOpeningsPresentation
{
    public static bool IsOpen(DomainOpeningState state) =>
        state is DomainOpeningState.Open or DomainOpeningState.Ajar;

    public static NowOpeningsSummary Summarize(
        IEnumerable<DomainOpeningState> states,
        bool? locked)
    {
        ArgumentNullException.ThrowIfNull(states);

        var open = 0;
        var closed = 0;
        var unknown = 0;
        foreach (var state in states)
        {
            if (IsOpen(state))
            {
                open++;
            }
            else if (state == DomainOpeningState.Closed)
            {
                closed++;
            }
            else
            {
                unknown++;
            }
        }

        return new NowOpeningsSummary(open, closed, unknown, locked);
    }
}

/// <summary>
/// The parking-address sharing rule: redaction always wins, then the reader's weather-location
/// consent, then the vehicle-location feature. Coordinates handed to the geocoder are rounded so
/// the lookup never carries more precision than the card displays.
/// </summary>
public static class NowLocationPrivacy
{
    public static bool CanShareAddress(
        bool redactionEnabled,
        bool locationSharingConsent,
        bool vehicleLocationFeatureEnabled) =>
        !redactionEnabled && locationSharingConsent && vehicleLocationFeatureEnabled;

    /// <summary>How long a failed lookup is remembered before it may be retried for the same bucket.</summary>
    public static readonly TimeSpan FailureRetryInterval = TimeSpan.FromMinutes(15);

    /// <summary>True while a failure at <paramref name="checkedAt"/> is still inside its retry backoff.</summary>
    public static bool FailureActive(DateTimeOffset checkedAt, DateTimeOffset now) =>
        now - checkedAt < FailureRetryInterval;

    /// <summary>
    /// The cache bucket for a rounded location: 4 decimal places, so ordinary GPS jitter between
    /// readings at the same parking spot hits the cached address instead of missing on exact 5dp.
    /// </summary>
    public static (double Latitude, double Longitude) CacheBucket(double latitude, double longitude) =>
        (Math.Round(latitude, 4), Math.Round(longitude, 4));

    public static (double Latitude, double Longitude)? RoundedLocation(double? latitude, double? longitude)
    {
        if (latitude is not { } lat || longitude is not { } lon
            || !double.IsFinite(lat) || !double.IsFinite(lon)
            || lat is < -90 or > 90 || lon is < -180 or > 180
            || (Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001))
        {
            return null;
        }

        return (Math.Round(lat, 5), Math.Round(lon, 5));
    }
}

/// <summary>
/// The compact tray selection stays smaller than the full Now control catalog. Six cards make
/// two rows in the 440 DIP flyout; unsupported cards are filtered from the live presentation.
/// </summary>
public static class TrayQuickControls
{
    public const int Maximum = 6;

    public static IReadOnlyList<NowQuickControl> Defaults { get; } =
        new[]
        {
            NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging,
            NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit, NowQuickControl.Windows
        };

    public static IReadOnlyList<NowQuickControl> ParseStored(string? raw) =>
        raw is null ? Defaults : Normalize(NowQuickControls.ParseStored(raw));

    public static IReadOnlyList<NowQuickControl> Normalize(IEnumerable<NowQuickControl> controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        return [.. controls
            .Where(control => NowQuickControls.All.Contains(control))
            .Distinct()
            .Take(Maximum)];
    }

    public static string Serialize(IEnumerable<NowQuickControl> controls) =>
        NowQuickControls.Serialize(Normalize(controls));
}

/// <summary>ISO weekdays, 1 = Monday through 7 = Sunday.</summary>
public enum PlanWeekday
{
    Monday = 1,
    Tuesday = 2,
    Wednesday = 3,
    Thursday = 4,
    Friday = 5,
    Saturday = 6,
    Sunday = 7
}

/// <summary>The schedule fields a timeline row needs, without a calendar or a vehicle.</summary>
public readonly record struct PlanSchedule(
    ScheduleKind Kind,
    string? BackendId = null,
    int? Index = null,
    int? StartHour = null,
    int? StartMinute = null,
    int? EndHour = null,
    int? EndMinute = null,
    IReadOnlyList<PlanWeekday>? Weekdays = null,
    bool IsActive = true,
    string? LocationName = null,
    DateTimeOffset? OneShotDate = null);

/// <summary>
/// Schedule timing and identity. A start hour and minute are wall-clock times in the home zone,
/// so a daily 07:30 start stays at 07:30 across a daylight saving change. Instants are UTC.
/// </summary>
public static class PlanTimeline
{
    /// <summary>
    /// The first start strictly after <paramref name="now"/>, or null when inactive. The start is
    /// read on the clock of <paramref name="zone"/> (the machine's zone when null).
    /// </summary>
    public static DateTimeOffset? NextStart(PlanSchedule schedule, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (!schedule.IsActive)
        {
            return null;
        }

        if (schedule.OneShotDate is { } once)
        {
            return once > now ? once : null;
        }

        if (schedule.StartHour is not { } hour || hour is < 0 or > 23)
        {
            return null;
        }

        var minute = schedule.StartMinute ?? 0;
        if (minute is < 0 or > 59)
        {
            return null;
        }

        var home = HomeClock.Resolve(zone);
        var today = DateOnly.FromDateTime(HomeClock.ToHome(now, home).DateTime);

        if (schedule.Weekdays is not { Count: > 0 } weekdays)
        {
            if (schedule.Kind != ScheduleKind.GlobalCharging)
            {
                return null;
            }

            // Today's start, or tomorrow's when today's has already passed.
            for (var offset = 0; offset < 2; offset++)
            {
                var daily = HomeClock.AtWallClock(today.AddDays(offset), hour, minute, home);
                if (daily > now)
                {
                    return daily;
                }
            }

            return null;
        }

        var wanted = weekdays.ToHashSet();
        for (var offset = 0; offset < 8; offset++)
        {
            var day = today.AddDays(offset);
            if (!wanted.Contains(PlanWeekdayFrom(day.ToDateTime(TimeOnly.MinValue))))
            {
                continue;
            }

            var candidate = HomeClock.AtWallClock(day, hour, minute, home);
            if (candidate > now)
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The local date of the next occurrence whose wall-clock time is still ahead. Authoring uses
    /// this to test daylight-saving validity on the day the schedule will actually run, rather
    /// than rejecting every time that happens to fall in the next eight days.
    /// </summary>
    public static DateOnly? NextOccurrenceDate(
        PlanSchedule schedule, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var homeNow = TimeZoneInfo.ConvertTime(now, home);
        if (schedule.OneShotDate is { } once)
        {
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(once, home).DateTime);
        }

        if (schedule.StartHour is not { } hour || hour is < 0 or > 23)
        {
            return null;
        }

        var minute = schedule.StartMinute ?? 0;
        if (minute is < 0 or > 59)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(homeNow.DateTime);
        var nowWall = homeNow.DateTime;
        bool Ahead(DateOnly day)
        {
            var wall = new DateTime(day.Year, day.Month, day.Day, hour, minute, 0,
                DateTimeKind.Unspecified);
            return wall > nowWall;
        }

        if (schedule.Weekdays is { Count: > 0 } weekdays)
        {
            var wanted = weekdays.ToHashSet();
            for (var offset = 0; offset < 8; offset++)
            {
                var day = today.AddDays(offset);
                if (wanted.Contains(PlanWeekdayFrom(day.ToDateTime(TimeOnly.MinValue)))
                    && Ahead(day))
                {
                    return day;
                }
            }

            return null;
        }

        if (schedule.Kind != ScheduleKind.GlobalCharging)
        {
            return null;
        }

        for (var offset = 0; offset < 2; offset++)
        {
            var day = today.AddDays(offset);
            if (Ahead(day))
            {
                return day;
            }
        }

        return null;
    }

    /// <summary>Stable row identity and calendar dedupe key, independent of display order.</summary>
    public static string Identity(PlanSchedule schedule)
    {
        var kind = RawKind(schedule.Kind);
        if (!string.IsNullOrEmpty(schedule.BackendId))
        {
            return $"{kind}|{schedule.BackendId}";
        }

        var days = schedule.Weekdays is null
            ? string.Empty
            : string.Join(",", schedule.Weekdays.Distinct().OrderBy(day => (int)day)
                .Select(day => ((int)day).ToString(CultureInfo.InvariantCulture)));
        var row = $"local-{kind}-{schedule.StartHour ?? -1}:{schedule.StartMinute ?? -1}-{days}";
        var end = $"{schedule.EndHour ?? -1}:{schedule.EndMinute ?? -1}";
        var occurrence = schedule.OneShotDate is { } once
            ? once.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        return string.Join('|', kind, row, end, occurrence, schedule.LocationName ?? string.Empty);
    }

    private static PlanWeekday PlanWeekdayFrom(DateTime utcDate) => utcDate.DayOfWeek switch
    {
        DayOfWeek.Monday => PlanWeekday.Monday,
        DayOfWeek.Tuesday => PlanWeekday.Tuesday,
        DayOfWeek.Wednesday => PlanWeekday.Wednesday,
        DayOfWeek.Thursday => PlanWeekday.Thursday,
        DayOfWeek.Friday => PlanWeekday.Friday,
        DayOfWeek.Saturday => PlanWeekday.Saturday,
        _ => PlanWeekday.Sunday
    };

    private static string RawKind(ScheduleKind kind) => kind switch
    {
        ScheduleKind.GlobalCharging => "globalCharging",
        ScheduleKind.LocationCharging => "locationCharging",
        ScheduleKind.Departure => "departure",
        ScheduleKind.Climate => "climate",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown schedule kind.")
    };
}

/// <summary>Swedish electricity price areas used by the planner's zone suggestion.</summary>
public enum PlannerZone
{
    Se1 = 1,
    Se2 = 2,
    Se3 = 3,
    Se4 = 4
}

/// <summary>Inputs shared by the dashboard card and the background charging planner.</summary>
public static class ChargingPlannerSupport
{
    public static IReadOnlyList<PlannerPriceSlot> HourlySeries(IEnumerable<PlannerPriceSlot> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var byHour = prices.Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .OrderBy(slot => slot.Start)
            .GroupBy(slot => slot.Start.UtcTicks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour);
        var result = new List<PlannerPriceSlot>();
        foreach (var hour in byHour)
        {
            var start = new DateTimeOffset(hour.Key, TimeSpan.Zero);
            var end = start.AddHours(1);
            var coveredUntil = start;
            var price = 0d;
            foreach (var slot in hour)
            {
                if (slot.Start != coveredUntil || slot.End > end)
                {
                    coveredUntil = start;
                    break;
                }

                price += (slot.End - slot.Start).TotalHours * slot.SekPerKwh;
                coveredUntil = slot.End;
            }

            if (coveredUntil == end)
            {
                result.Add(new PlannerPriceSlot(start, end, price));
            }
        }

        return result;
    }

    /// <summary>Estimated round-trip AC loss between grid energy and energy in the pack.</summary>
    public const double ChargingLossFactor = 1.1;

    /// <summary>Grid-side energy needed to reach the limit; zero for absent or exhausted inputs.</summary>
    public static double NeededEnergyKwh(
        double? batteryPercentage,
        int? targetPercentage,
        double usableCapacityKwh)
    {
        if (batteryPercentage is not { } battery || targetPercentage is not { } target
            || !double.IsFinite(battery) || !(usableCapacityKwh > 0)
            || !double.IsFinite(usableCapacityKwh) || target <= (int)battery)
        {
            return 0;
        }

        return (target - battery) / 100 * usableCapacityKwh * ChargingLossFactor;
    }

    /// <summary>Live charging power while charging, otherwise the configured charger output.</summary>
    public static double PowerKw(int? liveWatts, bool isCharging, double configuredKw)
    {
        return PowerKw(isCharging && liveWatts is { } watts ? watts / 1000.0 : null, configuredKw);
    }

    public static double PowerKw(double? measuredKw, double configuredKw) =>
        measuredKw is > 0 and { } live && double.IsFinite(live) ? live : configuredKw;

    /// <summary>A suggested price area from latitude, never an automatic assignment.</summary>
    public static PlannerZone SuggestedZone(double latitude) => latitude switch
    {
        >= 64.0 => PlannerZone.Se1,
        >= 60.2 => PlannerZone.Se2,
        >= 58.0 => PlannerZone.Se3,
        _ => PlannerZone.Se4
    };

    /// <summary>
    /// A flat rate's own series: one absolute hour per slot, starting at the local hour that
    /// contains <paramref name="from"/> and stopping before the first hour at the horizon. A
    /// night tariff, when the reader has opted into one, is honoured inside its local-time window
    /// (start inclusive, end exclusive, wrapping across midnight). Negative rates become zero;
    /// an opted-in night tariff still applies inside its window when its rate is non-positive.
    /// </summary>
    public static IReadOnlyList<PlannerPriceSlot> FixedSeries(
        double dayPricePerKwh,
        DateTimeOffset from,
        double? nightPricePerKwh = null,
        int nightStartHour = 22,
        int nightEndHour = 6,
        TimeSpan? length = null,
        TimeZoneInfo? zone = null)
    {
        var timeZone = zone ?? StockholmZone();
        var day = dayPricePerKwh > 0 ? dayPricePerKwh : 0;
        // Opting in keeps the night window active; Swift maps max(0, rate) over the optional,
        // so a supplied negative or zero night rate must stay non-null and clamp to zero.
        var night = nightPricePerKwh is { } value ? Math.Max(0, value) : (double?)null;
        var limit = from + (length ?? TimeSpan.FromHours(48));
        var points = new List<PlannerPriceSlot>();

        for (var start = StartOfHour(from, timeZone); start < limit; start = start.AddHours(1))
        {
            var hour = TimeZoneInfo.ConvertTime(start, timeZone).Hour;
            var isNight = night is not null && (nightStartHour <= nightEndHour
                ? hour >= nightStartHour && hour < nightEndHour
                : hour >= nightStartHour || hour < nightEndHour);
            points.Add(new PlannerPriceSlot(start, start.AddHours(1), isNight ? night ?? day : day));
        }

        return points;
    }

    private static DateTimeOffset StartOfHour(DateTimeOffset instant, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        var hour = new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0, DateTimeKind.Unspecified);
        // A repeated autumn hour resolves to its first occurrence, the one with the larger offset.
        var utc = zone.IsAmbiguousTime(hour)
            ? hour - zone.GetAmbiguousTimeOffsets(hour).Max()
            : TimeZoneInfo.ConvertTimeToUtc(hour, zone);
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }

    private static TimeZoneInfo StockholmZone()
    {
        foreach (var id in new[] { "Europe/Stockholm", "W. Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.Utc;
    }
}

/// <summary>One published market price interval.</summary>
public readonly record struct PlannerPriceSlot(
    DateTimeOffset Start,
    DateTimeOffset End,
    double SekPerKwh);

/// <summary>
/// Adds the reader's grid transfer fee to a finished planner series. The fee is billed per meter
/// currency and is already VAT-inclusive, so it is added after the retail price has been built;
/// the fixed other-charges amount is part of that retail price and is never repeated here.
/// </summary>
public static class PlanGridFee
{
    public static IReadOnlyList<PlannerPriceSlot> Apply(
        IReadOnlyList<PlannerPriceSlot> slots, GridTariff tariff)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(tariff);
        if (slots.Count == 0 || !tariff.HasFee)
        {
            return slots;
        }

        return slots
            .Select(slot => slot with
            {
                SekPerKwh = slot.SekPerKwh + tariff.AverageFeePerKwh(slot.Start, slot.End)
            })
            .ToArray();
    }
}

/// <summary>The cheapest fully covered window that can deliver the requested energy.</summary>
public readonly record struct PlannerChargeWindow(
    DateTimeOffset Start,
    DateTimeOffset End,
    double Hours,
    double EnergyKwh,
    double AveragePrice,
    double CurrentPrice,
    double Savings);

/// <summary>The planner needs its own permission and a price source; neither alone is enough.</summary>
public static class PlannerPermissions
{
    public static bool Available(bool smartChargingPlannerEnabled, bool priceSourceConfigured) =>
        smartChargingPlannerEnabled && priceSourceConfigured;

    /// <summary>An automatic series needs a source; a fixed rate is always its own source.</summary>
    public static bool HasPriceSource(bool automatic, bool tibberHomeConnected, bool swedishMarket,
        bool europeanZoneConfigured) =>
        !automatic || tibberHomeConnected || swedishMarket || europeanZoneConfigured;

    /// <summary>
    /// A usable Tibber series wins; an empty or unusable one falls back to the Swedish spot
    /// series beside it. The flag lets the card name the fallback instead of calling it Tibber.
    /// </summary>
    public static (IReadOnlyList<PlannerPriceSlot> Slots, bool FellBack) TibberOrSpot(
        IEnumerable<PlannerPriceSlot> tibberSlots,
        IEnumerable<PlannerPriceSlot> spotSlots)
    {
        ArgumentNullException.ThrowIfNull(tibberSlots);
        ArgumentNullException.ThrowIfNull(spotSlots);
        var tibber = tibberSlots.ToArray();
        if (tibber.Length > 0)
        {
            return (tibber, false);
        }

        var spot = spotSlots.ToArray();
        return (spot, spot.Length > 0);
    }
}

/// <summary>A bare time interval on the planner's timeline, without a price series.</summary>
public readonly record struct PlannerWindow(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>Outcome of a fixed-duration window search over a price series.</summary>
public abstract record PlannerFixedWindow
{
    /// <summary>The series does not cover the whole range without gaps or invalid slots.</summary>
    public sealed record MissingPrices : PlannerFixedWindow { }

    /// <summary>The range cannot hold the duration, or nothing in it could be scheduled.</summary>
    public sealed record Unavailable : PlannerFixedWindow { }

    /// <summary>The cheapest window the caller was willing to schedule.</summary>
    public sealed record Available(PlannerWindow Window) : PlannerFixedWindow
    {
        public DateTimeOffset Start => Window.Start;
        public DateTimeOffset End => Window.End;
    }
}

/// <summary>The cable state the planner needs; an unrecognised state is never "connected".</summary>
public enum PlannerChargerConnection
{
    Connected = 1,
    Disconnected = 2,
    Fault = 3,
    Unknown = 4
}

/// <summary>Slides a window over arbitrary-duration price slots, clipping the past to now.</summary>
public static class ChargingPlanner
{
    /// <summary>Price in effect at an instant, preferring the most recently started covering slot.</summary>
    public static double? CurrentPrice(IEnumerable<PlannerPriceSlot> prices, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(prices);
        return prices
            .Where(slot => slot.Start <= at && slot.End > at)
            .OrderByDescending(slot => slot.Start)
            .Select(slot => (double?)slot.SekPerKwh)
            .FirstOrDefault();
    }

    /// <summary>
    /// The first slot that has not ended yet, for a series that starts after the current instant.
    /// A provider can publish today's file after midnight, so "no price covers right now" is not
    /// the same as "no price is available"; the planner uses this slot as its do-nothing baseline.
    /// </summary>
    public static PlannerPriceSlot? FirstFutureSlot(IEnumerable<PlannerPriceSlot> prices, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(prices);
        return prices
            .Where(slot => slot.End > at && slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .OrderBy(slot => slot.Start)
            .Select(slot => (PlannerPriceSlot?)slot)
            .FirstOrDefault();
    }

    public static double? FirstFuturePrice(IEnumerable<PlannerPriceSlot> prices, DateTimeOffset at) =>
        FirstFutureSlot(prices, at)?.SekPerKwh;

    /// <summary>Last instant the series can speak for; null when there are no slots.</summary>
    public static DateTimeOffset? DataHorizonEnd(IEnumerable<PlannerPriceSlot> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var slots = prices as IReadOnlyCollection<PlannerPriceSlot> ?? prices.ToArray();
        return slots.Count == 0 ? null : slots.Max(slot => slot.End);
    }

    /// <summary>
    /// Find the energy-weighted cheapest contiguous window. A run is rounded up to a whole
    /// number of steps of at least one minute, gaps in the series cannot be charged through, and
    /// equal-cost windows resolve to the earliest one.
    /// </summary>
    public static PlannerChargeWindow? CheapestWindow(
        IEnumerable<PlannerPriceSlot> prices,
        DateTimeOffset now,
        double energyKwh,
        double chargerPowerKw,
        TimeSpan? granularity = null,
        Func<PlannerWindow, bool>? canSchedule = null)
    {
        ArgumentNullException.ThrowIfNull(prices);
        if (!double.IsFinite(energyKwh) || energyKwh <= 0
            || !double.IsFinite(chargerPowerKw) || chargerPowerKw <= 0)
        {
            return null;
        }

        var slots = prices
            .Where(slot => slot.End > slot.Start && slot.End > now && double.IsFinite(slot.SekPerKwh))
            .OrderBy(slot => slot.Start)
            .ThenBy(slot => slot.End)
            .ToArray();
        if (slots.Length == 0)
        {
            return null;
        }

        var seconds = granularity?.TotalSeconds ?? 3600;
        var step = Math.Max(60, double.IsFinite(seconds) ? seconds : 3600);
        var neededSeconds = energyKwh / chargerPowerKw * 3600;
        var targetSeconds = Math.Max(step, Math.Ceiling(neededSeconds / step) * step);
        if (!double.IsFinite(targetSeconds) || targetSeconds <= 0
            || targetSeconds > TimeSpan.MaxValue.TotalSeconds)
        {
            return null;
        }

        // A series that starts later than now still describes a usable first future slot. Using
        // it as the baseline keeps the savings figure honest instead of refusing the whole plan.
        var current = CurrentPrice(slots, now) ?? slots[0].SekPerKwh;
        double? bestAverage = null;
        var bestStart = slots[0].Start;
        var horizonEnd = slots.Max(slot => slot.End);

        foreach (var first in slots)
        {
            var coveredUntil = first.Start > now ? first.Start : now;
            var windowStart = coveredUntil;
            if ((horizonEnd - windowStart).TotalSeconds < targetSeconds)
            {
                break;
            }

            var windowEnd = windowStart.AddSeconds(targetSeconds);
            var accumulatedSeconds = 0.0;
            var accumulatedCost = 0.0;

            foreach (var slot in slots)
            {
                if (slot.Start > coveredUntil)
                {
                    // A gap cannot be priced, so this run is not a usable window.
                    break;
                }

                var from = slot.Start > coveredUntil ? slot.Start : coveredUntil;
                var to = slot.End < windowEnd ? slot.End : windowEnd;
                var slotSeconds = (to - from).TotalSeconds;
                if (slotSeconds > 0)
                {
                    accumulatedSeconds += slotSeconds;
                    accumulatedCost += slotSeconds * slot.SekPerKwh;
                    coveredUntil = to;
                }

                if (coveredUntil == windowEnd)
                {
                    break;
                }
            }

            if (accumulatedSeconds + 1e-6 < targetSeconds)
            {
                continue;
            }

            var average = accumulatedCost / accumulatedSeconds;
            if ((bestAverage is null || average < bestAverage.Value)
                && (canSchedule is null || canSchedule(new PlannerWindow(windowStart, windowEnd))))
            {
                bestAverage = average;
                bestStart = windowStart;
            }
        }

        if (bestAverage is not { } best)
        {
            return null;
        }

        return new PlannerChargeWindow(
            bestStart,
            bestStart.AddSeconds(targetSeconds),
            targetSeconds / 3600,
            energyKwh,
            best,
            current,
            (current - best) * energyKwh);
    }

    /// <summary>
    /// Find the cheapest fully covered window inside a caller-supplied range, subject to a
    /// scheduling gate. Coverage must run from the range start to its end without a gap.
    /// Candidate starts are rounded up to the next whole minute and stepped a minute at a time,
    /// and a slot is charged only for the seconds the candidate actually overlaps it.
    /// </summary>
    public static PlannerFixedWindow CheapestWindow(
        IEnumerable<PlannerPriceSlot> prices,
        PlannerWindow within,
        TimeSpan duration,
        Func<PlannerWindow, bool> canSchedule)
    {
        ArgumentNullException.ThrowIfNull(prices);
        ArgumentNullException.ThrowIfNull(canSchedule);

        if (duration <= TimeSpan.Zero || duration > within.Duration)
        {
            return new PlannerFixedWindow.Unavailable();
        }

        var slots = prices
            .Where(slot => slot.Start < within.End && slot.End > within.Start)
            .OrderBy(slot => slot.Start)
            .ToArray();

        var coveredUntil = within.Start;
        foreach (var slot in slots)
        {
            var clippedStart = slot.Start > within.Start ? slot.Start : within.Start;
            if (slot.End <= slot.Start || !double.IsFinite(slot.SekPerKwh) || clippedStart != coveredUntil)
            {
                return new PlannerFixedWindow.MissingPrices();
            }

            coveredUntil = slot.End;
        }

        if (coveredUntil < within.End)
        {
            return new PlannerFixedWindow.MissingPrices();
        }

        var ticks = within.Start.UtcTicks;
        var first = ((ticks + TimeSpan.TicksPerMinute - 1) / TimeSpan.TicksPerMinute) * TimeSpan.TicksPerMinute;
        var start = new DateTimeOffset(first, TimeSpan.Zero);
        PlannerWindow? best = null;
        var bestCost = double.PositiveInfinity;

        while (start + duration <= within.End)
        {
            var end = start + duration;
            var window = new PlannerWindow(start, end);
            var cost = 0.0;
            foreach (var slot in slots)
            {
                var from = slot.Start > start ? slot.Start : start;
                var to = slot.End < end ? slot.End : end;
                var seconds = (to - from).TotalSeconds;
                if (seconds > 0)
                {
                    cost += seconds * slot.SekPerKwh;
                }
            }

            if (cost < bestCost - 0.000001 && canSchedule(window))
            {
                best = window;
                bestCost = cost;
            }

            start = start.AddMinutes(1);
        }

        return best is { } chosen
            ? new PlannerFixedWindow.Available(chosen)
            : new PlannerFixedWindow.Unavailable();
    }
}

/// <summary>Pure decisions for the background planner, without timers or notifications.</summary>
public static class ChargingPlannerDecisions
{
    /// <summary>How late a stop may arrive after the committed window closes.</summary>
    public static readonly TimeSpan StopWindowGrace = TimeSpan.FromHours(1);

    /// <summary>
    /// Notify once per window, from the lead time before it opens until it ends. Dedupe on the
    /// announced end: while "charge now" is cheapest, the recomputed plan starts at now and
    /// slides forward every tick, so a start-keyed dedupe would announce it every minute.
    /// </summary>
    public static bool ShouldNotifyWindowStart(
        PlannerChargeWindow plan,
        DateTimeOffset now,
        int leadMinutes,
        DateTimeOffset? announcedWindowEnd)
    {
        if (now < plan.Start - TimeSpan.FromMinutes(leadMinutes) || now >= plan.End)
        {
            return false;
        }

        return announcedWindowEnd is not { } announcedEnd || plan.Start >= announcedEnd;
    }

    /// <summary>Start only strictly inside the window, when plugged in and not already charging.</summary>
    public static bool ShouldAutoStartCharging(
        PlannerChargeWindow plan,
        DateTimeOffset now,
        PlannerChargerConnection connection,
        DomainChargingState chargingState) =>
        now >= plan.Start && now < plan.End
            && connection == PlannerChargerConnection.Connected
            && !chargingState.IsActivelyCharging();

    /// <summary>End the planner's override at the window end while the car is still drawing power.</summary>
    public static bool ShouldStopChargingAtWindowEnd(
        PlannerWindow? window,
        DateTimeOffset now,
        PlannerChargerConnection connection,
        DomainChargingState chargingState)
    {
        if (window is not { } committed || now < committed.End || now >= committed.End + StopWindowGrace)
        {
            return false;
        }

        return connection == PlannerChargerConnection.Connected && chargingState.IsActivelyCharging();
    }

    /// <summary>Hold the assertion only while a window is ahead or running and both consents are on.</summary>
    public static bool ShouldPreventSleep(
        PlannerWindow? window,
        DateTimeOffset now,
        bool autoStartEnabled,
        bool keepAwakeEnabled) =>
        autoStartEnabled && keepAwakeEnabled && window is { } planned && now < planned.End;
}
