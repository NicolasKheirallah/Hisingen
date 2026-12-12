using System.Globalization;

namespace Hisingen.Domain;

/// <summary>One car the flyout lists as a chip. The id is the host's own key for the car.</summary>
public readonly record struct CompactCar(string Id, string Name);

/// <summary>What a control card would do when pressed; None draws no foot.</summary>
public enum CompactControlVerb
{
    None,
    Lock,
    Unlock,
    StartClimate,
    StopClimate,
    ChargeNow
}

/// <summary>
/// The vehicle reading as the host holds it. Every reading field is nullable: null means the
/// value was not reported, never zero. Pass a null reading when no car is selected.
/// </summary>
public readonly record struct CompactVehicleReading(
    double? BatteryPercent,
    DomainChargingState ChargingState,
    double? TargetPercent,
    double? PowerWatts,
    double? RangeKm = null,
    DateTimeOffset? CheckedAt = null,
    bool IsOffline = false,
    bool IsCached = false,
    string? ModelName = null,
    IReadOnlyList<CompactCar>? Cars = null,
    string? SelectedCarId = null,
    bool? IsLocked = null,
    bool? ClimateActive = null,
    DateTimeOffset? NextDeparture = null,
    double? MinutesToTarget = null,
    ClockCycle Clock = ClockCycle.TwentyFourHour,
    TimeZoneInfo? Zone = null,
    DistanceUnit DistanceUnit = DistanceUnit.Kilometers,
    bool IsStale = false,
    DateTimeOffset? ReportedAt = null,
    DateTimeOffset? Now = null)
{
    /// <summary>
    /// Reads a 0/1 flag from a provider value map. Absent, null and non-finite values stay null,
    /// so "not reported" never turns into "off".
    /// </summary>
    public static bool? Flag(IReadOnlyDictionary<string, double?>? values, params string[] keys)
    {
        if (values is null)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (values.TryGetValue(key, out var value) && value is { } number
                && !double.IsNaN(number) && !double.IsInfinity(number))
            {
                return number == 1d;
            }
        }

        return null;
    }
}

/// <summary>The readouts the compact panel draws.</summary>
public readonly record struct CompactReadouts(
    SurfaceReadout Battery,
    SurfaceReadout Charge,
    SurfaceReadout Target,
    SurfaceReadout Power)
{
    /// <summary>False when no car is selected; the panel then draws its sign-in state.</summary>
    public bool HasCar { get; init; }

    public SurfaceReadout Range { get; init; } = SurfaceReadouts.Unavailable("not-reported");

    /// <summary>Next departure; left out of the panel when it is not reported.</summary>
    public SurfaceReadout Departure { get; init; } = SurfaceReadouts.Unavailable("not-reported");

    /// <summary>Estimated finish; only ever set while the car is charging.</summary>
    public SurfaceReadout Finish { get; init; } = SurfaceReadouts.Unavailable("not-charging");

    public double? BatteryPercent { get; init; }

    public double? TargetPercent { get; init; }

    public string? ModelName { get; init; }

    public IReadOnlyList<CompactCar> Cars { get; init; } = [];

    public string? SelectedCarId { get; init; }

    /// <summary>The panel is showing readings the car did not just report: offline, cached or stale by age.</summary>
    public bool IsLastKnown { get; init; }

    /// <summary>The reading was fetched long enough ago to be stale even though it arrived intact.</summary>
    public bool IsStale { get; init; }

    public bool IsOffline { get; init; }

    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>When the car reported, in the reader's clock cycle and zone, for "Last known
    /// readings". Carries the date when that was not today; null when the car gave no time, because
    /// the check time would make an old reading look recent.</summary>
    public string? CheckedAtClock { get; init; }

    public bool? IsLocked { get; init; }

    public bool? ClimateActive { get; init; }

    public CompactControlVerb LockVerb { get; init; }

    public CompactControlVerb ClimateVerb { get; init; }

    public CompactControlVerb ChargingVerb { get; init; }

    /// <summary>True only while power flows from a current reading; the live charge line follows it.</summary>
    public bool IsLiveCharging => Power.HasValue;
}

