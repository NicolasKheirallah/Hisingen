using System;

namespace Hisingen.Domain;

/// <summary>Kinds recognised from a Volvo charging-status token.</summary>
public enum VolvoChargingStateKind
{
    Unknown,
    Charging,
    SmartCharging,
    Paused,
    Scheduled,
    Idle,
    Complete,
    Discharging,
    Fault
}

/// <summary>
/// A decoded Volvo charging state. An unrecognised token keeps the text the provider sent as well
/// as the normalised key used for matching, so a caller can report the token without presenting a
/// guess as a state the app understands.
/// </summary>
public readonly record struct VolvoChargingState(
    VolvoChargingStateKind Kind,
    string RawValue,
    string NormalizedKey)
{
    private const string V2Prefix = "CHARGING_STATUS_V2_";
    private const string StatusPrefix = "CHARGING_STATUS_";

    /// <summary>Decode a raw status token; a missing or empty token stays unknown.</summary>
    public static VolvoChargingState FromRaw(string? raw)
    {
        var original = raw ?? string.Empty;
        var key = Normalize(original);
        var kind = key switch
        {
            // The three "X_WILL_COMPLETE" spellings are the older Polestar/Volvo gateway form of
            // SCHEDULED_*; both reach the same state.
            "CHARGING" or "CHARGING_TOWARDS_MIN_SOC" or "CHARGING_IS_EN_ROUTE" or "FAST_CHARGING"
                => VolvoChargingStateKind.Charging,
            "SMART_CHARGING" or "SMART_CHARGING_WILL_NOT_FINISH"
                => VolvoChargingStateKind.SmartCharging,
            "SMART_CHARGING_PAUSED" or "CHARGING_PAUSED" or "PAUSED"
                => VolvoChargingStateKind.Paused,
            "SCHEDULED" or "SCHEDULED_WILL_COMPLETE" or "SCHEDULED_CANNOT_COMPLETE"
                or "SCHEDULED_CHARGING_WILL_COMPLETE" or "SCHEDULED_CHARGING_CANNOT_COMPLETE"
                => VolvoChargingStateKind.Scheduled,
            "IDLE" or "NOT_CHARGING"
                => VolvoChargingStateKind.Idle,
            "DONE" or "CHARGE_LEVEL_IS_GOOD_TO_GO" or "CHARGING_COMPLETE" or "FULLY_CHARGED"
                => VolvoChargingStateKind.Complete,
            "DISCHARGING" or "V2H" or "V2L" or "DISCHARGING_V2H" or "DISCHARGING_V2L"
                => VolvoChargingStateKind.Discharging,
            "ERROR" or "FAULT" or "CHARGING_ERROR"
                => VolvoChargingStateKind.Fault,
            _ => VolvoChargingStateKind.Unknown
        };

        return new VolvoChargingState(kind, original, key);
    }

    /// <summary>False for a provider token the app cannot vouch for.</summary>
    public bool IsRecognized => Kind != VolvoChargingStateKind.Unknown;

    public bool IsActivelyCharging =>
        Kind is VolvoChargingStateKind.Charging or VolvoChargingStateKind.SmartCharging;

    private static string Normalize(string raw)
    {
        var key = raw.Trim().ToUpperInvariant();
        while (true)
        {
            // The V2 spelling must go first: the shorter prefix is a prefix of it.
            if (key.StartsWith(V2Prefix, StringComparison.Ordinal))
            {
                key = key[V2Prefix.Length..];
                continue;
            }

            if (key.StartsWith(StatusPrefix, StringComparison.Ordinal))
            {
                key = key[StatusPrefix.Length..];
                continue;
            }

            return key;
        }
    }
}

/// <summary>Powertrain kinds used by the shared vehicle model.</summary>
public enum VolvoDrivetrainKind
{
    Unknown,
    Bev,
    Phev,
    Ice,
    MildHybrid
}

/// <summary>The sanitised vehicle-detail fields discovery reads.</summary>
/// <remarks>
/// A reported battery capacity is carried for callers but never used to infer a drivetrain: a
/// plug-in hybrid and a battery-electric car can both report a pack, so guessing from the number
/// would turn an unknown fuel type into a confident but wrong answer.
/// </remarks>
public readonly record struct VolvoVehicleDescriptor(
    string? FuelType,
    string? DriveType,
    string? Model,
    int? ModelYear,
    double? ReportedBatteryCapacityKwh);

/// <summary>Factory figures for a plug-in pack. A missing figure stays null, never zero.</summary>
public readonly record struct VolvoPhevBatteryReference(
    double NominalKwh,
    double UsableKwh,
    double? ElectricWltpKm);

