using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App;

public sealed partial class App
{
    internal VehicleCapabilityMatrix? ReadVehicleCapabilities()
    {
        if (session?.SelectedScope() is not { } scope)
        {
            return null;
        }

        var result = lastSnapshot?.Result;
        var selected = result?.Scope == scope ? result : null;
        var reading = selected?.Reading?.Snapshot;
        var readouts = selected is null ? default : VehicleReadouts.From(selected);
        var car = CarDataOf(scope);
        var polestar = polestarCommandCapabilities is { } profile && profile.Scope == scope
            && DateTimeOffset.UtcNow - profile.ReadAt < TimeSpan.FromMinutes(15) ? profile.Profile : null;
        var volvo = volvoCommandCapabilities is { } discovery && discovery.Scope == scope ? discovery.Commands : null;
        var commands = polestar?.Supported ?? volvo;
        var fleetVehicle = providers?.Fleet.Selected;
        var volvoFlags = fleetVehicle?.Scope == scope ? fleetVehicle?.VolvoCapabilities : null;
        var rows = new List<CapabilityRow>();
        // The same capability source the Now snapshot uses, so the matrix and the quick
        // controls cannot disagree about what this car reported.
        var nowCapabilities = CapabilitiesOf(reading, scope);

        bool Has(string key) => NowTelemetry.Number(reading, key) is not null;
        void Add(VehicleCapability capability, CapabilitySupport support)
        {
            var id = capability.StableId();
            rows.Add(new CapabilityRow(id, Localized("Settings.Capability.Row." + id, id), support));
        }

        var polestarFlags = polestar?.AdvertisedCapabilities ?? car?.Equipment?.AdvertisedCapabilities;
        bool? Advertised(VehicleCapability capability) =>
            polestarFlags?.TryGetValue(capability, out var support) == true
                ? support : volvoFlags?.GetValueOrDefault(capability.VolvoEnergyKey()).IsSupported;

        void Assess(VehicleCapability id, bool reported, params CommandCase[] candidates) => Add(id,
            candidates.Any(candidate => commands?.Contains(candidate) == true) ? CapabilitySupport.Discovered
                : reported ? CapabilitySupport.Reported
                : Advertised(id) switch
                {
                    true => CapabilitySupport.Advertised,
                    false => CapabilitySupport.Unsupported,
                    _ when candidates.Length > 0 && commands is not null => CapabilitySupport.NotAvailable,
                    _ => CapabilitySupport.Unknown
                });

        Assess(VehicleCapability.ClimateStartStop, Has(TraySignals.ClimateActiveKey), CommandCase.StartClimate, CommandCase.StopClimate);
        Assess(VehicleCapability.ClimateTemperature, Has(NowTelemetry.ClimateRequestedTemperature));
        Assess(VehicleCapability.SeatHeating, Has(NowTelemetry.DriverSeatHeating));
        Assess(VehicleCapability.SteeringWheelHeating, Has(NowTelemetry.SteeringWheelHeating));
        Assess(VehicleCapability.ClimateTimers, car?.ClimateSchedules is not null, CommandCase.SetClimateTimer, CommandCase.DeleteClimateTimer);
        Assess(VehicleCapability.PreCleaning, Has(NowTelemetry.Cleaning), CommandCase.StartPreCleaning, CommandCase.StopPreCleaning);
        Assess(VehicleCapability.ChargeTarget, readouts.ChargeTargetPercentage is not null, CommandCase.SetChargeTarget);
        Assess(VehicleCapability.ChargingCurrentLimit, Has(VolvoProvider.ChargingCurrentLimitKey), CommandCase.SetAmpLimit);
        Assess(VehicleCapability.ChargingSchedule, car?.GlobalChargingSchedules is not null, CommandCase.SetGlobalChargeTimer);
        Assess(VehicleCapability.ChargingScheduleOverride, Has(NowTelemetry.ChargingOverride), CommandCase.StartChargingOverride, CommandCase.StopChargingOverride);
        Assess(VehicleCapability.ChargeLocations, car?.ChargeLocations is not null, CommandCase.CreateChargeLocationAtCar,
            CommandCase.UpdateChargeLocationAlias, CommandCase.UpdateChargeLocationAmpLimit,
            CommandCase.UpdateChargeLocationMinimumSoc, CommandCase.SetChargeLocationOptimisedCharging, CommandCase.DeleteChargeLocation);
        Assess(VehicleCapability.Locks, Has(NowTelemetry.Locked), CommandCase.Lock, CommandCase.Unlock);
        Assess(VehicleCapability.RemoteUnlock, false, CommandCase.Unlock);
        Assess(VehicleCapability.ReducedGuardLock, false, CommandCase.LockReducedGuard);
        Assess(VehicleCapability.Trunk,
            NowTelemetry.Opening(reading, "tailgate") != DomainOpeningState.Unknown,
            CommandCase.UnlockTrunk, CommandCase.OpenTailgate, CommandCase.CloseTailgate);
        Assess(VehicleCapability.Windows,
            nowCapabilities.Contains(NowCapability.Windows)
                || NowTelemetry.Openings.Where(key => key.EndsWith("Window", StringComparison.Ordinal)).Any(Has),
            CommandCase.OpenWindows, CommandCase.CloseWindows);
        Assess(VehicleCapability.HonkAndFlash,
            nowCapabilities.Contains(NowCapability.HonkAndFlash),
            CommandCase.HonkAndFlash, CommandCase.HonkHorn, CommandCase.FlashLights);
        Assess(VehicleCapability.ExteriorStatus, Has(NowTelemetry.Locked) || NowTelemetry.Openings.Any(Has));
        Assess(VehicleCapability.TyrePressureValues, NowTelemetry.Wheels.Any(wheel => Has(NowTelemetry.TyrePressure(wheel))));
        Assess(VehicleCapability.ServiceWarnings, car?.Health is not null || NowTelemetry.Warnings.Any(Has));
        Assess(VehicleCapability.TripMeters, car?.Trips is not null || Has(VolvoProvider.OdometerKey));
        Assess(VehicleCapability.BatteryChargeLevel, readouts.BatteryPercentage is not null);
        Assess(VehicleCapability.ElectricRange, readouts.RangeKilometers is not null);
        Assess(VehicleCapability.ChargerConnectionStatus, Has(NowTelemetry.ChargerConnection) || Has(TraySignals.PluggedInKey));
        Assess(VehicleCapability.ChargingSystemStatus, readouts.ChargingState != DomainChargingState.Unknown);
        Assess(VehicleCapability.ChargingType, false);
        Assess(VehicleCapability.ChargerPowerStatus, false);
        Assess(VehicleCapability.ChargingPower, readouts.ChargingPowerWatts is not null);
        Assess(VehicleCapability.EstimatedChargingTimeToTarget, Has(VolvoProvider.EstimatedChargingTimeKey));
        Assess(VehicleCapability.Connectivity, car?.Connectivity is not null);
        Assess(VehicleCapability.SoftwareStatus, car?.Software is not null || car?.Equipment?.InstalledSoftwareVersion is not null);
        Assess(VehicleCapability.SoftwareInstallControl, false, CommandCase.ScheduleOta, CommandCase.InstallOtaNow, CommandCase.CancelOta);
        Assess(VehicleCapability.EngineStart, false, CommandCase.StartEngine, CommandCase.StopEngine);
        return new VehicleCapabilityMatrix(selected?.IsCached == true, rows);
    }
}
