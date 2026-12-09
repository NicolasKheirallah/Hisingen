using System.Collections.Concurrent;
using Hisingen.Domain;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// The readable identity, equipment and control settings in the Polestar GetMyCars payload.
/// Every field is optional: a null stays absent rather than becoming false or an empty string.
/// These are backend statements for the Car inspector; command permission still comes from the
/// shared authority and the profile's supported command set.
/// </summary>
public sealed record CarBackendCapabilities(
    bool? AccountLinked = null,
    bool? AccountOwner = null,
    string? RegistrationPlate = null,
    string? InstalledSoftwareVersion = null,
    string? BatterySerial = null,
    string? ModelName = null,
    string? ModelYear = null,
    string? Market = null,
    bool? PerformanceSoftwareUpgrade = null,
    bool? SunroofControl = null,
    bool? PlugAndCharge = null,
    IReadOnlyList<CarHandoverField>? Equipment = null,
    CarControlSettings? ControlSettings = null,
    IReadOnlyList<string>? RawFields = null);

/// <summary>The numeric and tri-state limits the backend advertises for this vehicle's controls.</summary>
public sealed record CarControlSettings(
    int? ChargeLocationMaximum = null,
    int? TimersPerLocationMaximum = null,
    int? DepartureTimesPerLocationMaximum = null,
    int? ClimateTimerMaximum = null,
    bool? LocationDepartureTimes = null,
    bool? LocationAmperage = null,
    bool? LocationOptimisation = null,
    int? TemperatureMinimum = null,
    int? TemperatureMaximum = null,
    bool? FrontSeatSettings = null,
    bool? RearSeatSettings = null,
    bool? SteeringWheelSettings = null);

/// <summary>What the car service says about the car as built. Absent fields stay null.</summary>
public sealed record CarEquipment(
    string? Market = null,
    string? InstalledSoftwareVersion = null,
    string? Drivetrain = null,
    string? Motor = null,
    double? BatteryCapacityKwh = null,
    double? GrossWeightKg = null,
    string? DriverSide = null,
    string? Infotainment = null,
    int? Doors = null,
    string? ChargePort = null,
    string? DigitalKey = null,
    int? DailyChargeTarget = null,
    bool? PlugAndCharge = null,
    IReadOnlyList<string>? CompatiblePhones = null,
    IReadOnlyList<string>? MonitoredLights = null)
{
    public IReadOnlyDictionary<VehicleCapability, bool>? AdvertisedCapabilities { get; init; }

    /// <summary>Factory content-code groups, kept in their reported order.</summary>
    public IReadOnlyList<string>? ContentCodes { get; init; }
}

public sealed record CarSoftware(
    string? Version,
    string? Title,
    string State,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? ScheduledAt,
    string? ReleaseNotes = null)
{
    /// <summary>Minutes until the scheduled install, when the Scheduler service reported one.</summary>
    public int? ScheduleRelativeMinutes { get; init; }

    /// <summary>The Scheduler service's SetBy enum: 0 unknown, 1 app, 2 car display, 3 cloud.</summary>
    public int? ScheduleSetBy { get; init; }

    /// <summary>The scheduled software id, kept even when GetSoftwareInfo reported no version.</summary>
    public string? SoftwareId { get; init; }

    /// <summary>The precise backend state value (0…15), preserving update-available vs download-ready.</summary>
    public int? RawState { get; init; }

    /// <summary>CarSoftwareInfo field 5 sub-field 1: estimated installation duration in seconds.</summary>
    public int? EstimatedInstallDurationSeconds { get; init; }

    /// <summary>The settled running version; null while an update is still pending.</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>The advertised target version while an update is pending.</summary>
    public string? LatestAvailableVersion { get; init; }

    public string? QbCode { get; init; }
    public string? Originator { get; init; }
    public string? ShortDescription { get; init; }

    /// <summary>Backend wire fields the current decode does not understand.</summary>
    public IReadOnlyList<string>? RawFields { get; init; }
}

/// <summary>The OTA Scheduler service's answer beside GetSoftwareInfo. Every member stays null
/// when the scheduler did not report it.</summary>
internal sealed record CarSoftwareSchedule(
    DateTimeOffset? ScheduledAt,
    int? RelativeMinutes,
    int? SetBy,
    string? SoftwareId);

public sealed record CarTrips(
    double? OdometerKm,
    double? ManualKm,
    double? AutomaticKm,
    double? SinceChargeKm,
    int? ManualSpeedKmH,
    int? AutomaticSpeedKmH,
    int? SinceChargeSpeedKmH,
    DateTimeOffset? ReportedAt);

public sealed record CarConnectivity(
    string State,
    string? Network,
    string? Signal,
    string? WakeReason,
    DateTimeOffset? UpdatedAt)
{
    /// <summary>The signal's 0…4 bar count when the reported word maps to one.</summary>
    public int? SignalBars { get; init; }

    /// <summary>The provider's usage-mode word, when a separate read supplied it.</summary>
    public string? UsageMode { get; init; }
}

