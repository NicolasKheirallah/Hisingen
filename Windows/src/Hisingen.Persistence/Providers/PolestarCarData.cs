using Hisingen.Domain;

namespace Hisingen.Persistence.Providers;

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
}

public sealed record CarSoftware(
    string? Version,
    string? Title,
    string State,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? ScheduledAt);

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
    DateTimeOffset? UpdatedAt);

public sealed record CarAirQuality(
    int? Index,
    int? Pm25,
    int? Pm10,
    int? OutsidePm25,
    int? FilterPercent,
    DateTimeOffset? MeasuredAt);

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
    bool OptimisedCharging);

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
    IReadOnlyList<PlanSchedule>? LocationSchedules = null)
{
    /// <summary>The car's own timers, or null when neither timer read has answered.</summary>
    public IReadOnlyList<PlanSchedule>? Schedules =>
        GlobalChargingSchedules is null && LocationSchedules is null && ClimateSchedules is null
            ? null
            : [.. GlobalChargingSchedules ?? [], .. LocationSchedules ?? [], .. ClimateSchedules ?? []];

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
        LocationSchedules ?? previous.LocationSchedules);
}

public sealed record ClimateScheduleObservation(DateTimeOffset ObservedAt, bool Complete);
