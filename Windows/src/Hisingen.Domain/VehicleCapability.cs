using System.Text.Json;

namespace Hisingen.Domain;

public enum VehicleCapability
{
    ClimateStartStop,
    ClimateTemperature,
    SeatHeating,
    SteeringWheelHeating,
    ClimateTimers,
    PreCleaning,
    ChargeTarget,
    ChargingCurrentLimit,
    ChargingSchedule,
    ChargingScheduleOverride,
    ChargeLocations,
    Locks,
    RemoteUnlock,
    ReducedGuardLock,
    Trunk,
    Windows,
    HonkAndFlash,
    ExteriorStatus,
    TyrePressureValues,
    ServiceWarnings,
    TripMeters,
    BatteryChargeLevel,
    ElectricRange,
    ChargerConnectionStatus,
    ChargingSystemStatus,
    ChargingType,
    ChargerPowerStatus,
    ChargingPower,
    EstimatedChargingTimeToTarget,
    Connectivity,
    SoftwareStatus,
    SoftwareInstallControl,
    EngineStart,
}

public static class VehicleCapabilityCatalog
{
    public const string CsvHeader = "capability,title,support";

    public static string StableId(this VehicleCapability capability) => JsonNamingPolicy.CamelCase.ConvertName(capability.ToString());

    public static string VolvoEnergyKey(this VehicleCapability capability) => capability switch
    {
        VehicleCapability.ChargeTarget => "targetBatteryChargeLevel",
        VehicleCapability.ChargingSystemStatus => "chargingStatus",
        VehicleCapability.EstimatedChargingTimeToTarget => "estimatedChargingTimeToTargetBatteryChargeLevel",
        _ => capability.StableId()
    };
}