/// <summary>A discovered drivetrain plus any factory plug-in battery figures that go with it.</summary>
public readonly record struct VolvoDrivetrain(
    VolvoDrivetrainKind Kind,
    VolvoPhevBatteryReference? PhevBattery)
{
    public bool IsKnown => Kind != VolvoDrivetrainKind.Unknown;

    public bool HasElectricRange => Kind is VolvoDrivetrainKind.Bev
        or VolvoDrivetrainKind.Phev or VolvoDrivetrainKind.MildHybrid;

    public bool HasFuelRange => Kind is VolvoDrivetrainKind.Ice
        or VolvoDrivetrainKind.Phev or VolvoDrivetrainKind.MildHybrid;

    /// <summary>
    /// Discover a drivetrain from sanitised vehicle details. Missing, blank and literal
    /// "null"/"undefined" fields leave the kind unknown rather than selecting a default.
    /// </summary>
    public static VolvoDrivetrain Discover(VolvoVehicleDescriptor fields)
    {
        var fuelType = VolvoTelemetry.Meaningful(fields.FuelType);
        var driveType = VolvoTelemetry.Meaningful(fields.DriveType);
        var kind = Classify(fuelType);
        if (kind == VolvoDrivetrainKind.Unknown)
        {
            kind = Classify(driveType);
        }

        var model = VolvoTelemetry.Meaningful(fields.Model)?.ToUpperInvariant();
        var battery = kind == VolvoDrivetrainKind.Phev
            ? PhevReference(model, fields.ModelYear)
            : null;
        return new VolvoDrivetrain(kind, battery);
    }

    private static VolvoDrivetrainKind Classify(string? token)
    {
        if (token is null)
        {
            return VolvoDrivetrainKind.Unknown;
        }

        var raw = token.ToUpperInvariant();
        // Volvo reports NONE when it has no fuel string. Other Volvo integrations treat that as
        // a battery car, so it skips the fuel read; an ICE car reporting it would lose that read.
        if (raw == "NONE")
        {
            return VolvoDrivetrainKind.Bev;
        }

        var hasElectric = raw.Contains("ELECTRIC", StringComparison.Ordinal)
            || raw.Contains("BEV", StringComparison.Ordinal)
            || raw.Contains("EV", StringComparison.Ordinal);
        var hasFuel = raw.Contains("PETROL", StringComparison.Ordinal)
            || raw.Contains("DIESEL", StringComparison.Ordinal)
            || raw.Contains("GASOLINE", StringComparison.Ordinal)
            || raw.Contains("BENZIN", StringComparison.Ordinal);
        var isPlugIn = raw.Contains("PLUG", StringComparison.Ordinal)
            || raw.Contains("PHEV", StringComparison.Ordinal)
            || (raw.Contains("RECHARGE", StringComparison.Ordinal) && hasFuel);
        var isMildHybrid = raw.Contains("MHEV", StringComparison.Ordinal)
            || raw.Contains("MILD", StringComparison.Ordinal)
            || (raw.Contains("HYBRID", StringComparison.Ordinal) && !isPlugIn);

        if (hasElectric && hasFuel)
        {
            return isMildHybrid ? VolvoDrivetrainKind.MildHybrid : VolvoDrivetrainKind.Phev;
        }

        if (isPlugIn)
        {
            return VolvoDrivetrainKind.Phev;
        }

        if (isMildHybrid)
        {
            return VolvoDrivetrainKind.MildHybrid;
        }

        if (hasElectric)
        {
            return VolvoDrivetrainKind.Bev;
        }

        return hasFuel ? VolvoDrivetrainKind.Ice : VolvoDrivetrainKind.Unknown;
    }

    private static VolvoPhevBatteryReference? PhevReference(string? model, int? modelYear)
    {
        if (model is null)
        {
            return null;
        }

        if (model == "XC40")
        {
            // CMA T4/T5 Twin Engine and T5 Recharge: 10.7 kWh gross, 8.5 kWh usable. The headline
            // electric WLTP is 45 km; this pack did not take the 2022 SPA enlargement.
            return new VolvoPhevBatteryReference(10.7, 8.5, 45.0);
        }

        if (model is "XC60" or "XC90" or "S60" or "S90" or "V60" or "V90")
        {
            // An unknown model year has no honest year-specific figure. Returning zero here used
            // to look like a reference while silently understating every range estimate.
            if (modelYear is not { } year)
            {
                return null;
            }

            return year >= 2022
                ? new VolvoPhevBatteryReference(18.8, 14.9, null)
                : new VolvoPhevBatteryReference(11.6, 9.1, null);
        }

        return null;
    }
}