/// <summary>
/// Pure projection from a vehicle reading to compact panel readouts. Unknown stays unknown: a
/// missing, non-finite or out-of-range value becomes an Unavailable readout, never zero or a
/// stale figure. The panel shows live charging only when the vehicle reports an active charging
/// state and a power figure above zero, and never from an offline, cached or stale-by-age reading;
/// a last-known reading that reported active charging still names that state, labelled last known.
/// </summary>
public static class CompactReadoutProjection
{
    public static CompactReadouts Project(CompactVehicleReading? reading)
    {
        if (reading is not { } value)
        {
            return new CompactReadouts(
                Unavailable("not-reported"),
                Unavailable("not-reported"),
                Unavailable("not-reported"),
                Unavailable("not-reported"));
        }

        var batteryPercent = Percent(value.BatteryPercent);
        var battery = batteryPercent is { } level
            ? SurfaceReadouts.Ready(FormatPercent(level))
            : Unavailable("not-reported");

        var targetPercent = Percent(value.TargetPercent);
        var target = targetPercent is { } goal
            ? SurfaceReadouts.Ready(FormatPercent(goal))
            : Unavailable("not-reported");

        var lastKnown = value.IsOffline || value.IsCached || value.IsStale;
        var power = Power(value.PowerWatts);
        var liveCharging = !lastKnown && value.ChargingState.IsActivelyCharging() && power is not null;

        SurfaceReadout readout;
        if (liveCharging)
        {
            readout = SurfaceReadouts.Ready("Charging", "live");
        }
        else if (value.ChargingState == DomainChargingState.Unknown)
        {
            readout = Unavailable("not-reported");
        }
        else if (value.ChargingState.IsActivelyCharging())
        {
            // A last-known reading that reported active charging with power still names the
            // state (the panel then labels it last known); it never reads as live. Charging
            // without a power figure above zero is not shown as charging.
            readout = lastKnown && power is not null
                ? SurfaceReadouts.Ready(StateLabel(value.ChargingState), "last-known")
                : Unavailable("no-power");
        }
        else
        {
            readout = SurfaceReadouts.Ready(StateLabel(value.ChargingState));
        }

        var powerReadout = liveCharging
            ? SurfaceReadouts.Ready(FormatPower(power!.Value), "live")
            : Unavailable(value.PowerWatts is { } watts && IsFinite(watts) ? "not-charging" : "not-reported");

        var range = value.RangeKm is { } km && IsFinite(km) && km >= 0d
            ? SurfaceReadouts.Ready(
                Math.Round(value.DistanceUnit.ConvertedKm(km)).ToString("0", CultureInfo.CurrentCulture)
                + " " + value.DistanceUnit.Suffix())
            : Unavailable("not-reported");

        var departure = value.NextDeparture is { } leaves
            ? SurfaceReadouts.Ready(Clock(leaves, value))
            : Unavailable("not-reported");

        var finish = Unavailable("not-charging");
        if (liveCharging && value.MinutesToTarget is { } minutes && IsFinite(minutes) && minutes >= 0d
            && value.CheckedAt is { } checkedAt)
        {
            finish = SurfaceReadouts.Ready(Clock(checkedAt.AddMinutes(minutes), value), "estimate");
        }

        // A card offers an action only from a state the car reported, never while stale.
        var lockVerb = lastKnown || value.IsLocked is null
            ? CompactControlVerb.None
            : value.IsLocked == true ? CompactControlVerb.Unlock : CompactControlVerb.Lock;
        var climateVerb = lastKnown || value.ClimateActive is null
            ? CompactControlVerb.None
            : value.ClimateActive == true ? CompactControlVerb.StopClimate : CompactControlVerb.StartClimate;
        var chargingVerb = !lastKnown && !liveCharging
            && value.ChargingState is DomainChargingState.Paused or DomainChargingState.Scheduled
                ? CompactControlVerb.ChargeNow
                : CompactControlVerb.None;

        return new CompactReadouts(battery, readout, target, powerReadout)
        {
            HasCar = true,
            Range = range,
            Departure = departure,
            Finish = finish,
            BatteryPercent = batteryPercent,
            TargetPercent = targetPercent,
            ModelName = string.IsNullOrWhiteSpace(value.ModelName) ? null : value.ModelName.Trim(),
            Cars = value.Cars ?? [],
            SelectedCarId = value.SelectedCarId,
            IsLastKnown = lastKnown,
            IsStale = value.IsStale,
            IsOffline = value.IsOffline,
            CheckedAt = value.CheckedAt,
            CheckedAtClock = value.ReportedAt is { } reported ? DatedClock(reported, value) : null,
            IsLocked = value.IsLocked,
            ClimateActive = value.ClimateActive,
            LockVerb = lockVerb,
            ClimateVerb = climateVerb,
            ChargingVerb = chargingVerb
        };
    }

    /// <summary>Time of day in the reader's zone (the machine's by default) and clock cycle.</summary>
    private static string Clock(DateTimeOffset instant, CompactVehicleReading value) =>
        TimeZoneInfo.ConvertTime(instant, value.Zone ?? TimeZoneInfo.Local)
            .ToString(value.Clock.Pattern(), CultureInfo.InvariantCulture);

    private static string DatedClock(DateTimeOffset instant, CompactVehicleReading value)
    {
        var zone = value.Zone ?? TimeZoneInfo.Local;
        var day = TimeZoneInfo.ConvertTime(instant, zone);
        return value.Now is { } now && TimeZoneInfo.ConvertTime(now, zone).Date != day.Date
            ? day.ToString("d MMM ", CultureInfo.CurrentCulture) + Clock(instant, value)
            : Clock(instant, value);
    }

    private static SurfaceReadout Unavailable(string reason) => SurfaceReadouts.Unavailable(reason);

    private static double? Percent(double? value) =>
        value is { } number && IsFinite(number) && number is >= 0d and <= 100d ? number : null;

    private static double? Power(double? watts) =>
        watts is { } value && IsFinite(value) && value > 0d ? value : null;

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static string FormatPercent(double percent) =>
        Math.Round(percent).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static string FormatPower(double watts) => watts >= 1000d
        ? (watts / 1000d).ToString("0.0", CultureInfo.InvariantCulture) + " kW"
        : Math.Round(watts).ToString("0", CultureInfo.InvariantCulture) + " W";

    private static string StateLabel(DomainChargingState state) => state switch
    {
        DomainChargingState.Charging => "Charging",
        DomainChargingState.SmartCharging => "Smart charging",
        DomainChargingState.Paused => "Paused",
        DomainChargingState.Scheduled => "Scheduled",
        DomainChargingState.Idle => "Idle",
        DomainChargingState.Complete => "Complete",
        DomainChargingState.Discharging => "Discharging",
        DomainChargingState.Fault => "Fault",
        _ => "Unknown"
    };
}
