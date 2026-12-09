using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>The stored families that share the observed-history sections.</summary>
public enum HistoryObservationFamily
{
    Fuel,
    Warning,
    Activity,
    Tyre,
    AirCleaning,
    AirQuality,
    Cabin,
    Health,
    Diagnostic,
    BatteryLevel,
    Connectivity,
    Software,
    EnergyBreakdown,
    Other
}

/// <summary>One decoded observation. Absent values stay null rather than becoming zero.</summary>
public sealed record HistoryFamilyObservation(
    HistoryObservationFamily Family,
    DateTimeOffset At,
    string Title,
    string? Value = null,
    string? Note = null,
    double? OdometerKm = null,
    double? Cost = null);

/// <summary>What the stored telemetry actually covers, and whether that coverage is thin.</summary>
public sealed record HistoryCoverage(
    DateTimeOffset From,
    DateTimeOffset To,
    int SampledDays,
    int ExpectedDays,
    string? ConfidenceNote = null);

/// <summary>Every decoded family for one scope. Each list is newest first.</summary>
public sealed record StoredHistoryFamilies(
    IReadOnlyList<HistoryFamilyObservation> Observations,
    IReadOnlyList<FuelFill> FuelFills,
    IReadOnlyList<BatteryHealthRecord> BatteryHealth,
    IReadOnlyList<MaintenanceEntry> Maintenance,
    HistoryCoverage? Coverage)
{
    public static StoredHistoryFamilies Empty { get; } = new(
        [], [], [], [], null);
}

/// <summary>
/// Decodes the history kinds the Windows recorder can hold but the Log page did not show. The
/// parsers accept the shapes the macOS importer and the recorder write, and skip a row they
/// cannot understand instead of inventing a reading or a zero.
/// </summary>
public static class HistoryFamilies
{
    public static StoredHistoryFamilies Read(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        int limit = 2_000,
        double? referenceCapacityKwh = null,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        var observations = new List<HistoryFamilyObservation>();
        var fuel = new List<FuelFill>();
        var health = new List<BatteryHealthRecord>();
        var maintenance = new List<MaintenanceEntry>();

        foreach (var record in store.Read(scope, HistoryKind.Fuel, limit: limit))
        {
            if (ParseFuel(record) is { } entry)
            {
                if (entry.Fill is { } fill)
                {
                    fuel.Add(fill);
                }

                observations.Add(entry.Observation);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.Warning, limit: limit))
        {
            if (ParseObservation(record, HistoryObservationFamily.Warning) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.Activity, limit: limit))
        {
            if (ParseObservation(record, null) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.Diagnostic, limit: limit))
        {
            if (ParseObservation(record, HistoryObservationFamily.Diagnostic) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.TyrePressure, limit: limit))
        {
            if (ParseTyre(record) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.AirQuality, limit: limit))
        {
            if (ParseAirQuality(record) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.CabinClimate, limit: limit))
        {
            if (ParseCabin(record) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.Connectivity, limit: limit))
        {
            if (ParseObservation(record, HistoryObservationFamily.Connectivity) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.SoftwareVersion, limit: limit))
        {
            if (ParseObservation(record, HistoryObservationFamily.Software) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.BatteryLevel, limit: limit))
        {
            if (ParseBatteryLevel(record) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.EnergyBreakdown, limit: limit))
        {
            if (ParseObservation(record, HistoryObservationFamily.EnergyBreakdown) is { } entry)
            {
                observations.Add(entry);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.Health, limit: limit))
        {
            if (ParseHealth(record, record.Id, referenceCapacityKwh) is { } parsed)
            {
                if (parsed.Record is { } reading)
                {
                    health.Add(reading);
                }

                if (parsed.Observation is { } entry)
                {
                    observations.Add(entry);
                }
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.Maintenance, limit: limit))
        {
            if (ParseMaintenance(record) is { } entry)
            {
                if (entry.Entry is { } item)
                {
                    maintenance.Add(item);
                }

                observations.Add(entry.Observation);
            }
        }

        var coverage = Coverage(store, scope, zone);
        return new StoredHistoryFamilies(
            observations.OrderByDescending(item => item.At).ToArray(),
            fuel.OrderByDescending(item => item.Date).ToArray(),
            health.OrderByDescending(item => item.Timestamp).ToArray(),
            maintenance.OrderByDescending(item => item.Date).ToArray(),
            coverage);
    }

