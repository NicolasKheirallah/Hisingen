using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App.Views.Car;

/// <summary>
/// The battery diagnostics card: only the keys the car reported become rows. A missing power
/// module, consumption, energy, power limit or cold-battery answer is omitted instead of being
/// drawn as an empty "not reported" row.
/// </summary>
public static class CarBatteryDiagnostics
{
    public static CarInfoCard? Build(
        ReadingSnapshot? reading,
        string source,
        FormatPolicy format,
        Func<string, string, string> localized)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(localized);
        var at = ReadingTime(reading, "chargingReportedAtUnixSeconds")
            ?? ReadingTime(reading, "reportedAtUnixSeconds");
        var rows = new List<CarInfoReading>();
        void Add(string label, string? value, bool warning = false, string? reason = null,
            DateTimeOffset? when = null)
        {
            if (!string.IsNullOrWhiteSpace(value) || reason is not null)
            {
                rows.Add(new CarInfoReading(
                    label, value, source, when ?? at, reason, isWarning: warning));
            }
        }

        string Minutes(double minutes) => string.Format(CultureInfo.CurrentCulture,
            localized("Car.Info.Minutes", "{0:0} min"), minutes);

        if (Number(reading, VolvoProvider.BatteryChargeLevelKey, "battery") is { } battery)
        {
            Add(localized("Car.Info.StateOfCharge", "State of charge"),
                string.Format(CultureInfo.CurrentCulture, "{0:0} %", battery));
        }

        if (Number(reading, "targetSoc", VolvoProvider.TargetChargeLevelKey) is { } target)
        {
            Add(localized("Car.Info.ChargeTarget", "Charge target"),
                string.Format(CultureInfo.CurrentCulture, "{0:0} %", target));
        }

        Add(localized("Car.Info.PowerModule", "Power module"),
            Number(reading, "chargerPowerState") switch
            {
                1d => localized("Car.Info.PowerNoPower", "No power"),
                2d => localized("Car.Info.PowerInitializing", "Initializing"),
                3d => localized("Car.Info.PowerAvailable", "Available"),
                4d => localized("Car.Info.PowerProviding", "Providing power"),
                5d => localized("Car.Info.PowerFault", "Fault"),
                _ => null
            },
            warning: Number(reading, "chargerPowerState") == 5);

        // The portal and C3 decoders both supply the connection and type beside the power
        // module state; neither was drawn, so a connected DC session read as power-only.
        Add(localized("Car.Info.ChargerConnection", "Charger connection"),
            Number(reading, NowTelemetry.ChargerConnection) switch
            {
                0d => localized("Car.Info.ChargerConnected", "Connected"),
                1d => localized("Car.Info.ChargerDisconnected", "Disconnected"),
                2d => localized("Car.Info.ChargerFault", "Fault"),
                _ => null
            },
            warning: Number(reading, NowTelemetry.ChargerConnection) == 2d);
        Add(localized("Car.Info.ChargingType", "Charging type"),
            Number(reading, "chargingType") switch
            {
                1d => localized("Car.Info.ChargingTypeNone", "None"),
                2d => "AC",
                3d => "DC",
                4d => localized("Car.Info.ChargingTypeWireless", "Wireless"),
                _ => null
            });

        if (Number(reading, "chargingPowerWatts") is { } watts)
        {
            Add(localized("Car.Info.ChargingPower", "Charging power"),
                string.Format(CultureInfo.CurrentCulture, "{0:0.#} kW", watts / 1000));
        }

        AddReading(rows, reading, NowTelemetry.ChargingCurrent,
            localized("Car.Info.ChargingCurrent", "Charging current"), "A", source, at);
        AddReading(rows, reading, NowTelemetry.ChargingVoltage,
            localized("Car.Info.ChargingVoltage", "Charging voltage"), "V", source, at);
        if (Number(reading, "minutesToTarget") is { } toTarget)
        {
            Add(localized("Car.Info.TimeToTarget", "Time to target"), Minutes(toTarget));
        }

        if (Number(reading, "minutesToTargetDistance") is { } toTargetDistance)
        {
            Add(localized("Car.Info.TimeToTargetDistance", "Time to target distance"),
                Minutes(toTargetDistance));
        }

        if (Number(reading, "minutesToMinimumSoc") is { } toMinimum)
        {
            Add(localized("Car.Info.TimeToMinimumSoc", "Time to minimum SOC"), Minutes(toMinimum));
        }

        if (Number(reading, "minutesToFull") is { } toFull)
        {
            Add(localized("Car.Info.TimeToFull", "Time to full"), Minutes(toFull));
        }

        Add(localized("Car.Info.AverageConsumption", "Average consumption"),
            Number(reading, "averageConsumption") is { } average
                ? format.FormatConsumption(average) : null);
        Add(localized("Car.Info.AverageSinceCharge", "Average since last charge"),
            Number(reading, "averageConsumptionSinceCharge") is { } sinceCharge
                ? format.FormatConsumption(sinceCharge) : null);
        Add(localized("Car.Info.AverageAutomatic", "Average (automatic trip)"),
            Number(reading, "averageConsumptionAutomatic") is { } automatic
                ? format.FormatConsumption(automatic) : null);
        Add(localized("Car.Info.EnergySinceCharge", "Energy since charge"),
            Number(reading, "energyUsedSinceChargeWh") is { } usedWh
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.0} kWh", usedWh / 1000) : null);
        Add(localized("Car.Info.EnergyManualTrip", "Energy (TM)"),
            Number(reading, "energyUsedManualTripWh") is { } manualWh
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.0} kWh", manualWh / 1000) : null);
        Add(localized("Car.Info.EnergyAutomaticTrip", "Energy (AT)"),
            Number(reading, "energyUsedAutomaticTripWh") is { } automaticWh
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.0} kWh", automaticWh / 1000) : null);

