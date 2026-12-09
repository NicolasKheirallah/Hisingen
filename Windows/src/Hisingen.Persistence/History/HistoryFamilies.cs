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

/// <summary>One warning from first report to clear, collapsed from every stored report.</summary>
public sealed record WarningEpisode(
    string Code,
    string Title,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    DateTimeOffset? ClearedAt,
    string? Detail)
{
    public bool IsOpen => ClearedAt is null;
}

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

    /// <summary>The collapsed warning timeline; one entry per episode, newest first.</summary>
    public IReadOnlyList<WarningEpisode> WarningEpisodes { get; init; } = [];

    /// <summary>Structured cabin air-quality readings, newest first.</summary>
    public IReadOnlyList<AirQualityReading> AirQualityReadings { get; init; } = [];

    /// <summary>Structured per-wheel pressure readings, newest first.</summary>
    public IReadOnlyList<TyrePressureReading> TyrePressureReadings { get; init; } = [];

    /// <summary>Software version changes with their timestamps, newest first.</summary>
    public IReadOnlyList<HistoryInsights.SoftwareChange> SoftwareChanges { get; init; } = [];

    /// <summary>Charge-level readings with their reported cable state, newest first.</summary>
    public IReadOnlyList<BatteryLevelPoint> BatteryLevels { get; init; } = [];

    /// <summary>Structured monthly energy-use cycles, newest first.</summary>
    public IReadOnlyList<EnergyBreakdownReading> EnergyBreakdowns { get; init; } = [];
}

/// <summary>
/// Decodes the history kinds the Windows recorder can hold but the Log page did not show. The
/// parsers accept the shapes the macOS importer and the recorder write, and skip a row they
/// cannot understand instead of inventing a reading or a zero.
/// </summary>
public static class HistoryFamilies
{
    /// <summary>
    /// Tyres are an hourly/change heartbeat: four wheels can accumulate many rows over a year.
    /// The read is still bounded, but high enough that a full year of hourly samples survives.
    /// </summary>
    public const int TyreHistoryLimit = 12_000;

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
        var warningEpisodes = new List<WarningEpisode>();
        var airQuality = new List<AirQualityReading>();
        var tyrePressures = new List<TyrePressureReading>();
        var softwareVersions = new List<(DateTimeOffset At, string? Version)>();
        var batteryLevels = new List<BatteryLevelPoint>();
        var energyBreakdowns = new List<EnergyBreakdownReading>();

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

        // Warning reports collapse into episodes before they become rows. A refresh that repeats
        // an open warning, or a second clear report, must not add another timeline entry.
        foreach (var episode in WarningEpisodesOf(
            store.Read(scope, HistoryKind.Warning, limit: int.MaxValue)))
        {
            warningEpisodes.Add(episode);
            observations.Add(ObservationOf(episode));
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

        foreach (var record in store.Read(scope, HistoryKind.TyrePressure,
                     limit: Math.Max(limit, TyreHistoryLimit)))
        {
            if (ParseTyre(record) is { } parsed)
            {
                tyrePressures.Add(parsed.Reading);
                observations.Add(parsed.Observation);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.AirQuality, limit: limit))
        {
            if (ParseAirQuality(record) is { } parsed)
            {
                airQuality.Add(parsed.Reading);
                observations.Add(parsed.Observation);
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
                softwareVersions.Add((entry.At, VersionOf(record)));
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.BatteryLevel, limit: limit))
        {
            if (ParseBatteryLevel(record) is { } parsed)
            {
                batteryLevels.Add(parsed.Point);
                observations.Add(parsed.Observation);
            }
        }

        foreach (var record in store.Read(scope, HistoryKind.EnergyBreakdown, limit: limit))
        {
            if (ParseEnergyBreakdown(record) is { } sample)
            {
                energyBreakdowns.Add(sample);
            }

            if (ParseObservation(record, HistoryObservationFamily.EnergyBreakdown) is { } entry)
            {
                observations.Add(entry);
            }
        }

        // Health is a milestone ledger, not a page: the Log's lifetime trend and projection need
        // the oldest rows too. The recorder keeps new rows sparse, so this stays bounded in use.
        foreach (var record in store.Read(scope, HistoryKind.Health, limit: int.MaxValue))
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
            coverage)
        {
            WarningEpisodes = warningEpisodes
                .OrderByDescending(episode => episode.ClearedAt ?? episode.FirstSeen)
                .ToArray(),
            AirQualityReadings = airQuality
                .OrderByDescending(reading => reading.Timestamp)
                .ToArray(),
            TyrePressureReadings = tyrePressures
                .OrderByDescending(reading => reading.Timestamp)
                .ThenBy(reading => reading.Position)
                .ToArray(),
            SoftwareChanges = HistoryInsights.SoftwareChanges(softwareVersions)
                .OrderByDescending(change => change.Date)
                .ToArray(),
            BatteryLevels = batteryLevels
                .OrderByDescending(reading => reading.Timestamp)
                .ToArray(),
            EnergyBreakdowns = energyBreakdowns
                .OrderByDescending(reading => reading.Timestamp)
                .ToArray()
        };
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
            ? (new FuelFill(record.Id, at, liters.Value, price.Value, odometer,
                station?.Trim() ?? Text(root, "station", "location", "locationName"),
                Text(root, "note", "notes")), observation)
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

