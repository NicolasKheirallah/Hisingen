using Hisingen.Domain;

namespace Hisingen.Persistence.Refresh;

public static class NowTelemetry
{
    public const string VehicleAvailable = "vehicleAvailable";
    public const string AvailabilityReportedAt = "availabilityReportedAtUnixSeconds";

    /// <summary>The wire field whose unavailable reason explains <see cref="VehicleAvailable"/>.</summary>
    public const string AvailabilityStatusField = "availabilityStatus";
    public const string Locked = "isLocked";
    public const string EngineRunning = "engineRunning";
    public const string FuelRange = "fuelRangeKm";
    public const string Cleaning = "preCleaningActive";
    public const string ClimateMinutes = "climateMinutesRemaining";
    public const string ClimateReportedAt = "climateReportedAtUnixSeconds";
    public const string MainClimateState = "mainClimateState";
    public const string AmbientTemperature = "ambientTemperatureCelsius";
    public const string ChargingOverride = "chargingOverride";
    public const string ChargingCurrent = "chargingCurrentAmps";
    public const string ChargingVoltage = "chargingVoltageVolts";
    public const string ChargingReportedAt = "chargingReportedAtUnixSeconds";
    public const string ChargingPowerReportedAt = "chargingPowerReportedAtUnixSeconds";
    public const string ChargerConnection = "chargerConnection";
    public const string ClimateRequestedTemperature = "climateRequestedTemperatureCelsius";

    /// <summary>Heating levels run from 0 (off) to 3 (high).</summary>
    public const string DriverSeatHeating = "driverSeatHeatingLevel";
    public const string SteeringWheelHeating = "steeringWheelHeatingLevel";
    public const string LocationReportedAt = "locationReportedAtUnixSeconds";

    public static IReadOnlyList<string> Openings { get; } = Array.AsReadOnly(new[]
    {
        "frontLeftDoor", "frontRightDoor", "rearLeftDoor", "rearRightDoor", "hood", "tailgate", "tankLid",
        "frontLeftWindow", "frontRightWindow", "rearLeftWindow", "rearRightWindow", "sunroof"
    });

    public static IReadOnlyList<string> Wheels { get; } =
        Array.AsReadOnly(new[] { "frontLeft", "frontRight", "rearLeft", "rearRight" });

    public static IReadOnlyList<string> Warnings { get; } = Array.AsReadOnly(new[]
    {
        "serviceWarning", "brakeFluidWarning", "coolantWarning", "oilWarning", "washerFluidWarning",
        "lowVoltageBatteryWarning", "softwareWarning", TraySignals.AlarmTriggeredKey
    });

    public static string TyrePressure(string wheel) => "tyrePressure." + wheel;
    public static string TyreReferencePressure(string wheel) => "tyreReferencePressure." + wheel;

    public static string TyreWarning(string wheel) => "tyreWarning." + wheel;

    public static string OpeningReportedAt(string opening) => opening + "ReportedAtUnixSeconds";

    public static bool? Flag(ReadingSnapshot? reading, string key) => Number(reading, key) switch
    {
        0d => false,
        1d => true,
        _ => null
    };

    public static DomainOpeningState Opening(ReadingSnapshot? reading, string key) => Number(reading, key) switch
    {
        1d => DomainOpeningState.Open,
        2d => DomainOpeningState.Closed,
        3d => DomainOpeningState.Ajar,
        _ => DomainOpeningState.Unknown
    };

    public static double? Number(ReadingSnapshot? reading, string key) =>
        reading is { } current && current.Values.TryGetValue(key, out var value)
        && value is { } number && double.IsFinite(number) ? number : null;

    /// <summary>The provider's sanitised reason code for one wire field, when it named one.
    /// Absent (including snapshots restored before reasons were carried) stays null and the
    /// caller falls back to its generic unavailable wording.</summary>
    public static string? Reason(ReadingSnapshot? reading, string field) =>
        reading is { } current && current.Reasons.TryGetValue(field, out var code)
        && !string.IsNullOrWhiteSpace(code) ? code : null;

    /// <summary>The availability reason code for this reading, when the provider named one.</summary>
    public static string? AvailabilityReason(ReadingSnapshot? reading) =>
        Reason(reading, AvailabilityStatusField);
}

public enum NowTyreWarning
{
    None = 1,
    Low,
    VeryLow,
    High,
    SensorFault
}