/// <summary>How much of a requested Volvo sweep actually answered.</summary>
public enum VolvoTelemetryCompleteness
{
    Complete,
    Partial,
    Unavailable
}

/// <summary>Three-state capability answer: an absent flag is not the same as an unsupported one.</summary>
public enum VolvoCapabilityStatus
{
    Unknown,
    Supported,
    Unavailable
}

public readonly record struct VolvoCapabilityFlag(bool? IsSupported)
{
    public VolvoCapabilityStatus Status => IsSupported switch
    {
        true => VolvoCapabilityStatus.Supported,
        false => VolvoCapabilityStatus.Unavailable,
        _ => VolvoCapabilityStatus.Unknown
    };
}

/// <summary>
/// Deterministic Volvo decoding helpers. No transport, clock or provider state is involved: the
/// same inputs always produce the same domain values.
/// </summary>
public static class VolvoTelemetry
{
    /// <summary>The source's kilometres-per-mile conversion (VolvoModels.rangeKm and speedKmH).</summary>
    public const double KilometersPerMile = 1.609344;

    /// <summary>Which canonical unit a provider reading is stored in.</summary>
    public enum ReadingUnitKind
    {
        None,
        Length,
        Speed,
        Power
    }

    /// <summary>
    /// Collapse blank, whitespace-only and the literal "null"/"undefined" strings Volvo sometimes
    /// sends in place of an absent descriptor.
    /// </summary>
    public static string? Meaningful(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0
            || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("undefined", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed;
    }

    /// <summary>
    /// A numeric reading is usable only when the provider reported a finite value and did not
    /// mark the field as errored. A missing reading stays null instead of becoming zero.
    /// </summary>
    public static double? ReadNumber(double? value, string? status)
    {
        if (value is not { } number || !double.IsFinite(number))
        {
            return null;
        }

        // A bare scalar has no status key and is still a reading; only an explicit non-OK status
        // disqualifies it.
        if (status is { } raw && !string.Equals(raw.Trim(), "OK", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return number;
    }

    /// <summary>
    /// Reads a number and converts the provider's reported unit into the snapshot's canonical unit:
    /// miles and mph into kilometres and km/h, kilowatts into watts. An absent or unrecognised unit
    /// is taken as already canonical; a missing, errored or non-finite reading stays null.
    /// </summary>
    public static double? ReadNumber(
        double? value, string? status, string? unit, ReadingUnitKind unitKind)
    {
        if (ReadNumber(value, status) is not { } number)
        {
            return null;
        }

        var reported = Meaningful(unit)?.ToUpperInvariant();
        return unitKind switch
        {
            ReadingUnitKind.Length when reported is "MI" or "MILE" or "MILES" =>
                number * KilometersPerMile,
            ReadingUnitKind.Speed when reported is "MPH" or "MILES/HOUR" or "MILES PER HOUR" =>
                number * KilometersPerMile,
            ReadingUnitKind.Power when reported is "KW" or "KILOWATT" or "KILOWATTS" =>
                number * 1000,
            _ => number
        };
    }

    /// <summary>
    /// Reads an energy-consumption field and normalises it to kWh/100 km. Volvo reports Wh/km,
    /// kWh/km or kWh/100 mi depending on the vehicle and market; an absent or unrecognised unit
    /// is taken as already canonical, and a missing or errored reading stays null.
    /// </summary>
    public static double? ConsumptionKwhPer100Km(double? value, string? unit)
    {
        if (ReadNumber(value, null) is not { } amount)
        {
            return null;
        }

        var reported = Meaningful(unit)?.ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
        return reported switch
        {
            "wh/km" => amount / 10,
            "kwh/km" => amount * 100,
            "kwh/100mi" or "kwh/100miles" => amount / KilometersPerMile,
            _ => amount
        };
    }

    /// <summary>
    /// A rate-limited or failed request is unavailable even if some fields survived. With no such
    /// failure, every requested field must answer before a sweep can be called complete.
    /// </summary>
    public static VolvoTelemetryCompleteness AssessCompleteness(
        bool rateLimited,
        bool requestFailed,
        params bool[] fieldAnswered)
    {
        if (rateLimited || requestFailed)
        {
            return VolvoTelemetryCompleteness.Unavailable;
        }

        return fieldAnswered is null || fieldAnswered.Length == 0 || fieldAnswered.Any(answered => !answered)
            ? VolvoTelemetryCompleteness.Partial
            : VolvoTelemetryCompleteness.Complete;
    }
}