        string? Breakdown(string prefix)
        {
            var parts = new List<string>();
            foreach (var (suffix, label) in new[]
            {
                ("Driving", localized("Car.Info.Driving", "Driving")),
                ("Climate", localized("Car.Info.Climate", "Climate")),
                ("Battery", localized("Car.Info.Battery", "Battery")),
                ("Other", localized("Car.Info.Other", "Other"))
            })
            {
                var wh = Number(reading, prefix + suffix + "Wh");
                var percent = Number(reading, prefix + "Percent" + suffix);
                if (wh is null && percent is null)
                {
                    continue;
                }

                var pieces = new List<string> { label };
                if (wh is { } energy)
                {
                    pieces.Add(string.Format(CultureInfo.CurrentCulture, "{0:0.0} kWh", energy / 1000));
                }

                if (percent is { } share)
                {
                    pieces.Add(string.Format(CultureInfo.CurrentCulture, "({0:0} %)", share));
                }

                parts.Add(string.Join(" ", pieces));
            }

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }

        Add(localized("Car.Info.EnergyUseManual", "Energy use (TM)"), Breakdown("energyManualTrip"));
        Add(localized("Car.Info.EnergyUseAutomatic", "Energy use (AT)"), Breakdown("energyAutomaticTrip"));
        Add(localized("Car.Info.EnergyUseSinceCharge", "Energy use (since charge)"),
            Breakdown("energySinceCharge"));
        Add(localized("Car.Info.PowerLimit", "Power limit"),
            Number(reading, "powerLimitKw") is { } limit
                ? string.Format(CultureInfo.CurrentCulture, "{0:0} kW", limit) : null);
        Add(localized("Car.Info.EnergyAvailable", "Energy available"),
            Number(reading, "energyAvailableKwh") is { } available
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", available) : null);
        Add(localized("Car.Info.EnergyAvailableIncrease", "Energy available increase"),
            Number(reading, "energyAvailableIncreaseKwh") is { } increase
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} kWh", increase) : null);
        Add(localized("Car.Info.ColdBattery", "Cold battery"),
            Number(reading, "coldBatteryStatus") switch
            {
                1d => localized("Car.Info.ColdNormal", "Normal"),
                2d => localized("Car.Info.ColdPredicted", "Cold predicted"),
                3d => localized("Car.Info.ColdLowSocPredicted", "Cold and low charge predicted"),
                4d => localized("Car.Info.Cold", "Cold"),
                5d => localized("Car.Info.ColdLowSoc", "Cold and low charge"),
                _ => null
            },
            warning: Number(reading, "coldBatteryStatus") is 4d or 5d);
        Add(localized("Car.Info.BatteryPreconditioning", "Battery preconditioning"),
            Number(reading, "batteryPreconditioningStatus") switch
            {
                1d => localized("Car.Info.PreconditioningOff", "Off"),
                2d => localized("Car.Info.PreconditioningFinished", "Finished"),
                3d => localized("Car.Info.PreconditioningOn", "On"),
                4d => localized("Car.Info.PreconditioningOptimal", "Temperature optimal"),
                5d => localized("Car.Info.PreconditioningUnavailable", "Unavailable"),
                _ => null
            });
        if (Number(reading, "batteryPreconditioningEndsAtUnixSeconds") is { } preconditionEnds
            && preconditionEnds is >= 1 and <= 253402300799)
        {
            Add(localized("Car.Info.PreconditioningEnds", "Conditioning ends"),
                DateTimeOffset.FromUnixTimeSeconds((long)preconditionEnds).ToLocalTime()
                    .ToString("g", CultureInfo.CurrentCulture));
        }

        return rows.Count == 0
            ? null
            : new CarInfoCard("battery-diagnostics",
                localized("Car.Info.BatteryDiagnostics", "Battery diagnostics"), "Battery", rows,
                new CarInfoProvenance(source, at));
    }

    private static void AddReading(
        ICollection<CarInfoReading> rows, ReadingSnapshot? reading, string key,
        string label, string unit, string source, DateTimeOffset? at)
    {
        if (Number(reading, key) is { } value)
        {
            rows.Add(new CarInfoReading(label,
                string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", value, unit), source, at));
        }
    }

    private static double? Number(ReadingSnapshot? reading, params string[] keys)
    {
        if (reading is not { } snapshot)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (snapshot.Values.TryGetValue(key, out var value)
                && value is { } number && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static DateTimeOffset? ReadingTime(ReadingSnapshot? reading, string key) =>
        Number(reading, key) is >= 0 and <= 253402300799 and { } value
            ? DateTimeOffset.FromUnixTimeSeconds((long)value) : null;
}