public sealed record CarAirQuality(
    int? Index,
    int? Pm25,
    int? Pm10,
    int? OutsidePm25,
    int? FilterPercent,
    DateTimeOffset? MeasuredAt)
{
    /// <summary>PreCleaning field 6: On, Off, Pending or Unknown.</summary>
    public string? CleaningState { get; init; }

    public int? RuntimeRemainingMinutes { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? EndingAt { get; init; }

    /// <summary>PreCleaning field 7 start reason ordinal (1…4), kept raw for display.</summary>
    public int? StartReason { get; init; }

    public bool? LastCycleValid { get; init; }

    /// <summary>PreCleaning field 13: 0 none, 1 generic, 2 interrupted.</summary>
    public int? ErrorKind { get; init; }

    public IReadOnlyList<string>? RawFields { get; init; }
}

/// <summary><see cref="FailedLights"/> is null when the car reported no light at all, and empty
/// when it reported lights and none has failed.</summary>
public sealed record CarHealth(
    int? EngineHoursToService,
    IReadOnlyList<string>? FailedLights,
    bool? LowVoltageWarning,
    DateTimeOffset? ReportedAt);

public sealed record CarChargeLocation(
    string Id,
    string? Name,
    int? AmpLimit,
    int? MinimumCharge,
    bool OptimisedCharging,
    double? Latitude = null,
    double? Longitude = null);

/// <summary>
/// The parts of a car's report that are not single numbers. Each member is null when its read was
/// switched off or did not answer; a later refresh keeps the last answered value.
/// </summary>
public sealed record PolestarCarData(
    CarEquipment? Equipment = null,
    CarSoftware? Software = null,
    CarTrips? Trips = null,
    CarConnectivity? Connectivity = null,
    CarAirQuality? AirQuality = null,
    CarHealth? Health = null,
    IReadOnlyList<CarChargeLocation>? ChargeLocations = null,
    IReadOnlyList<PlanSchedule>? GlobalChargingSchedules = null,
    IReadOnlyList<PlanSchedule>? ClimateSchedules = null,
    ClimateScheduleObservation? ClimateObservation = null,
    IReadOnlyList<PlanSchedule>? LocationSchedules = null,
    int UnauthorizedStatus = 0)
{
    /// <summary>The car's own timers, or null when neither timer read has answered.</summary>
    public IReadOnlyList<PlanSchedule>? Schedules =>
        GlobalChargingSchedules is null && LocationSchedules is null && ClimateSchedules is null
            ? null
            : [.. GlobalChargingSchedules ?? [], .. LocationSchedules ?? [], .. ClimateSchedules ?? []];

    /// <summary>Battery payload fields the current decode does not understand.</summary>
    public IReadOnlyList<string>? BatteryRawFields { get; init; }

    public PolestarCarData Over(PolestarCarData? previous) => previous is null ? this : new(
        Equipment ?? previous.Equipment,
        Software ?? previous.Software,
        Trips ?? previous.Trips,
        Connectivity ?? previous.Connectivity,
        AirQuality ?? previous.AirQuality,
        Health ?? previous.Health,
        ChargeLocations ?? previous.ChargeLocations,
        GlobalChargingSchedules ?? previous.GlobalChargingSchedules,
        ClimateSchedules ?? previous.ClimateSchedules,
        ClimateSchedules is null ? previous.ClimateObservation : ClimateObservation,
        LocationSchedules ?? previous.LocationSchedules,
        UnauthorizedStatus != 0 ? UnauthorizedStatus : previous.UnauthorizedStatus)
    {
        BatteryRawFields = BatteryRawFields ?? previous.BatteryRawFields
    };
}

public sealed record ClimateScheduleObservation(DateTimeOffset ObservedAt, bool Complete);

/// <summary>
/// How long each optional C3 read may serve a later refresh. The macOS client caches these
/// readings for 15 seconds to an hour; Windows polls more slowly, so the same policy is expressed
/// over a five-to-ninety-minute window. Nothing here changes what a read means, only how often the
/// service is asked.
/// </summary>
internal static class C3OptionalReadPolicy
{
    /// <summary>Readings a command or the car's own state can change within a refresh cycle.</summary>
    public static readonly TimeSpan Live = TimeSpan.FromMinutes(5);

    /// <summary>Charging settings and timers, which a reader edits deliberately.</summary>
    public static readonly TimeSpan Settings = TimeSpan.FromMinutes(30);

    /// <summary>Static facts: equipment, software, saved charge locations.</summary>
    public static readonly TimeSpan Static = TimeSpan.FromMinutes(90);
}

/// <summary>
/// Per-reading cache and single-flight coalescing for the C3 optional reads. A successful decode is
/// kept for its reading's lifetime, so a refresh does not ask the same endpoint twice; concurrent
/// callers for the same reading share one in-flight request. An empty or refused answer is not
/// cached here - the client's own stand-down handles it - so a temporary failure cannot pin an
/// empty value for the whole lifetime.
/// </summary>
internal sealed class C3ReadCache
{
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<object?>>> flights = new(StringComparer.Ordinal);

    private readonly record struct Entry(DateTimeOffset ExpiresAt, object? Value);

    public bool TryGet<T>(string key, DateTimeOffset now, out T? value)
    {
        if (entries.TryGetValue(key, out var entry) && entry.ExpiresAt > now)
        {
            value = entry.Value is T typed ? typed : default;
            return true;
        }

        value = default;
        return false;
    }

    public void Store<T>(string key, DateTimeOffset now, TimeSpan lifetime, T? value)
    {
        if (value is not null && lifetime > TimeSpan.Zero)
        {
            entries[key] = new Entry(now + lifetime, value);
        }
    }

    /// <summary>Runs one fetch for a key and hands its answer to every caller already waiting.</summary>
    public async Task<T?> CoalesceAsync<T>(string key, Func<Task<T?>> fetch)
    {
        var lazy = flights.GetOrAdd(key,
            _ => new Lazy<Task<object?>>(async () => (object?)await fetch().ConfigureAwait(false)));
        try
        {
            var result = await lazy.Value.ConfigureAwait(false);
            return result is T typed ? typed : default;
        }
        finally
        {
            flights.TryRemove(new KeyValuePair<string, Lazy<Task<object?>>>(key, lazy));
        }
    }

    public void Clear()
    {
        entries.Clear();
        flights.Clear();
    }
}
