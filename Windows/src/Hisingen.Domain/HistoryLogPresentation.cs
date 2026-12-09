using System.Globalization;
using System.Text.Json;

namespace Hisingen.Domain;

/// <summary>
/// Resolves the reader's per-card History page size. The stored value is a card-id map on
/// <c>history_page_sizes</c>; a hidden card keeps the card default and an invalid or missing
/// value never becomes an arbitrary row count.
/// </summary>
public static class HistoryPageSizePolicy
{
    private static readonly IReadOnlyDictionary<string, int> NoStoredSizes =
        new Dictionary<string, int>(StringComparer.Ordinal);

    public static int Resolve(
        TabComposition? composition,
        string? pageSizesJson,
        TabItemId item,
        int fallback)
    {
        var canonical = TabCatalog.Canonical(item);
        var cardDefault = TabCatalog.DefaultHistoryPageSize(canonical);
        var resolved = cardDefault > 0 ? cardDefault : Math.Max(1, fallback);
        if (composition is not null && !composition.Shows(canonical, TabRef.History))
        {
            return resolved;
        }

        return Read(pageSizesJson).TryGetValue(TabCatalog.Id(canonical), out var stored)
            && IsAllowed(stored)
                ? stored
                : resolved;
    }

    public static bool IsAllowed(int size) => TabCatalog.HistoryPageSizes.Contains(size);

    /// <summary>Parses the stored card-id map, tolerating a malformed archive value.</summary>
    public static IReadOnlyDictionary<string, int> Read(string? pageSizesJson)
    {
        if (string.IsNullOrWhiteSpace(pageSizesJson))
        {
            return NoStoredSizes;
        }

        try
        {
            using var document = JsonDocument.Parse(pageSizesJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return NoStoredSizes;
            }

            var sizes = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetInt32(out var size)
                    && IsAllowed(size))
                {
                    sizes[property.Name] = size;
                }
            }

            return sizes;
        }
        catch (JsonException)
        {
            return NoStoredSizes;
        }
    }
}

/// <summary>One charging sample in the shape the session summary reads.</summary>
public readonly record struct SessionSamplePoint(
    DateTimeOffset Timestamp,
    double? StateOfChargePercent = null,
    double? PowerKw = null,
    string? ChargingType = null,
    double? VoltageVolts = null,
    double? CurrentAmps = null);

/// <summary>
/// The reported parts of a session detail. A value stays null when neither the supplied session
/// nor its samples prove it; a missing reading never turns into zero.
/// </summary>
public sealed record SessionDetailSummary(
    double? StartSocPercent,
    double? EndSocPercent,
    double? SampleCoverage,
    ChargingSessionConfidence? Confidence,
    Attribution EnergySource);

/// <summary>
/// Summarises the SoC range and observed coverage of one charging session. The session's own
/// timestamps bound the samples so a stray row cannot widen the range.
/// </summary>
public static class HistorySessionDetails
{
    public static SessionDetailSummary Summarize(
        HistoryChargingSession session,
        IEnumerable<SessionSamplePoint>? samples,
        double? suppliedStartSocPercent = null,
        double? suppliedEndSocPercent = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var ordered = (samples ?? [])
            .Where(sample => sample.Timestamp >= session.StartedAt
                && (session.EndedAt is null || sample.Timestamp <= session.EndedAt))
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        var soc = ordered
            .Where(sample => IsPercent(sample.StateOfChargePercent))
            .Select(sample => (sample.Timestamp, Value: sample.StateOfChargePercent!.Value))
            .ToArray();
        var start = IsPercent(suppliedStartSocPercent)
            ? suppliedStartSocPercent
            : soc.Length > 0 ? soc[0].Value : null;
        var end = IsPercent(suppliedEndSocPercent)
            ? suppliedEndSocPercent
            : soc.Length > 0 ? soc[^1].Value : null;
        if (start is { } first && end is { } last && last < first)
        {
            // A terminal reading below the start is not a usable end of charge.
            end = null;
        }

        var durationEnd = session.EndedAt
            ?? (ordered.Length > 0 ? ordered[^1].Timestamp : session.StartedAt);
        var durationSeconds = (durationEnd - session.StartedAt).TotalSeconds;
        double? coverage = null;
        if (durationSeconds > 0 && ordered.Length >= 2)
        {
            var coveredSeconds = 0d;
            for (var index = 1; index < ordered.Length; index++)
            {
                var previous = ordered[index - 1];
                var current = ordered[index];
                var seconds = (current.Timestamp - previous.Timestamp).TotalSeconds;
                if (seconds <= 0 || seconds > HistoryInsights.ChargingCurveGapThreshold.TotalSeconds
                    || previous.PowerKw is not { } previousPower
                    || current.PowerKw is not { } currentPower
                    || !double.IsFinite(previousPower) || !double.IsFinite(currentPower))
                {
                    continue;
                }

                coveredSeconds += seconds;
            }

            coverage = Math.Clamp(coveredSeconds / durationSeconds, 0, 1);
        }

        var hasSocGain = start is { } from && end is { } to && to - from >= 1;
        var confidence = ordered.Length < 2
            ? (ChargingSessionConfidence?)null
            : coverage is { } value && value >= 0.9
                ? ChargingSessionConfidence.High
                : coverage is { } medium && medium >= 0.7
                    ? ChargingSessionConfidence.Medium
                    : ordered.Length >= 3 && hasSocGain
                        ? ChargingSessionConfidence.Medium
                        : ChargingSessionConfidence.Low;

        return new SessionDetailSummary(
            start,
            end,
            coverage,
            confidence,
            HistoryInsights.SessionEnergy(session).Source);
    }