    /// <summary>The explicit software version field, never the display title.</summary>
    /// <summary>
    /// Reads the structured energy buckets. The macOS importer may nest them under
    /// <c>energyBreakdown</c>; the recorder writes them at the top level.
    /// </summary>
    private static EnergyBreakdownReading? ParseEnergyBreakdown(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "reportedAt", "timestamp", "fetchedAt") ?? record.RecordedAt;
        var nested = root.TryGetProperty("energyBreakdown", out var inner)
            && inner.ValueKind == JsonValueKind.Object ? inner : root;
        var driving = Number(nested, "driving", "drivingKwh", "drive");
        var climate = Number(nested, "climate", "climateKwh", "climateControl");
        var battery = Number(nested, "battery", "batteryKwh", "batteryConditioning");
        var other = Number(nested, "other", "otherKwh", "otherUse");
        if (driving is null && climate is null && battery is null && other is null)
        {
            return null;
        }

        return new EnergyBreakdownReading(
            at, driving ?? 0, climate ?? 0, battery ?? 0, other ?? 0);
    }

    private static string? VersionOf(HistoryRecord record) =>
        Root(record) is { } root ? Text(root, "version") : null;

    private static string? Join(params string?[] parts)
    {
        var text = string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Collapses warning reports into episodes. A report that repeats an open warning extends the
    /// episode instead of adding a row; a clear closes the open episode once. Imported macOS events
    /// carry their own first-seen and clear stamps and stay one episode each.
    /// </summary>
    private static IReadOnlyList<WarningEpisode> WarningEpisodesOf(
        IReadOnlyList<HistoryRecord> records)
    {
        var facts = records
            .Select(ParseWarningFact)
            .OfType<WarningFact>()
            .OrderBy(fact => fact.EventAt)
            .ThenBy(fact => fact.RecordedAt)
            .ThenBy(fact => fact.Id)
            .ToArray();
        var episodes = new List<MutableWarningEpisode>();
        var open = new Dictionary<string, MutableWarningEpisode>(StringComparer.OrdinalIgnoreCase);
        foreach (var fact in facts)
        {
            // An imported closed interval can already describe this episode. A live open report
            // inside it is evidence of the same episode, not a second open row.
            if (ClosedEpisodeContaining(episodes, fact.Key, fact.FirstSeen) is { } containing
                && fact.IsOpen)
            {
                containing.LastSeen = Later(containing.LastSeen, fact.EventAt);
                containing.Title = fact.Title;
                containing.Detail = fact.Detail ?? containing.Detail;
                continue;
            }

            if (fact.IsOpen)
            {
                if (open.TryGetValue(fact.Key, out var current))
                {
                    current.FirstSeen = Earlier(current.FirstSeen, fact.FirstSeen);
                    current.LastSeen = Later(current.LastSeen, fact.EventAt);
                    current.Title = fact.Title;
                    current.Detail = fact.Detail ?? current.Detail;
                    continue;
                }

                var episode = new MutableWarningEpisode(
                    fact.Key, fact.Title, fact.FirstSeen, fact.EventAt, fact.Detail);
                open[fact.Key] = episode;
                episodes.Add(episode);
                continue;
            }

            if (open.Remove(fact.Key, out var closing))
            {
                closing.ClearedAt = fact.ClearedAt ?? fact.EventAt;
                closing.LastSeen = Later(closing.LastSeen, closing.ClearedAt.Value);
                closing.FirstSeen = fact.HasFirstSeen
                    ? Earlier(closing.FirstSeen, fact.FirstSeen)
                    : closing.FirstSeen;
                closing.Title = fact.Title;
                closing.Detail = fact.Detail ?? closing.Detail;
                continue;
            }

            // A clear report with no matching open episode is only meaningful when the payload
            // carries the episode's own start. A repeated clear does not create a second episode.
            if (!fact.HasCompleteEvent
                || ClosedEpisodeContaining(episodes, fact.Key, fact.FirstSeen) is not null)
            {
                continue;
            }

            var firstSeen = fact.OpenedAt ?? fact.FirstSeen;
            if (episodes.Any(existing => string.Equals(
                    existing.Code, fact.Key, StringComparison.OrdinalIgnoreCase)
                && existing.FirstSeen == firstSeen))
            {
                continue;
            }

            var closed = new MutableWarningEpisode(
                fact.Key, fact.Title, firstSeen, fact.EventAt, fact.Detail)
            {
                ClearedAt = fact.ClearedAt
            };
            closed.LastSeen = Later(closed.LastSeen, fact.ClearedAt!.Value);
            episodes.Add(closed);
        }

        return episodes
            .Select(episode => episode.ToRecord())
            .OrderByDescending(episode => episode.ClearedAt ?? episode.FirstSeen)
            .ToArray();
    }

    private static MutableWarningEpisode? ClosedEpisodeContaining(
        IEnumerable<MutableWarningEpisode> episodes, string key, DateTimeOffset at) =>
        episodes.FirstOrDefault(episode => episode.ClearedAt is { } cleared
            && string.Equals(episode.Code, key, StringComparison.OrdinalIgnoreCase)
            && at >= episode.FirstSeen && at <= cleared);

    private static WarningFact? ParseWarningFact(HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var rawKey = Text(root, "code", "warning", "subject")
            ?? Text(root, "title", "message", "name");
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return null;
        }

        var key = WarningKey(rawKey);

        var eventAt = Time(root, "timestamp", "reportedAt", "firstSeen", "clearedAt", "at", "date",
            "executedAt") ?? record.RecordedAt;
        var hasFirstSeen = Time(root, "firstSeen") is not null;
        var openedAt = Time(root, "openedAt");
        var firstSeen = Time(root, "firstSeen") ?? openedAt ?? eventAt;
        var clearedAt = Time(root, "clearedAt", "cleared_at");
        var isOpen = IsWarningOpen(record.Payload);
        var title = Text(root, "message", "title", "name", "code", "warning", "activity")
            ?? DefaultTitle(HistoryObservationFamily.Warning);
        var detail = Text(root, "detail", "details", "description", "note");
        return new WarningFact(
            record.Id,
            key.Trim(),
            title.Trim(),
            detail,
            record.RecordedAt,
            eventAt,
            firstSeen,
            openedAt,
            clearedAt,
            isOpen,
            hasFirstSeen,
            !isOpen && clearedAt is not null && (hasFirstSeen || openedAt is not null));
    }

    private static HistoryFamilyObservation ObservationOf(WarningEpisode episode)
    {
        var parts = new List<string?>();
        if (!string.IsNullOrWhiteSpace(episode.Detail))
        {
            parts.Add(episode.Detail);
        }

        if (episode.IsOpen)
        {
            // A repeated open report is suppressed, so no later "last reported" timestamp is
            // actually stored. Mac wording says only when it started and that it is still there.
            parts.Add("Since " + Stamp(episode.FirstSeen));
            parts.Add("Still reported");
        }
        else
        {
            parts.Add("First seen " + Stamp(episode.FirstSeen));
            if (episode.ClearedAt is { } clearedAt && episode.LastSeen != clearedAt)
            {
                parts.Add("Last reported " + Stamp(episode.LastSeen));
            }

            parts.Add("Cleared " + Stamp(episode.ClearedAt!.Value));
        }

        return new HistoryFamilyObservation(
            HistoryObservationFamily.Warning,
            episode.ClearedAt ?? episode.FirstSeen,
            episode.Title,
            episode.IsOpen ? "Active" : "Clear",
            Join(parts.ToArray()));
    }

    private static string Stamp(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) =>
        left <= right ? left : right;

    private static DateTimeOffset Later(DateTimeOffset left, DateTimeOffset right) =>
        left >= right ? left : right;

    private sealed class MutableWarningEpisode(
        string code,
        string title,
        DateTimeOffset firstSeen,
        DateTimeOffset lastSeen,
        string? detail)
    {
        public string Code { get; } = code;

        public string Title { get; set; } = title;

        public DateTimeOffset FirstSeen { get; set; } = firstSeen;

        public DateTimeOffset LastSeen { get; set; } = lastSeen;

        public DateTimeOffset? ClearedAt { get; set; }

        public string? Detail { get; set; } = detail;

        public WarningEpisode ToRecord() => new(
            Code, Title, FirstSeen, LastSeen, ClearedAt, Detail);
    }

    private sealed record WarningFact(
        long Id,
        string Key,
        string Title,
        string? Detail,
        DateTimeOffset RecordedAt,
        DateTimeOffset EventAt,
        DateTimeOffset FirstSeen,
        DateTimeOffset? OpenedAt,
        DateTimeOffset? ClearedAt,
        bool IsOpen,
        bool HasFirstSeen,
        bool HasCompleteEvent);

    private static (TyrePressureReading Reading, HistoryFamilyObservation Observation)? ParseTyre(
        HistoryRecord record)
    {
        if (Root(record) is not { } root)
        {
            return null;
        }

        var at = Time(root, "reportedAt", "timestamp", "measuredAt") ?? record.RecordedAt;
        var position = HistoryInsights.ParseTyrePosition(
            Text(root, "position", "wheel", "corner"));
        var pressure = Number(root, "kilopascals", "kPa", "pressureKpa", "pressure");
        if (pressure is not > 0 || position is not { } wheel)
        {
            return null;
        }

        var reference = Number(root, "referenceKilopascals", "referenceKpa");
        var value = pressure.Value.ToString("0", CultureInfo.InvariantCulture) + " kPa";
        if (reference is > 0 && pressure.Value < reference.Value * 0.8)
        {
            value += " · low";
        }

        return (
            new TyrePressureReading(at, wheel, pressure.Value, reference),
            new HistoryFamilyObservation(
                HistoryObservationFamily.Tyre, at,
                HistoryInsights.TyrePositionLabel(wheel),
                value,
                reference is > 0
                    ? "Reference " + reference.Value.ToString("0", CultureInfo.InvariantCulture) + " kPa"
                    : null));
    }

    private static (AirQualityReading Reading, HistoryFamilyObservation Observation)? ParseAirQuality(
        HistoryRecord record)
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
        var hepa = Number(root,
            "hepaFilterRemainingPercent", "hepaRemainingPercent", "hepaPercent");
        var reading = new AirQualityReading(at, aqi, pm25, pm10, filter, hepa);
        if (!reading.HasAny)
        {
            return null;
        }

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

        if (hepa is { } hepaLife)
        {
            parts.Add("HEPA " + hepaLife.ToString("0", CultureInfo.InvariantCulture) + " %");
        }

        return (
            reading,
            new HistoryFamilyObservation(
                HistoryObservationFamily.AirQuality, at, "Air quality", string.Join(" · ", parts)));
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

    private static (BatteryLevelPoint Point, HistoryFamilyObservation Observation)? ParseBatteryLevel(
        HistoryRecord record)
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

        bool? plugged = null;
        if (root.TryGetProperty("plugged", out var flag)
            && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            plugged = flag.GetBoolean();
        }
        else if (root.TryGetProperty("isPluggedIn", out var pluggedIn)
            && pluggedIn.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            plugged = pluggedIn.GetBoolean();
        }

        var cable = plugged switch
        {
            true => "Cable connected",
            false => "Cable disconnected",
            _ => null
        };
        return (
            new BatteryLevelPoint(at, percent.Value, plugged),
            new HistoryFamilyObservation(
                HistoryObservationFamily.BatteryLevel, at, "Battery level",
                percent.Value.ToString("0", CultureInfo.InvariantCulture) + " %",
                cable));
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
        var reportedSoh = Number(root, "stateOfHealthPct", "sohPercent", "stateOfHealth", "soh");
        var soh = reportedSoh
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
        // A SoH derived from capacity is calculated, never a vehicle-reported health value.
        var source = reportedSoh is null
            ? "calculated-v2"
            : Text(root, "measurementSource", "method", "source") ?? "calculated";
        var observation = new HistoryFamilyObservation(
            HistoryObservationFamily.Health, at,
            "State of health",
            state.ToString("0.0", CultureInfo.InvariantCulture) + " %",
            degradation is { } loss
                ? loss.ToString("0.0", CultureInfo.InvariantCulture) + " % degradation"
                : null,
            odometer);
        // A state of health without distance cannot be a trend point. Keep the reading visible
        // but never store it at a fabricated 0 km.
        if (odometer is not > 0)
        {
            return (null, observation with
            {
                Note = Join(observation.Note,
                    "No odometer reading, so this point is not plotted.")
            });
        }

        var reading = new BatteryHealthRecord(id, at, state, Vin: string.Empty,
            OdometerKm: odometer.Value, DegradationPct: degradation,
            EffectiveUsableKwh: effective, MeasurementSource: source);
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
            odometer is { } km ? (int?)Math.Round(km) : null, cost, record.Id,
            Text(root, "note", "notes", "details")), observation);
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

    /// <summary>
    /// The one open/closed rule shared by the timeline and the recorder. A non-empty
    /// <c>clearedAt</c> is proof of a closed episode, even when a legacy payload has no
    /// <c>isOpen</c> flag; every other shape falls back to the retention predicate.
    /// </summary>
    public static bool IsWarningOpen(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "clearedAt", "cleared_at" })
                {
                    if (!document.RootElement.TryGetProperty(key, out var value))
                    {
                        continue;
                    }

                    if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    {
                        continue;
                    }

                    if (value.ValueKind == JsonValueKind.String
                        && string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        continue;
                    }

                    return false;
                }
            }
        }
        catch (JsonException)
        {
            return true;
        }

        return WarningRetention.IsOpen(payload);
    }

    /// <summary>
    /// One warning can arrive under a macOS code (<c>washerFluid</c>) or a Windows provider code
    /// (<c>washerFluidWarning</c>). The display title keeps the source text; grouping uses this
    /// stable key so migration plus a live report do not become two episodes.
    /// </summary>
    internal static string WarningKey(string code)
    {
        var compact = string.Concat(code.Trim().ToLowerInvariant()
            .Where(character => character is not ' ' and not '-' and not '_'));
        return compact switch
        {
            "service" or "servicewarning" => "service",
            "brakefluid" or "brakefluidwarning" => "brakefluid",
            "enginecoolant" or "coolant" or "coolantwarning" => "coolant",
            "oil" or "oilwarning" => "oil",
            "washerfluid" or "washerfluidwarning" => "washerfluid",
            "lowvoltagebattery" or "lowvoltagebatterywarning" or "12vbattery" =>
                "lowvoltagebattery",
            "tyrepressure" or "tirepressure" => "tyrepressure",
            "exteriorlight" or "exteriorlightwarning" => "exteriorlight",
            "software" or "softwarewarning" => "software",
            "alarm" or "alarmtriggered" or "alarmtriggeredwarning" => "alarm",
            _ => compact.EndsWith("warning", StringComparison.Ordinal)
                && compact.Length > "warning".Length
                    ? compact[..^"warning".Length]
                    : compact
        };
    }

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