    private static (FuelFill? Fill, HistoryFamilyObservation Observation)? ParseFuel(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "date", "filledAt", "timestamp") ?? record.RecordedAt;
        var liters = Number(root, "liters", "litres", "litersFilled", "volumeLiters");
        var price = Number(root, "pricePerLiter", "price", "pricePerLitre");
        var odometer = Number(root, "odometerKm", "odometer");
        var station = Text(root, "station", "location", "locationName");
        var observation = new HistoryFamilyObservation(
            HistoryObservationFamily.Fuel, at,
            string.IsNullOrWhiteSpace(station) ? "Fuel fill" : station.Trim(),
            liters is { } volume ? volume.ToString("0.0", CultureInfo.InvariantCulture) + " L" : null,
            price is { } unit ? unit.ToString("0.00", CultureInfo.InvariantCulture) + "/L" : null,
            odometer, liters is { } fillVolume && price is { } fillPrice ? fillVolume * fillPrice : null);
        return liters is > 0 && price is >= 0
            ? (new FuelFill(record.Id, at, liters.Value, price.Value, odometer), observation)
            : (null, observation);
    }

    private static HistoryFamilyObservation? ParseObservation(
        HistoryRecord record, HistoryObservationFamily? forcedFamily)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "timestamp", "reportedAt", "firstSeen", "clearedAt", "at", "date",
            "executedAt")
            ?? record.RecordedAt;
        var family = forcedFamily ?? FamilyOf(Text(root, "kind", "type", "category", "family"));
        var title = Text(root, "title", "message", "name", "code", "warning", "activity")
            ?? DefaultTitle(family);
        var value = Text(root, "value", "severity", "status", "state");
        var detail = Text(root, "note", "details", "description", "detail", "code");
        var clearedAt = Time(root, "clearedAt", "cleared_at");
        if (root.TryGetProperty("isOpen", out var isOpen)
            && isOpen.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = isOpen.GetBoolean() ? "Active" : "Clear";
        }

        if (root.TryGetProperty("active", out var active)
            && active.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = active.GetBoolean() ? "Active" : "Clear";
        }

        if (root.TryGetProperty("cleared", out var cleared)
            && cleared.ValueKind is JsonValueKind.True or JsonValueKind.False
            && cleared.GetBoolean())
        {
            value = "Clear";
        }

        if (clearedAt is { } clearedStamp)
        {
            value = "Clear";
            detail = Join(detail, "Cleared "
                + clearedStamp.ToUniversalTime().ToString(
                    "yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture));
        }
        else if (root.TryGetProperty("clearedAt", out var clearedField)
            && clearedField.ValueKind is JsonValueKind.Null)
        {
            value ??= "Active";
        }

        return new HistoryFamilyObservation(family, at, title.Trim(), value, detail,
            Number(root, "odometerKm", "odometer"));
    }

    private static string? Join(params string?[] parts)
    {
        var text = string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
        return text.Length == 0 ? null : text;
    }

    private static HistoryFamilyObservation? ParseTyre(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "reportedAt", "timestamp", "measuredAt") ?? record.RecordedAt;
        var position = Text(root, "position", "wheel", "corner");
        var pressure = Number(root, "kilopascals", "kPa", "pressureKpa", "pressure");
        if (pressure is not > 0)
        {
            return null;
        }

        var reference = Number(root, "referenceKilopascals", "referenceKpa");
        var value = pressure.Value.ToString("0", CultureInfo.InvariantCulture) + " kPa";
        if (reference is > 0 && pressure.Value < reference.Value * 0.8)
        {
            value += " · low";
        }

        return new HistoryFamilyObservation(
            HistoryObservationFamily.Tyre, at,
            string.IsNullOrWhiteSpace(position) ? "Tyre pressure" : PositionTitle(position),
            value, reference is > 0 ? "Reference " + reference.Value.ToString("0", CultureInfo.InvariantCulture) + " kPa" : null);
    }

    private static HistoryFamilyObservation? ParseAirQuality(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "reportedAt", "timestamp") ?? record.RecordedAt;
        var aqi = Number(root, "airQualityIndex", "aqi");
        var pm25 = Number(root, "particulateMatter25", "pm25");
        var pm10 = Number(root, "particulateMatter10", "pm10");
        var filter = Number(root,
            "filterRemainingPercent", "filterRemaining", "filterPercent");
        var parts = new List<string>();
        if (aqi is { } index)
        {
            parts.Add("AQI " + index.ToString("0", CultureInfo.InvariantCulture));
        }

        if (pm25 is { } fine)
        {
            parts.Add("PM2.5 " + fine.ToString("0.#", CultureInfo.InvariantCulture));
        }

        if (pm10 is { } coarse)
        {
            parts.Add("PM10 " + coarse.ToString("0.#", CultureInfo.InvariantCulture));
        }

        if (filter is { } life)
        {
            parts.Add("Filter " + life.ToString("0", CultureInfo.InvariantCulture) + " %");
        }

        return parts.Count == 0
            ? null
            : new HistoryFamilyObservation(
                HistoryObservationFamily.AirQuality, at, "Air quality", string.Join(" · ", parts));
    }

    private static HistoryFamilyObservation? ParseCabin(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "reportedAt", "timestamp") ?? record.RecordedAt;
        var interior = Number(root, "interiorCelsius", "interiorTemperatureCelsius");
        var requested = Number(root, "requestedCelsius", "requestedTemperatureCelsius");
        if (interior is null && requested is null)
        {
            return null;
        }

        var value = interior is { } inside
            ? inside.ToString("0.#", CultureInfo.InvariantCulture) + " °C"
            : null;
        return new HistoryFamilyObservation(
            HistoryObservationFamily.Cabin, at, "Cabin temperature", value,
            requested is { } target
                ? "Requested " + target.ToString("0.#", CultureInfo.InvariantCulture) + " °C"
                : null);
    }

    private static HistoryFamilyObservation? ParseBatteryLevel(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "reportedAt", "timestamp") ?? record.RecordedAt;
        var percent = Number(root, "batteryPercent", "batteryChargeLevelPercent", "battery");
        if (percent is not (>= 0 and <= 100))
        {
            return null;
        }

        var plugged = false;
        if (root.TryGetProperty("plugged", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            plugged = flag.GetBoolean();
        }

        return new HistoryFamilyObservation(
            HistoryObservationFamily.BatteryLevel, at, "Battery level",
            percent.Value.ToString("0", CultureInfo.InvariantCulture) + " %",
            plugged ? "Cable connected" : null);
    }

    private static string PositionTitle(string position) => position.Trim().ToLowerInvariant() switch
    {
        "frontleft" => "Front left",
        "frontright" => "Front right",
        "rearleft" => "Rear left",
        "rearright" => "Rear right",
        _ => position.Trim()
    };

    private static (BatteryHealthRecord? Record, HistoryFamilyObservation? Observation)? ParseHealth(
        HistoryRecord record, long id, double? referenceCapacityKwh)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "timestamp", "recordedAt", "fetchedAt", "date") ?? record.RecordedAt;
        var odometer = Number(root, "odometerKm", "odometer");
        var capacity = Number(root,
            "effectiveUsableKwh", "usableBatteryCapacityKwh", "capacityKwh", "estimatedUsableCapacityKwh");
        var soh = Number(root, "stateOfHealthPct", "sohPercent", "stateOfHealth", "soh")
            ?? HistoryInsights.StateOfHealthPercent(capacity, referenceCapacityKwh);
        if (soh is not { } state)
        {
            return capacity is { } onlyCapacity
                ? (null, new HistoryFamilyObservation(
                    HistoryObservationFamily.Health, at,
                    "Usable battery capacity",
                    onlyCapacity.ToString("0.0", CultureInfo.InvariantCulture) + " kWh",
                    "No reference capacity is configured, so state of health is unavailable.",
                    odometer))
                : null;
        }

        var degradation = Number(root, "degradationPct", "degradation")
            ?? HistoryInsights.DegradationPercent(state);
        var reference = Number(root, "referenceUsableCapacityKwh", "referenceCapacityKwh");
        var effective = capacity
            ?? (reference is { } known ? known * state / 100 : null);
        var source = Text(root, "measurementSource", "method", "source") ?? "calculated";
        var reading = new BatteryHealthRecord(id, at, state, Vin: string.Empty,
            OdometerKm: odometer ?? 0, DegradationPct: degradation, EffectiveUsableKwh: effective,
            MeasurementSource: source);
        var observation = new HistoryFamilyObservation(
            HistoryObservationFamily.Health, at,
            "State of health",
            state.ToString("0.0", CultureInfo.InvariantCulture) + " %",
            degradation is { } loss
                ? loss.ToString("0.0", CultureInfo.InvariantCulture) + " % degradation"
                : null,
            odometer);
        return (reading, observation);
    }

    private static (MaintenanceEntry? Entry, HistoryFamilyObservation Observation)? ParseMaintenance(
        HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "date", "performedAt", "timestamp") ?? record.RecordedAt;
        var title = Text(root, "title", "description", "name") ?? "Maintenance";
        var kind = KindOf(Text(root, "kind", "type"));
        var odometer = Number(root, "odometerKm", "odometer");
        var cost = Number(root, "cost", "amount");
        var observation = new HistoryFamilyObservation(
            HistoryObservationFamily.Activity, at, title.Trim(),
            kind.Title(),
            Text(root, "note", "notes", "details"),
            odometer, cost);
        return (new MaintenanceEntry(at, kind,
            string.IsNullOrWhiteSpace(title) ? kind.Title() : title.Trim(),
            odometer is { } km ? (int?)Math.Round(km) : null, cost), observation);
    }

    private static HistoryCoverage? Coverage(
        VehicleHistoryStore store, TripHistoryScope scope, TimeZoneInfo? zone)
    {
        var home = zone ?? TimeZoneInfo.Local;
        var stamps = new List<DateTimeOffset>();
        foreach (var record in store.Read(scope, HistoryKind.ConsumptionUnit, limit: 10_000))
        {
            if (Root(record) is { } root
                && Time(root, "fetchedAt", "timestamp", "recordedAt") is { } at)
            {
                stamps.Add(at);
            }
            else
            {
                stamps.Add(record.RecordedAt);
            }
        }

        if (stamps.Count == 0)
        {
            return null;
        }

        var first = stamps.Min();
        var last = stamps.Max();
        var firstDay = TimeZoneInfo.ConvertTime(first, home).Date;
        var lastDay = TimeZoneInfo.ConvertTime(last, home).Date;
        var expected = Math.Max(1, (lastDay - firstDay).Days + 1);
        var sampled = stamps
            .Select(stamp => TimeZoneInfo.ConvertTime(stamp, home).Date)
            .Distinct()
            .Count();
        var largestGap = stamps.OrderBy(stamp => stamp)
            .Zip(stamps.OrderBy(stamp => stamp).Skip(1), (left, right) => right - left)
            .DefaultIfEmpty(TimeSpan.Zero)
            .Max();
        string? note = null;
        if (sampled * 2 < expected)
        {
            note = string.Format(CultureInfo.InvariantCulture,
                "Readings cover {0} of {1} days in this span.", sampled, expected);
        }
        else if (largestGap > TimeSpan.FromDays(7))
        {
            note = string.Format(CultureInfo.InvariantCulture,
                "The longest gap between readings is {0:0.#} days.", largestGap.TotalDays);
        }

        return new HistoryCoverage(first, last, sampled, expected, note);
    }

    private static HistoryObservationFamily FamilyOf(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "fuel" or "fill" => HistoryObservationFamily.Fuel,
        "warning" or "warnings" => HistoryObservationFamily.Warning,
        "tyre" or "tyres" or "tire" or "tires" or "tyre-pressure" => HistoryObservationFamily.Tyre,
        "air-cleaning" or "aircleaning" or "air_cleaning" or "clean-zone" => HistoryObservationFamily.AirCleaning,
        "air-quality" or "airquality" or "air_quality" or "aqi" => HistoryObservationFamily.AirQuality,
        "cabin" or "climate" or "temperature" or "cabin-climate" => HistoryObservationFamily.Cabin,
        "health" or "battery-health" => HistoryObservationFamily.Health,
        "diagnostic" or "diagnostics" => HistoryObservationFamily.Diagnostic,
        "battery" or "battery-level" => HistoryObservationFamily.BatteryLevel,
        "connectivity" or "network" => HistoryObservationFamily.Connectivity,
        "software" or "software-version" => HistoryObservationFamily.Software,
        "energy-breakdown" or "energy-use" => HistoryObservationFamily.EnergyBreakdown,
        "remote-command" or "remotecommand" or "remote_commands" or "remote-commands"
            or "command" => HistoryObservationFamily.Activity,
        "ownership" => HistoryObservationFamily.Activity,
        "activity" or null or "" => HistoryObservationFamily.Activity,
        _ => HistoryObservationFamily.Other
    };

    private static string DefaultTitle(HistoryObservationFamily family) => family switch
    {
        HistoryObservationFamily.Fuel => "Fuel fill",
        HistoryObservationFamily.Warning => "Warning",
        HistoryObservationFamily.Tyre => "Tyre pressure",
        HistoryObservationFamily.AirCleaning => "Air cleaning",
        HistoryObservationFamily.AirQuality => "Air quality",
        HistoryObservationFamily.Cabin => "Cabin climate",
        HistoryObservationFamily.Health => "Battery health",
        HistoryObservationFamily.Diagnostic => "Diagnostic",
        HistoryObservationFamily.BatteryLevel => "Battery level",
        HistoryObservationFamily.Connectivity => "Connectivity",
        HistoryObservationFamily.Software => "Software",
        HistoryObservationFamily.EnergyBreakdown => "Energy use",
        _ => "Activity"
    };

    private static MaintenanceKind KindOf(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "service" => MaintenanceKind.Service,
        "repair" => MaintenanceKind.Repair,
        "inspection" => MaintenanceKind.Inspection,
        "tyre" or "tyres" or "tire" or "tires" => MaintenanceKind.Tyres,
        _ => MaintenanceKind.Other
    };

    private static JsonElement? Root(HistoryRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private static double? Number(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number) && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static DateTimeOffset? Time(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var instant))
            {
                return instant;
            }
        }

        return null;
    }
}