    private static bool IsPercent(double? value) =>
        value is >= 0 and <= 100 && double.IsFinite(value.Value);
}

/// <summary>One observation row as a chart can read it.</summary>
public readonly record struct ObservationChartRow(
    DateTimeOffset Timestamp,
    string Title,
    string? Value);

/// <summary>One numeric observation reading; the series is its wheel, room or metric name.</summary>
public readonly record struct ObservationChartPoint(
    DateTimeOffset Timestamp,
    string Series,
    double Value);

/// <summary>One chosen air-quality metric and its plotted readings.</summary>
public sealed record ObservationChartSeriesData(
    string Series,
    IReadOnlyList<ObservationChartPoint> Points);

/// <summary>
/// Reads the numeric part of stored observation values. History keeps the formatted display
/// string ("240 kPa", "21.5 °C", "AQI 23 · PM2.5 5.2"), so the chart parses that same text rather
/// than inventing a second stored shape.
/// </summary>
public static class HistoryObservationCharts
{
    private static readonly string[] AirQualityPriority = ["AQI", "PM2.5", "PM10", "Filter"];

    public static double? LeadingNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.AsSpan().TrimStart();
        var length = 0;
        while (length < text.Length
            && (char.IsDigit(text[length]) || text[length] is '.' or ',' or '-' or '+'))
        {
            length++;
        }

        if (length == 0)
        {
            return null;
        }

        var number = text[..length].ToString().Replace(',', '.');
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
                ? parsed
                : null;
    }

    public static IReadOnlyList<ObservationChartPoint> LeadingNumberSeries(
        IEnumerable<ObservationChartRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var points = new List<ObservationChartPoint>();
        foreach (var row in rows)
        {
            if (LeadingNumber(row.Value) is { } value)
            {
                points.Add(new ObservationChartPoint(
                    row.Timestamp,
                    string.IsNullOrWhiteSpace(row.Title) ? "Observation" : row.Title.Trim(),
                    value));
            }
        }

        return points;
    }

    /// <summary>The named metrics in one combined air-quality value ("AQI 23 · PM2.5 5.2").</summary>
    public static IReadOnlyList<(string Metric, double Value)> AirQualityMetrics(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var metrics = new List<(string Metric, double Value)>();
        foreach (var part in value.Split('·', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            var separator = trimmed.IndexOf(' ');
            if (separator <= 0)
            {
                continue;
            }

            var metric = trimmed[..separator].Trim();
            var rest = trimmed[separator..].TrimStart();
            if (rest.StartsWith(':'))
            {
                rest = rest[1..].TrimStart();
            }

            if (AirQualityPriority.Contains(metric, StringComparer.OrdinalIgnoreCase)
                && LeadingNumber(rest) is { } number)
            {
                metrics.Add((NormalizeMetric(metric), number));
            }
        }

        return metrics;
    }

    /// <summary>
    /// Chooses one metric for the chart axis. Mixing AQI, particle counts and a filter percentage
    /// on one scale would make the shape meaningless, so the first reported metric wins.
    /// </summary>
    public static ObservationChartSeriesData? AirQualitySeries(
        IEnumerable<ObservationChartRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var parsed = rows
            .Select(row => (row.Timestamp, Metrics: AirQualityMetrics(row.Value)))
            .Where(row => row.Metrics.Count > 0)
            .ToArray();
        foreach (var metric in AirQualityPriority)
        {
            var points = parsed
                .Select(row => (row.Timestamp, Value: row.Metrics
                    .Where(item => string.Equals(item.Metric, metric, StringComparison.Ordinal))
                    .Select(item => (double?)item.Value)
                    .FirstOrDefault()))
                .Where(row => row.Value is not null)
                .Select(row => new ObservationChartPoint(row.Timestamp, metric, row.Value!.Value))
                .ToArray();
            if (points.Length > 0)
            {
                return new ObservationChartSeriesData(metric, points);
            }
        }

        return null;
    }

    private static string NormalizeMetric(string metric) =>
        AirQualityPriority.FirstOrDefault(item =>
            string.Equals(item, metric, StringComparison.OrdinalIgnoreCase)) ?? metric;
}
