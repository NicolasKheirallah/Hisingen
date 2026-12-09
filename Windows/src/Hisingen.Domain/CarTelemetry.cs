using System;
using System.Collections.Generic;

namespace Hisingen.Domain;

/// <summary>The condition a brake-pad status reading reports, without inventing a percentage.</summary>
public enum CarBrakePadState
{
    Normal,
    Low
}

/// <summary>Parking values already decoded into a reading, with only the supplied fields set.</summary>
public readonly record struct CarParkingReadings(
    double? AltitudeMeters,
    double? SpeedKmh,
    double? HeadingDegrees,
    double? AccuracyMeters)
{
    public bool IsEmpty =>
        AltitudeMeters is null && SpeedKmh is null && HeadingDegrees is null && AccuracyMeters is null;
}

/// <summary>
/// Read-only meanings for values the provider layer has already decoded into a snapshot. The wire
/// payload stays in the provider; this type only maps the resulting numbers to what the Car page
/// draws and rejects values outside the range the signal can carry.
/// </summary>
public static class CarTelemetry
{
    public const string SpeedKey = "speedKmh";
    public const string AltitudeKey = "altitudeMeters";
    public const string HeadingKey = "headingDegrees";
    public const string AccuracyKey = "accuracyMeters";
    public const string FrontBrakePadStatusKey = "frontBrakePadStatus";
    public const string RearBrakePadStatusKey = "rearBrakePadStatus";

    /// <summary>
    /// The four parking fields Volvo's location read can supply once its decoder carries them:
    /// geometry.coordinates[2] (0 means absent), properties.heading, and speed.value with its unit.
    /// The current provider stores only latitude and longitude, so the other values stay null.
    /// </summary>
    public static CarParkingReadings Parking(IReadOnlyDictionary<string, double?>? values)
    {
        if (values is not { Count: > 0 })
        {
            return default;
        }

        return new CarParkingReadings(
            Ranged(values, AltitudeKey, -1_000, 20_000),
            Ranged(values, SpeedKey, 0, 1_000),
            Ranged(values, HeadingKey, 0, 360),
            Ranged(values, AccuracyKey, 0.1, 100_000));
    }

    /// <summary>Volvo encodes a clear pad as 0 and a low pad as 1; anything else is not a reading.</summary>
    public static CarBrakePadState? BrakePad(double? encoded) => encoded switch
    {
        0d => CarBrakePadState.Normal,
        1d => CarBrakePadState.Low,
        _ => null
    };

    /// <summary>A compass point for a heading from true north, normalized for a negative or 360° value.</summary>
    public static string Cardinal(double heading)
    {
        var normalized = ((heading % 360) + 360) % 360;
        string[] points = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        return points[(int)Math.Round(normalized / 45, MidpointRounding.AwayFromZero) % 8];
    }

    private static double? Ranged(
        IReadOnlyDictionary<string, double?> values, string key, double minimum, double maximum) =>
        values.TryGetValue(key, out var value) && value is { } number
        && double.IsFinite(number) && number >= minimum && number <= maximum
            ? number
            : null;
}
