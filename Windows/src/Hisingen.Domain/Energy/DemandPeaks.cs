using System.Globalization;

namespace Hisingen.Domain;

/// <summary>How the household demand history is reduced to the peaks a capacity tariff bills.</summary>
public enum DemandPeakRule
{
    AnyHour = 0,
    DistinctDays = 1,
    HalfNight = 2
}

public static class DemandPeakRules
{
    public static DemandPeakRule Parse(string? value) => value switch
    {
        "allHours" or "anyHour" or "any-hour" => DemandPeakRule.AnyHour,
        "halfNight" or "half-night" => DemandPeakRule.HalfNight,
        _ => DemandPeakRule.DistinctDays
    };

    public static string Key(DemandPeakRule rule) => rule switch
    {
        DemandPeakRule.AnyHour => "allHours",
        DemandPeakRule.HalfNight => "halfNight",
        _ => "distinctDays"
    };

    /// <summary>Night hours in the discounted window count at half weight when that rule is chosen.</summary>
    public static double Weight(DemandPeakRule rule, int hour) =>
        rule == DemandPeakRule.HalfNight && (hour >= 22 || hour < 6) ? 0.5 : 1;
}

/// <summary>One completed household consumption hour. <see cref="Kwh"/> over one hour is its kW.</summary>
public readonly record struct DemandHour(DateTimeOffset Start, DateTimeOffset End, double Kwh);

/// <summary>
/// The demand history a capacity cap is judged against: the three highest billed peaks this month
/// and a robust per-hour baseline from the last two weeks. The baseline is what a charging window
/// is added to, so a window is refused when charger draw plus that baseline would cross the cap.
/// Missing hours stay absent; no hour is invented from a neighbouring one.
/// </summary>
public sealed class MonthlyDemandPeaks
{
    private readonly Dictionary<int, double> hourlyBaselineKw;

    public MonthlyDemandPeaks(
        IEnumerable<DemandHour> hours,
        DemandPeakRule rule,
        DateTimeOffset now,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(hours);
        var timeZone = zone ?? TimeZoneInfo.Utc;
        var completed = CompletedHours(hours, now, timeZone);
        var month = TimeZoneInfo.ConvertTime(now, timeZone);

        var ranked = completed
            .Where(hour => SameMonth(TimeZoneInfo.ConvertTime(hour.Start, timeZone), month))
            .Select(hour =>
            {
                var localHour = TimeZoneInfo.ConvertTime(hour.Start, timeZone).Hour;
                return new DemandHour(hour.Start, hour.End, hour.Kwh * DemandPeakRules.Weight(rule, localHour));
            })
            .OrderByDescending(hour => hour.Kwh)
            .ThenBy(hour => hour.Start)
            .ToList();

        var usedDays = new HashSet<DateOnly>();
        var top = new List<DemandHour>();
        foreach (var hour in ranked)
        {
            if (rule != DemandPeakRule.AnyHour)
            {
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(hour.Start, timeZone).DateTime);
                if (!usedDays.Add(day))
                {
                    continue;
                }
            }

            top.Add(hour);
            if (top.Count == 3)
            {
                break;
            }
        }

        TopThree = top;

        var recentStart = now.AddDays(-14);
        var byHour = new Dictionary<int, List<double>>();
        foreach (var hour in completed)
        {
            if (hour.Start < recentStart)
            {
                continue;
            }

            var localHour = TimeZoneInfo.ConvertTime(hour.Start, timeZone).Hour;
            if (!byHour.TryGetValue(localHour, out var values))
            {
                byHour[localHour] = values = [];
            }

            values.Add(hour.Kwh);
        }

        hourlyBaselineKw = new Dictionary<int, double>();
        foreach (var (localHour, values) in byHour)
        {
            var days = completed
                .Where(hour => TimeZoneInfo.ConvertTime(hour.Start, timeZone).Hour == localHour
                    && hour.Start >= recentStart)
                .Select(hour => DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(hour.Start, timeZone).DateTime))
                .Distinct()
                .Count();
            if (days < 3)
            {
                continue;
            }

            values.Sort();
            var index = (int)Math.Ceiling((values.Count - 1) * 0.75);
            hourlyBaselineKw[localHour] = values[Math.Clamp(index, 0, values.Count - 1)];
        }
    }

    /// <summary>The three highest weighted peaks this month, in billing order.</summary>
    public IReadOnlyList<DemandHour> TopThree { get; }

    /// <summary>Whether a window's charging draw keeps the household under the cap in every hour.</summary>
    public bool Fits(PlannerWindow window, double chargerKw, double capKw, TimeZoneInfo? zone = null)
    {
        if (!double.IsFinite(chargerKw) || chargerKw < 0
            || !double.IsFinite(capKw) || capKw <= 0
            || window.End <= window.Start)
        {
            return false;
        }

        var timeZone = zone ?? TimeZoneInfo.Utc;
        var localStart = TimeZoneInfo.ConvertTime(window.Start, timeZone);
        var hour = new DateTime(
            localStart.Year, localStart.Month, localStart.Day, localStart.Hour, 0, 0,
            DateTimeKind.Unspecified);
        while (hour < TimeZoneInfo.ConvertTime(window.End, timeZone).DateTime)
        {
            var hourStart = GridTariffZones.ResolveWallTime(hour, timeZone);
            var hourEnd = hourStart.AddHours(1);
            var overlapStart = hourStart > window.Start ? hourStart : window.Start;
            var overlapEnd = hourEnd < window.End ? hourEnd : window.End;
            var seconds = (overlapEnd - overlapStart).TotalSeconds;
            if (seconds > 0)
            {
                if (!hourlyBaselineKw.TryGetValue(hour.Hour, out var baseline)
                    || baseline + chargerKw * seconds / 3600 > capKw)
                {
                    return false;
                }
            }

            hour = hour.AddHours(1);
        }

        return true;
    }

    private static List<DemandHour> CompletedHours(
        IEnumerable<DemandHour> hours, DateTimeOffset now, TimeZoneInfo zone)
    {
        var unique = new Dictionary<DateTimeOffset, double>();
        foreach (var hour in hours)
        {
            if (hour.End > now || hour.End - hour.Start != TimeSpan.FromHours(1)
                || !double.IsFinite(hour.Kwh) || hour.Kwh < 0)
            {
                continue;
            }

            var local = TimeZoneInfo.ConvertTime(hour.Start, zone);
            if (local.Minute != 0 || local.Second != 0)
            {
                continue;
            }

            unique[hour.Start] = Math.Max(unique.GetValueOrDefault(hour.Start), hour.Kwh);
        }

        return unique
            .Select(pair => new DemandHour(pair.Key, pair.Key.AddHours(1), pair.Value))
            .OrderBy(hour => hour.Start)
            .ToList();
    }

    private static bool SameMonth(DateTimeOffset left, DateTimeOffset right) =>
        left.Year == right.Year && left.Month == right.Month;

    /// <summary>A rule key safe to persist and compare without a locale.</summary>
    public static string Normalize(string? value) => DemandPeakRules.Key(DemandPeakRules.Parse(value));

    /// <summary>Parses the stored rule, accepting the vendor's camel-case spelling.</summary>
    public static DemandPeakRule Read(string? value) =>
        DemandPeakRules.Parse(value?.Trim() ?? string.Empty);

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"MonthlyDemandPeaks({TopThree.Count} peaks)");
}
