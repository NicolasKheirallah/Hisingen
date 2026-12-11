using System.Globalization;
using Hisingen.Domain.Trips;

namespace Hisingen.Domain;

/// <summary>How a charging session delivered energy. Unknown is an absence, never AC by default.</summary>
public enum ChargingType
{
    Unknown,
    AlternatingCurrent,
    DirectCurrent
}

public enum TimeOfDayBucket
{
    Night,
    Morning,
    Afternoon,
    Evening
}

/// <summary>The four numeric tyre positions the fleet reports.</summary>
public enum TyrePosition
{
    FrontLeft,
    FrontRight,
    RearLeft,
    RearRight
}

public enum PressureUnit
{
    Kilopascals,
    Psi,
    Bar
}

public static class PressureUnitExtensions
{
    private const double KilopascalsPerPsi = 6.894757293168361;

    public static string Suffix(this PressureUnit unit) => unit switch
    {
        PressureUnit.Psi => "psi",
        PressureUnit.Bar => "bar",
        _ => "kPa"
    };

    /// <summary>Converts a stored kilopascal reading into the reader's chosen display unit.</summary>
    public static double FromKilopascals(this PressureUnit unit, double kilopascals) => unit switch
    {
        PressureUnit.Psi => kilopascals / KilopascalsPerPsi,
        PressureUnit.Bar => kilopascals / 100,
        _ => kilopascals
    };

    public static double ToKilopascals(this PressureUnit unit, double value) => unit switch
    {
        PressureUnit.Psi => value * KilopascalsPerPsi,
        PressureUnit.Bar => value * 100,
        _ => value
    };

    public static int DisplayDecimals(this PressureUnit unit) => unit == PressureUnit.Bar ? 2 : 1;

    public static PressureUnit Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "psi" => PressureUnit.Psi,
        "bar" => PressureUnit.Bar,
        _ => PressureUnit.Kilopascals
    };
}

/// <summary>One stored air-quality reading. Every field is optional and never invented.</summary>
public sealed record AirQualityReading(
    DateTimeOffset Timestamp,
    double? AirQualityIndex = null,
    double? ParticulateMatter25 = null,
    double? ParticulateMatter10 = null,
    double? FilterRemainingPercent = null,
    double? HepaFilterRemainingPercent = null)
{
    public bool HasAny =>
        AirQualityIndex is not null || ParticulateMatter25 is not null
        || ParticulateMatter10 is not null || FilterRemainingPercent is not null
        || HepaFilterRemainingPercent is not null;
}

/// <summary>
/// One "energy used since the last charge" breakdown in kWh. A missing bucket is unknown; it is
/// never folded into another category.
/// </summary>
public readonly record struct EnergyBreakdownReading(
    DateTimeOffset Timestamp,
    double Driving,
    double Climate,
    double Battery,
    double Other)
{
    public double Total => Driving + Climate + Battery + Other;
}

/// <summary>One numeric tyre-pressure reading at a known position.</summary>
public sealed record TyrePressureReading(
    DateTimeOffset Timestamp,
    TyrePosition Position,
    double Kilopascals,
    double? ReferenceKilopascals = null);

public static partial class HistoryInsights
{
    private const double KilometresPerMile = 1.609344;

    // ---------------------------------------------------------------- session curves (LOG-02)

    /// <summary>One filtered, chart-ready charging sample.</summary>
    public readonly record struct ChargingCurvePoint(
        long Id,
        DateTimeOffset Timestamp,
        double Soc,
        double? PowerKw,
        double? VoltageVolts,
        double? CurrentAmps);

    /// <summary>
    /// Builds a chronological session curve. Samples outside a physically possible state of
    /// charge (0–100 %) or power (0–500 kW) are dropped, and a long session is evenly downsampled
    /// while keeping its first and last observation.
    /// </summary>
    public static IReadOnlyList<ChargingCurvePoint> ChargingCurve(
        IEnumerable<SessionSamplePoint> samples,
        int maximumPoints = 160)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var chronological = samples
            .Where(sample => sample.StateOfChargePercent is { } soc
                && double.IsFinite(soc) && soc > 0 && soc <= 100)
            .Where(sample => sample.PowerKw is not { } power
                || (double.IsFinite(power) && power >= 0 && power <= MaxPlausiblePowerKw))
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        if (chronological.Length == 0)
        {
            return [];
        }

        ChargingCurvePoint Point(int index, SessionSamplePoint sample) => new(
            index + 1,
            sample.Timestamp,
            sample.StateOfChargePercent!.Value,
            sample.PowerKw,
            sample.VoltageVolts,
            sample.CurrentAmps);

        if (chronological.Length <= maximumPoints || maximumPoints < 2)
        {
            return chronological.Select((sample, index) => Point(index, sample)).ToArray();
        }

        var stride = (double)(chronological.Length - 1) / (maximumPoints - 1);
        var picked = new List<SessionSamplePoint>(maximumPoints);
        var lastIndex = -1;
        for (var index = 0; index < maximumPoints; index++)
        {
            var candidate = Math.Min((int)Math.Round(index * stride), chronological.Length - 1);
            if (candidate == lastIndex)
            {
                continue;
            }

            picked.Add(chronological[candidate]);
            lastIndex = candidate;
        }

        if (lastIndex != chronological.Length - 1)
        {
            picked.Add(chronological[^1]);
        }

        return picked.Select((sample, index) => Point(index, sample)).ToArray();
    }

    /// <summary>
    /// Wall-clock time between the 10 % and 80 % crossings, interpolated between the bracketing
    /// samples. Null when the curve never reaches both bounds.
    /// </summary>
    public static TimeSpan? TenToEightyDuration(IReadOnlyList<ChargingCurvePoint> curve)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (curve.Count < 2)
        {
            return null;
        }

        DateTimeOffset? CrossingTime(double target)
        {
            var distinct = new List<ChargingCurvePoint>();
            foreach (var point in curve)
            {
                if (distinct.Count == 0 || Math.Abs(distinct[^1].Soc - point.Soc) > 1e-9)
                {
                    distinct.Add(point);
                }
            }

            if (distinct.Count < 2)
            {
                return curve[0].Soc == target ? curve[0].Timestamp : null;
            }

            for (var index = 1; index < distinct.Count; index++)
            {
                var a = distinct[index - 1];
                var b = distinct[index];
                if (a.Soc <= target && b.Soc >= target && b.Soc > a.Soc)
                {
                    if (Math.Abs(a.Soc - target) <= 1e-9)
                    {
                        return a.Timestamp;
                    }

                    var fraction = (target - a.Soc) / (b.Soc - a.Soc);
                    return a.Timestamp + (b.Timestamp - a.Timestamp) * fraction;
                }
            }

            return Math.Abs(distinct[^1].Soc - target) <= 1e-9 ? distinct[^1].Timestamp : null;
        }

        if (CrossingTime(10) is not { } start || CrossingTime(80) is not { } end || end <= start)
        {
            return null;
        }

        return end - start;
    }

    /// <summary>
    /// Trailing low-power time after the pack is effectively full. Null when the curve never
    /// reaches <paramref name="socThreshold"/> or ends exactly when it does.
    /// </summary>
    public static TimeSpan? IdleTailDuration(
        IReadOnlyList<ChargingCurvePoint> curve,
        double socThreshold = 95,
        double powerThresholdKw = 1.0)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (curve.Count == 0)
        {
            return null;
        }

        ChargingCurvePoint? tailStart = null;
        for (var index = curve.Count - 1; index >= 0; index--)
        {
            var point = curve[index];
            if (point.Soc < socThreshold || point.PowerKw is not { } power || power >= powerThresholdKw)
            {
                break;
            }

            tailStart = point;
        }

        var last = curve[^1];
        return tailStart is { } start && start.Timestamp < last.Timestamp
            ? last.Timestamp - start.Timestamp
            : null;
    }

    /// <summary>
    /// The vehicle's own reported charging type wins; peak power is only the fallback. Anything
    /// above the fleet's AC ceiling (~22 kW) is DC.
    /// </summary>
    public static ChargingType ChargingTypeOf(
        IEnumerable<SessionSamplePoint> samples, double? peakPowerKw)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var reported = samples
            .OrderBy(sample => sample.Timestamp)
            .Select(sample => ParseChargingType(sample.ChargingType))
            .Where(type => type != ChargingType.Unknown)
            .ToArray();
        if (reported.Length > 0)
        {
            var counts = new Dictionary<ChargingType, int>();
            var firstIndex = new Dictionary<ChargingType, int>();
            for (var index = 0; index < reported.Length; index++)
            {
                counts[reported[index]] = counts.GetValueOrDefault(reported[index]) + 1;
                firstIndex.TryAdd(reported[index], index);
            }

            return counts
                .OrderByDescending(entry => entry.Value)
                .ThenBy(entry => firstIndex[entry.Key])
                .First().Key;
        }

        return peakPowerKw is { } peak && double.IsFinite(peak) && peak > 0
            ? peak > 22 ? ChargingType.DirectCurrent : ChargingType.AlternatingCurrent
            : ChargingType.Unknown;
    }

    public static ChargingType ParseChargingType(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "dc" or "directcurrent" or "fast" => ChargingType.DirectCurrent,
        "ac" or "alternatingcurrent" => ChargingType.AlternatingCurrent,
        _ => ChargingType.Unknown
    };

    /// <summary>Energy lost between the charger meter and the battery, when both are known.</summary>
    public static double? AcLossKwh(double? wallboxEnergyKwh, double? batteryEnergyKwh)
    {
        if (wallboxEnergyKwh is not { } wallbox || batteryEnergyKwh is not { } battery
            || !double.IsFinite(wallbox) || !double.IsFinite(battery)
            || wallbox <= 0 || battery < 0 || wallbox < battery)
        {
            return null;
        }

        return wallbox - battery;
    }

    public static double? AcLossPercent(double? wallboxEnergyKwh, double? batteryEnergyKwh) =>
        AcLossKwh(wallboxEnergyKwh, batteryEnergyKwh) is { } loss && wallboxEnergyKwh is > 0
            ? loss / wallboxEnergyKwh.Value * 100
            : null;

    /// <summary>Energy and cost split by the reader's night-tariff window for one session.</summary>
    public sealed record ChargingTariffSplit(
        double DayKwh,
        double NightKwh,
        double DayCost,
        double NightCost,
        string Currency)
    {
        public double EnergyKwh => DayKwh + NightKwh;
        public double Cost => DayCost + NightCost;
    }

    /// <summary>
    /// Splits a session's measured energy by the local night-tariff hours. The split uses the
    /// session's own span and only when both tariffs are configured; a session with no night
    /// tariff stays a single day bucket rather than inventing a second price.
    /// </summary>
    public static ChargingTariffSplit? TariffSplit(
        HistoryChargingSession session,
        double dayPricePerKwh,
        double? nightPricePerKwh,
        int? nightStartHour,
        int? nightEndHour,
        string currency,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!(dayPricePerKwh > 0) || !double.IsFinite(dayPricePerKwh)
            || nightPricePerKwh is not { } night || !(night > 0) || !double.IsFinite(night)
            || nightStartHour is not (>= 0 and <= 23) || nightEndHour is not (>= 0 and <= 24)
            || nightStartHour == nightEndHour % 24)
        {
            return null;
        }

        var end = session.EndedAt ?? session.LastObservedAt;
        if (end is not { } finish || finish <= session.StartedAt)
        {
            return null;
        }

        var home = HomeClock.Resolve(zone);
        var total = (finish - session.StartedAt).TotalSeconds;
        // One-minute slices, classified by the local hour at the slice start exactly as the
        // original per-slice walk did, but grouped into runs between tariff boundaries: the
        // classification can only change where the local clock reaches the night start or
        // stop hour, so every slice starting inside a run shares one classification. A slice
        // that straddles a boundary still counts in full for the side it started on, because
        // runs advance by whole slices from the previous run's first slice start.
        const long sliceTicks = TimeSpan.TicksPerMinute;
        var startTicks = session.StartedAt.UtcTicks;
        var endTicks = finish.UtcTicks;
        var nightTicks = 0L;
        var sliceStartTicks = startTicks;
        while (sliceStartTicks < endTicks)
        {
            var sliceStart = new DateTimeOffset(sliceStartTicks, TimeSpan.Zero);
            var boundary = NextTariffBoundary(
                sliceStart, home, nightStartHour.Value, nightEndHour.Value % 24);
            var runEndTicks = Math.Min(boundary.UtcTicks, endTicks);
            var spanTicks = runEndTicks - sliceStartTicks;
            var sliceCount = (spanTicks + sliceTicks - 1) / sliceTicks;
            var nextSliceStartTicks = sliceStartTicks + sliceCount * sliceTicks;
            if (IsNightHour(
                    HomeClock.ToHome(sliceStart, home).Hour,
                    nightStartHour.Value, nightEndHour.Value))
            {
                nightTicks += Math.Min(nextSliceStartTicks, endTicks) - sliceStartTicks;
            }

            sliceStartTicks = nextSliceStartTicks;
        }

        var nightSeconds = nightTicks / (double)TimeSpan.TicksPerSecond;

        var energy = SessionEnergy(session).Kwh;
        if (!(energy > 0) || !double.IsFinite(energy))
        {
            return null;
        }

        var nightShare = total > 0 ? nightSeconds / total : 0;
        var nightKwh = energy * nightShare;
        var dayKwh = energy - nightKwh;
        return new ChargingTariffSplit(
            dayKwh,
            nightKwh,
            dayKwh * dayPricePerKwh,
            nightKwh * night,
            currency);
    }

    private static bool IsNightHour(int hour, int start, int end)
    {
        var stop = end % 24;
        return start < stop
            ? hour >= start && hour < stop
            : hour >= start || hour < stop;
    }

    /// <summary>
    /// The first instant after <paramref name="after"/> at which the local wall clock reaches
    /// the night start or stop hour. Wall times inside a spring-forward gap map to the jump
    /// instant (the first valid local time after the gap reads the same moment), and an
    /// ambiguous fall-back wall time contributes both of its instants, because the local
    /// hour passes through the boundary hour twice. Classification by local hour cannot
    /// change anywhere else: ordinary hour marks other than start/stop keep both sides on
    /// the same side of the window, and a jump over a non-boundary hour does the same.
    /// </summary>
    private static DateTimeOffset NextTariffBoundary(
        DateTimeOffset after, TimeZoneInfo zone, int startHour, int stopHour)
    {
        var localDate = HomeClock.ToHome(after, zone).Date;
        var best = DateTimeOffset.MaxValue;
        for (var dayOffset = 0; dayOffset < 3; dayOffset++)
        {
            foreach (var hour in new[] { startHour, stopHour })
            {
                var wall = localDate.AddDays(dayOffset).AddHours(hour);
                foreach (var instant in BoundaryInstants(wall, zone))
                {
                    if (instant > after && instant < best)
                    {
                        best = instant;
                    }
                }
            }
        }

        return best;
    }

    private static IEnumerable<DateTimeOffset> BoundaryInstants(DateTime wall, TimeZoneInfo zone)
    {
        if (zone.IsInvalidTime(wall))
        {
            var valid = wall;
            while (zone.IsInvalidTime(valid))
            {
                valid = valid.AddMinutes(1);
            }

            yield return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(valid, zone), TimeSpan.Zero);
            yield break;
        }

        if (zone.IsAmbiguousTime(wall))
        {
            foreach (var offset in zone.GetAmbiguousTimeOffsets(wall))
            {
                yield return new DateTimeOffset(wall, offset);
            }

            yield break;
        }

        yield return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(wall, zone), TimeSpan.Zero);
    }

    /// <summary>
    /// What the session saved by charging in its actual hours instead of the most expensive hour
    /// that covered it. Null without a covered price series or positive energy.
    /// </summary>
    public static double? CheapestSlotSaving(
        HistoryChargingSession session,
        IEnumerable<PlannerPriceSlot> slots,
        bool allIn = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(slots);
        var end = session.EndedAt ?? session.LastObservedAt;
        var energy = SessionEnergy(session).Kwh;
        if (end is not { } finish || finish <= session.StartedAt || !(energy > 0))
        {
            return null;
        }

        var covered = slots
            .Select(slot => (
                From: slot.Start > session.StartedAt ? slot.Start : session.StartedAt,
                To: slot.End < finish ? slot.End : finish,
                Price: slot.SekPerKwh))
            .Where(slot => slot.To > slot.From && double.IsFinite(slot.Price))
            .ToArray();
        if (covered.Length == 0)
        {
            return null;
        }

        var seconds = covered.Sum(slot => (slot.To - slot.From).TotalSeconds);
        if (!(seconds > 0))
        {
            return null;
        }

        var weighted = covered.Sum(slot => (slot.To - slot.From).TotalSeconds * slot.Price) / seconds;
        var highest = covered.Max(slot => slot.Price);
        var difference = highest - weighted;
        if (!(difference > 0))
        {
            return null;
        }

        // A raw spot series is retailed once; an all-in series already carries the fees.
        return difference * energy * (allIn ? 1 : 1);
    }

    /// <summary>
    /// A completed session whose peak is far below this vehicle's usual peak at the same named
    /// location. It needs three comparable sessions before it can fire, so a first visit never does.
    /// </summary>
    public static bool SessionPeakAnomaly(
        double currentPeakKw,
        IEnumerable<double> priorPeaksKwAtSameLocation)
    {
        ArgumentNullException.ThrowIfNull(priorPeaksKwAtSameLocation);
        var priors = priorPeaksKwAtSameLocation.Where(peak => double.IsFinite(peak) && peak > 0).ToArray();
        if (priors.Length < 3 || !(currentPeakKw > 0))
        {
            return false;
        }

        var median = Statistics.Median(priors);
        return median is { } middle && middle > 0 && currentPeakKw < middle * 0.6;
    }

    /// <summary>The ids of completed sessions whose peak looks derated at their location.</summary>
    public static IReadOnlySet<string> SessionPeakAnomalies(
        IEnumerable<HistoryChargingSession> sessions,
        IEnumerable<SavedChargingLocation>? savedLocations = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var names = GroupedChargingLocationNames(sessions, savedLocations);
        // Online median per location (two heaps): the old shape re-sorted every prior peak for
        // every session through SessionPeakAnomaly/Statistics.Median, O(n^2 log n) per location.
        // The heaps hold exactly the finite positive priors SessionPeakAnomaly filters to, and
        // Median() below matches Statistics.Median (middle value, or mean of the two middles).
        var byLocation = new Dictionary<string, PeakMedian>(StringComparer.OrdinalIgnoreCase);
        var flagged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in sessions.OrderBy(session => session.StartedAt))
        {
            if (session.PeakPowerKw is not { } peak || !(peak > 0) || session.IsActive)
            {
                continue;
            }

            var name = names.GetValueOrDefault(session.Id) ?? string.Empty;
            if (name.Length == 0)
            {
                continue;
            }

            if (!byLocation.TryGetValue(name, out var tracker))
            {
                tracker = new PeakMedian();
                byLocation[name] = tracker;
            }

            if (tracker.Count >= 3 && tracker.Median() is { } middle && middle > 0
                && peak < middle * 0.6)
            {
                flagged.Add(session.Id);
            }

            tracker.Add(peak);
        }

        return flagged;
    }

    /// <summary>Running median of finite positive peaks: a max-heap lower half and a min-heap
    /// upper half, with the lower half never smaller by more than one.</summary>
    private sealed class PeakMedian
    {
        private readonly PriorityQueue<double, double> lower = new();
        private readonly PriorityQueue<double, double> upper = new();

        public int Count => lower.Count + upper.Count;

        public void Add(double peak)
        {
            if (!double.IsFinite(peak) || !(peak > 0))
            {
                return;
            }

            if (lower.Count == 0 || peak <= lower.Peek())
            {
                lower.Enqueue(peak, -peak);
            }
            else
            {
                upper.Enqueue(peak, peak);
            }

            if (lower.Count > upper.Count + 1)
            {
                var moved = lower.Dequeue();
                upper.Enqueue(moved, moved);
            }
            else if (upper.Count > lower.Count)
            {
                var moved = upper.Dequeue();
                lower.Enqueue(moved, -moved);
            }
        }

        public double? Median()
        {
            if (lower.Count == 0)
            {
                return null;
            }

            return lower.Count > upper.Count
                ? lower.Peek()
                : (lower.Peek() + upper.Peek()) / 2;
        }
    }

    // ---------------------------------------------------------------- charging aggregates (LOG-03)

    public static double? SessionsPerWeek(IEnumerable<HistoryChargingSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var ordered = sessions.OrderBy(session => session.StartedAt).ToArray();
        if (ordered.Length < 2)
        {
            return null;
        }

        var weeks = (ordered[^1].StartedAt - ordered[0].StartedAt).TotalDays / 7;
        return weeks > 0 ? ordered.Length / weeks : null;
    }

    /// <summary>
    /// Matches a session's observed peak against the reader's peak-power chip. A missing peak is
    /// unknown, not zero, so it never matches a bucket that claims a range.
    /// </summary>
    public static bool MatchesPeakPower(double? peakPowerKw, string? bucket)
    {
        if (string.IsNullOrEmpty(bucket) || bucket == "all")
        {
            return true;
        }

        if (peakPowerKw is not { } peak || !double.IsFinite(peak) || peak <= 0)
        {
            return false;
        }

        return bucket switch
        {
            "low" => peak < 11,
            "mid" => peak >= 11 && peak <= 50,
            "high" => peak > 50,
            _ => true
        };
    }

    public static TimeOfDayBucket TimeOfDayFor(DateTimeOffset instant, TimeZoneInfo? zone = null)
    {
        var hour = HomeClock.ToHome(instant, HomeClock.Resolve(zone)).Hour;
        return hour switch
        {
            >= 0 and < 6 => TimeOfDayBucket.Night,
            >= 6 and < 12 => TimeOfDayBucket.Morning,
            >= 12 and < 18 => TimeOfDayBucket.Afternoon,
            _ => TimeOfDayBucket.Evening
        };
    }

    public static IReadOnlyDictionary<TimeOfDayBucket, double> EnergyByTimeOfDay(
        IEnumerable<HistoryChargingSession> sessions, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var totals = new Dictionary<TimeOfDayBucket, double>();
        foreach (var session in sessions)
        {
            var bucket = TimeOfDayFor(session.StartedAt, zone);
            totals[bucket] = totals.GetValueOrDefault(bucket) + SessionEnergy(session).Kwh;
        }

        return totals;
    }

    /// <summary>The most common start-time bucket, or null when every bucket has the same weight.</summary>
    public static TimeOfDayBucket? DominantChargingTime(
        IEnumerable<HistoryChargingSession> sessions, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var counts = sessions
            .GroupBy(session => TimeOfDayFor(session.StartedAt, zone))
            .Select(group => (Bucket: group.Key, Count: group.Count()))
            .OrderByDescending(entry => entry.Count)
            .ToArray();
        return counts.Length == 0 || (counts.Length > 1 && counts[0].Count == counts[1].Count)
            ? null
            : counts[0].Bucket;
    }

    /// <summary>Linear-interpolated percentile over finite values; null when empty.</summary>
    public static double? Percentile(IEnumerable<double> values, double percentile)
    {
        ArgumentNullException.ThrowIfNull(values);
        var ordered = values.Where(double.IsFinite).OrderBy(value => value).ToArray();
        if (ordered.Length == 0)
        {
            return null;
        }

        var position = Math.Clamp(percentile, 0, 100) / 100 * (ordered.Length - 1);
        var low = (int)Math.Floor(position);
        var high = (int)Math.Ceiling(position);
        return low == high
            ? ordered[low]
            : ordered[low] + (ordered[high] - ordered[low]) * (position - low);
    }

    public sealed record MonthlyChargingEnergy(
        DateTimeOffset Month,
        double EnergyKwh,
        double? Cost,
        string? Currency);

    public static IReadOnlyList<MonthlyChargingEnergy> MonthlyChargingEnergyByMonth(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string fallbackCurrency,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var home = HomeClock.Resolve(zone);
        var energy = new Dictionary<DateTimeOffset, double>();
        var costs = new Dictionary<DateTimeOffset, double>();
        var currencies = new Dictionary<DateTimeOffset, HashSet<string>>();
        foreach (var session in sessions)
        {
            var local = HomeClock.ToHome(session.StartedAt, home).DateTime;
            var month = HomeClock.AtWallClock(new DateOnly(local.Year, local.Month, 1), 0, 0, home);
            energy[month] = energy.GetValueOrDefault(month) + SessionEnergy(session).Kwh;
            var cost = SessionCost(session, policy, fallbackPricePerKwh, fallbackCurrency);
            if (cost is { } priced)
            {
                costs[month] = costs.GetValueOrDefault(month) + priced.Amount;
                if (!currencies.TryGetValue(month, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    currencies[month] = set;
                }

                set.Add(CurrencyCode.Normalize(priced.Currency, fallbackCurrency));
            }
        }

        return energy.Keys.OrderBy(month => month).Select(month =>
        {
            var set = currencies.GetValueOrDefault(month) ?? new HashSet<string>();
            var one = set.Count == 1 ? set.First() : null;
            return new MonthlyChargingEnergy(
                month,
                energy[month],
                one is null ? null : costs.GetValueOrDefault(month),
                one);
        }).ToArray();
    }

    public sealed record LocationStat(
        string Name,
        int SessionCount,
        double EnergyKwh,
        double AveragePeakKw,
        double? Cost,
        string? Currency,
        double? Latitude = null,
        double? Longitude = null);

    public sealed record SavedChargingLocation(
        string Name,
        double? Latitude = null,
        double? Longitude = null,
        string? Alias = null);

    /// <summary>
    /// Resolves a session's display location. A saved location's alias wins over the raw session
    /// label; without an alias a coordinate within ~150 m of a saved anchor is the same place.
    /// </summary>
    public static IReadOnlyDictionary<string, string> GroupedChargingLocationNames(
        IEnumerable<HistoryChargingSession> sessions,
        IEnumerable<SavedChargingLocation>? savedLocations = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var places = (savedLocations ?? [])
            .Where(place => !string.IsNullOrWhiteSpace(place.Name))
            .Select(place => place with
            {
                Name = place.Alias is { Length: > 0 } alias ? alias.Trim() : place.Name.Trim()
            })
            .ToArray();
        var byLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var savedSource = (savedLocations ?? []).Where(place => !string.IsNullOrWhiteSpace(place.Name));
        foreach (var place in savedSource)
        {
            var display = place.Alias is { Length: > 0 } alias ? alias.Trim() : place.Name.Trim();
            byLabel[place.Name.Trim()] = display;
            if (place.Alias is { Length: > 0 } aliasName)
            {
                byLabel[aliasName.Trim()] = display;
            }
        }
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var session in sessions)
        {
            if (!string.IsNullOrWhiteSpace(session.LocationName)
                && byLabel.TryGetValue(session.LocationName.Trim(), out var renamed))
            {
                result[session.Id] = renamed;
                continue;
            }

            string? nearest = null;
            var nearestDistance = double.MaxValue;
            foreach (var place in places)
            {
                if (place.Latitude is not { } latitude || place.Longitude is not { } longitude
                    || session.Latitude is not { } sessionLatitude || session.Longitude is not { } sessionLongitude)
                {
                    continue;
                }

                var distance = HaversineKm(sessionLatitude, sessionLongitude, latitude, longitude);
                if (distance <= 0.15 && distance < nearestDistance)
                {
                    nearest = place.Name;
                    nearestDistance = distance;
                }
            }

            result[session.Id] = nearest ?? (string.IsNullOrWhiteSpace(session.LocationName)
                ? string.Empty
                : session.LocationName.Trim());
        }

        return result;
    }

    private static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double radius = 6371;
        double Radians(double degrees) => degrees * Math.PI / 180;
        var dLat = Radians(lat2 - lat1);
        var dLon = Radians(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(Radians(lat1)) * Math.Cos(Radians(lat2))
            * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * radius * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    public static IReadOnlyList<LocationStat> LocationStats(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string fallbackCurrency,
        string unknownLabel,
        IEnumerable<SavedChargingLocation>? savedLocations = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var source = sessions.ToArray();
        var names = GroupedChargingLocationNames(source, savedLocations);
        var places = (savedLocations ?? []).ToArray();
        var byName = new Dictionary<string, (int Count, double Energy, double PeakSum, int Peaks,
            double Cost, HashSet<string> Currencies, double? Latitude, double? Longitude)>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in source)
        {
            var name = names.GetValueOrDefault(session.Id);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = unknownLabel;
            }

            var current = byName.GetValueOrDefault(name);
            var peak = session.PeakPowerKw;
            var cost = SessionCost(session, policy, fallbackPricePerKwh, fallbackCurrency);
            var currencies = current.Currencies ?? new HashSet<string>(StringComparer.Ordinal);
            if (cost is { } priced)
            {
                current.Cost += priced.Amount;
                currencies.Add(CurrencyCode.Normalize(priced.Currency, fallbackCurrency));
            }

            var place = places.FirstOrDefault(item => string.Equals(
                item.Alias is { Length: > 0 } alias ? alias : item.Name, name,
                StringComparison.OrdinalIgnoreCase));
            byName[name] = (
                current.Count + 1,
                current.Energy + SessionEnergy(session).Kwh,
                current.PeakSum + (peak is > 0 ? peak.Value : 0),
                current.Peaks + (peak is > 0 ? 1 : 0),
                current.Cost,
                currencies,
                current.Latitude ?? place?.Latitude,
                current.Longitude ?? place?.Longitude);
        }

        return byName
            .Select(entry =>
            {
                var currency = entry.Value.Currencies.Count == 1 ? entry.Value.Currencies.First() : null;
                return new LocationStat(
                    entry.Key,
                    entry.Value.Count,
                    entry.Value.Energy,
                    entry.Value.Peaks > 0 ? entry.Value.PeakSum / entry.Value.Peaks : 0,
                    currency is null ? null : entry.Value.Cost,
                    currency,
                    entry.Value.Latitude,
                    entry.Value.Longitude);
            })
            .OrderByDescending(stat => stat.SessionCount)
            .ThenByDescending(stat => stat.EnergyKwh)
            .ThenBy(stat => stat.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reference price minus what market-priced sessions actually paid.</summary>
    public sealed record SpotSavings(
        double Paid,
        double Reference,
        double EnergyKwh,
        int SessionCount)
    {
        public double Saved => Reference - Paid;
        public double? Percent => Reference > 0 ? Saved / Reference * 100 : null;
    }

    public static SpotSavings? SpotSavingsForSessions(
        IEnumerable<HistoryChargingSession> sessions, double fixedPricePerKwh)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (!(fixedPricePerKwh > 0) || !double.IsFinite(fixedPricePerKwh))
        {
            return null;
        }

        var result = new SpotSavings(0, 0, 0, 0);
        foreach (var session in sessions)
        {
            if (session.SpotEstimatedCost is not { } spot || !double.IsFinite(spot)
                || !(SessionEnergy(session).Kwh > 0))
            {
                continue;
            }

            var energy = SessionEnergy(session).Kwh;
            result = new SpotSavings(
                result.Paid + spot,
                result.Reference + energy * fixedPricePerKwh,
                result.EnergyKwh + energy,
                result.SessionCount + 1);
        }

        return result.SessionCount > 0 ? result : null;
    }

    // ---------------------------------------------------------------- driving (LOG-04)

    public sealed record DistanceBucket(DateTimeOffset Start, double DistanceKm);

    public static IReadOnlyList<DistanceBucket> DailyDistance(
        IEnumerable<DetectedTrip> trips, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        return DistanceByBucket(trips, trip => DayBucket(trip.EndedAt, home));
    }

    public static IReadOnlyList<DistanceBucket> WeeklyDistance(
        IEnumerable<DetectedTrip> trips, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        return DistanceByBucket(trips, trip => WeekBucket(trip.EndedAt, home));
    }

    private static IReadOnlyList<DistanceBucket> DistanceByBucket(
        IEnumerable<DetectedTrip> trips, Func<DetectedTrip, DateTimeOffset> bucket)
    {
        ArgumentNullException.ThrowIfNull(trips);
        var totals = new Dictionary<DateTimeOffset, double>();
        foreach (var trip in trips)
        {
            var key = bucket(trip);
            totals[key] = totals.GetValueOrDefault(key) + trip.DistanceKm;
        }

        return totals.OrderBy(entry => entry.Key)
            .Select(entry => new DistanceBucket(entry.Key, entry.Value))
            .ToArray();
    }

    public static DateTimeOffset DayBucket(DateTimeOffset instant, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var local = HomeClock.ToHome(instant, home).DateTime;
        return HomeClock.AtWallClock(new DateOnly(local.Year, local.Month, local.Day), 0, 0, home);
    }

    public static DateTimeOffset WeekBucket(DateTimeOffset instant, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var day = DayBucket(instant, home);
        var local = HomeClock.ToHome(day, home).DateTime;
        var start = new DateOnly(local.Year, local.Month, local.Day);
        while (start.DayOfWeek != DayOfWeek.Monday)
        {
            start = start.AddDays(-1);
        }

        return HomeClock.AtWallClock(start, 0, 0, home);
    }

    public static DateTimeOffset MonthBucket(DateTimeOffset instant, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var local = HomeClock.ToHome(instant, home).DateTime;
        return HomeClock.AtWallClock(new DateOnly(local.Year, local.Month, 1), 0, 0, home);
    }

    public static DetectedTrip? LongestTrip(IEnumerable<DetectedTrip> trips)
    {
        ArgumentNullException.ThrowIfNull(trips);
        return trips.OrderByDescending(trip => trip.DistanceKm).FirstOrDefault();
    }

    /// <summary>Average speed, guarded against an implausibly short or impossibly fast trip.</summary>
    public static double? AverageSpeedKmh(DetectedTrip trip)
    {
        ArgumentNullException.ThrowIfNull(trip);
        var seconds = (trip.EndedAt - trip.StartedAt).TotalSeconds;
        if (seconds < 30 || !(trip.DistanceKm >= 0) || !double.IsFinite(trip.DistanceKm))
        {
            return null;
        }

        var average = trip.DistanceKm / (seconds / 3_600);
        return double.IsFinite(average) && average <= 200 ? average : null;
    }

    public sealed record HourBucket(int Hour, int TripCount, double DistanceKm);

    public static IReadOnlyList<HourBucket> TripsByHourOfDay(
        IEnumerable<DetectedTrip> trips, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(trips);
        var home = HomeClock.Resolve(zone);
        var counts = new int[24];
        var distances = new double[24];
        foreach (var trip in trips)
        {
            var hour = HomeClock.ToHome(trip.StartedAt, home).Hour;
            if (hour is < 0 or >= 24)
            {
                continue;
            }

            counts[hour]++;
            distances[hour] += trip.DistanceKm;
        }

        return Enumerable.Range(0, 24)
            .Select(hour => new HourBucket(hour, counts[hour], distances[hour]))
            .ToArray();
    }

    public sealed record WeekdayWeekendSplit(
        double WeekdayKm,
        double WeekendKm,
        int WeekdayTripCount,
        int WeekendTripCount,
        int WeekdayDayCount,
        int WeekendDayCount)
    {
        public double WeekdayKmPerDay => WeekdayDayCount > 0 ? WeekdayKm / WeekdayDayCount : 0;
        public double WeekendKmPerDay => WeekendDayCount > 0 ? WeekendKm / WeekendDayCount : 0;
    }

    public static WeekdayWeekendSplit WeekdayWeekendDistance(
        IEnumerable<DetectedTrip> trips, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(trips);
        var home = HomeClock.Resolve(zone);
        var source = trips.ToArray();
        var weekdayKm = 0d;
        var weekendKm = 0d;
        var weekdayTrips = 0;
        var weekendTrips = 0;
        foreach (var trip in source)
        {
            var local = HomeClock.ToHome(trip.StartedAt, home);
            if (local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                weekendKm += trip.DistanceKm;
                weekendTrips++;
            }
            else
            {
                weekdayKm += trip.DistanceKm;
                weekdayTrips++;
            }
        }

        var (weekdayDays, weekendDays) = CalendarDays(source.Select(trip => trip.StartedAt), home);
        return new WeekdayWeekendSplit(
            weekdayKm, weekendKm, weekdayTrips, weekendTrips, weekdayDays, weekendDays);
    }

    private static (int Weekday, int Weekend) CalendarDays(
        IEnumerable<DateTimeOffset> dates, TimeZoneInfo home)
    {
        var source = dates.ToArray();
        if (source.Length == 0)
        {
            return (0, 0);
        }

        var first = DayBucket(source.Min(), home);
        var last = DayBucket(source.Max(), home);
        var weekday = 0;
        var weekend = 0;
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            var local = HomeClock.ToHome(day, home);
            if (local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                weekend++;
            }
            else
            {
                weekday++;
            }
        }

        return (weekday, weekend);
    }

    /// <summary>(temperature, consumption) pairs with a plausible consumption only.</summary>
    public static IReadOnlyList<(double Temperature, double Consumption)> TemperatureConsumptionPairs(
        IEnumerable<DetectedTrip> trips)
    {
        ArgumentNullException.ThrowIfNull(trips);
        return trips
            .Where(trip => trip.AmbientTemperatureCelsius is { } temperature
                && double.IsFinite(temperature)
                && trip.AverageConsumption is { } consumption
                && double.IsFinite(consumption)
                && consumption >= MinEfficiencyKwhPer100Km
                && consumption <= MaxEfficiencyKwhPer100Km)
            .Select(trip => (trip.AmbientTemperatureCelsius!.Value, trip.AverageConsumption!.Value))
            .ToArray();
    }

    /// <summary>Pearson correlation between ambient temperature and consumption; null below five pairs.</summary>
    public static double? TemperatureConsumptionCorrelation(IEnumerable<DetectedTrip> trips)
    {
        var pairs = TemperatureConsumptionPairs(trips);
        return pairs.Count >= 5
            ? Statistics.PearsonCorrelation(pairs.Select(pair => (pair.Temperature, pair.Consumption)).ToArray())
            : null;
    }

    public sealed record ConsumptionTemperatureSlope(
        double PercentPer10DegreesColder, int ObservationCount);

    /// <summary>
    /// A quantified cold-weather penalty: the OLS slope of consumption against temperature,
    /// expressed as a percentage of the median consumption per 10 °C of cooling. Null when the
    /// fit runs the wrong way or the effect is within ordinary trip noise.
    /// </summary>
    public static ConsumptionTemperatureSlope? TemperatureConsumptionSlope(IEnumerable<DetectedTrip> trips)
    {
        var pairs = TemperatureConsumptionPairs(trips);
        if (pairs.Count < 5)
        {
            return null;
        }

        var fit = Statistics.LinearRegression(pairs.Select(pair => (pair.Temperature, pair.Consumption)).ToArray());
        var median = Statistics.Median(pairs.Select(pair => pair.Consumption).ToArray());
        if (fit is not { } line || !(line.Slope < 0) || median is not { } middle || !(middle > 0))
        {
            return null;
        }

        var percent = -line.Slope * 10 / middle * 100;
        return percent >= 2
            ? new ConsumptionTemperatureSlope(percent, pairs.Count)
            : null;
    }

    // ---------------------------------------------------------------- period comparisons (LOG-05)

    public sealed record HistoryWindows(HistoryRange Current, HistoryRange Previous);

    /// <summary>Elapsed part of this month paired with the same elapsed slice one month earlier.</summary>
    public static HistoryWindows MonthToDateWindows(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var monthStart = MonthBucket(now, home);
        var local = HomeClock.ToHome(monthStart, home).DateTime;
        var previousStart = HomeClock.AtWallClock(
            new DateOnly(local.Year, local.Month, 1).AddMonths(-1), 0, 0, home);
        var elapsed = now > monthStart ? now - monthStart : TimeSpan.Zero;
        var previousLength = monthStart - previousStart;
        var previousEnd = previousStart + (elapsed < previousLength ? elapsed : previousLength);
        return new HistoryWindows(
            new HistoryRange(monthStart, now),
            new HistoryRange(previousStart, previousEnd));
    }

    /// <summary>Year-to-date paired with the identical calendar slice one year earlier.</summary>
    public static HistoryWindows YearToDateWindows(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var localNow = HomeClock.ToHome(now, home).DateTime;
        var yearStart = HomeClock.AtWallClock(new DateOnly(localNow.Year, 1, 1), 0, 0, home);
        var previousYearStart = HomeClock.AtWallClock(new DateOnly(localNow.Year - 1, 1, 1), 0, 0, home);
        var previousEnd = HomeClock.AtWallClock(
            new DateOnly(localNow.Year - 1, localNow.Month, localNow.Day), 0, 0, home)
            .AddHours(localNow.Hour).AddMinutes(localNow.Minute).AddSeconds(localNow.Second);
        return new HistoryWindows(
            new HistoryRange(yearStart, now),
            new HistoryRange(previousYearStart, previousEnd));
    }

    /// <summary>
    /// Month-end projection from a month-to-date total. Needs three full elapsed days so the
    /// first drive of the month cannot project a whole month.
    /// </summary>
    public static double? MonthEndProjection(
        double monthToDate, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (!(monthToDate > 0) || !double.IsFinite(monthToDate))
        {
            return null;
        }

        var home = HomeClock.Resolve(zone);
        var start = MonthBucket(now, home);
        var elapsed = (now - start).TotalDays;
        if (elapsed < 3)
        {
            return null;
        }

        var local = HomeClock.ToHome(now, home).DateTime;
        var days = DateTime.DaysInMonth(local.Year, local.Month);
        return monthToDate / elapsed * days;
    }

    // ---------------------------------------------------------------- emissions (LOG-06)

    /// <summary>
    /// The comparison only makes sense for a battery-electric car. A plug-in hybrid still burns
    /// fuel, so its electric kilometres are not a like-for-like petrol comparison.
    /// </summary>
    public static bool CanCompareEmissions(VehiclePowertrain powertrain) =>
        powertrain == VehiclePowertrain.BatteryElectric;

    // ---------------------------------------------------------------- lifetime extras (LOG-07)

    public static double? CostPer100Km(double? consumptionKwhPer100Km, double? pricePerKwh) =>
        consumptionKwhPer100Km is > 0 && pricePerKwh is > 0
            ? consumptionKwhPer100Km * pricePerKwh
            : null;

    /// <summary>Lifetime spend per kilometre. Both the spend and the distance must be proven.</summary>
    public static double? LifetimeCostPerKm(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string fallbackCurrency,
        IReadOnlyList<OdometerPoint> odometerPoints,
        double fuelCost = 0)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var priced = sessions
            .Select(session => SessionCost(session, policy, fallbackPricePerKwh, fallbackCurrency))
            .ToArray();
        if (priced.Length == 0 || priced.Any(cost => cost is null))
        {
            return null;
        }

        var currency = CurrencyCode.Normalize(null, fallbackCurrency);
        if (priced.Any(cost => !CurrencyCode.Same(cost!.Value.Currency, currency)))
        {
            return null;
        }

        var spend = priced.Sum(cost => cost!.Value.Amount) + Math.Max(0, fuelCost);
        return spend > 0 && DistanceCovered(odometerPoints) is { } distance && distance >= 100
            ? spend / distance
            : null;
    }

    public sealed record SeasonalEfficiency(double? ColdAverage, double? MildAverage, double? WarmAverage);

    public static SeasonalEfficiency SeasonalEfficiencyFrom(IEnumerable<TelemetrySample> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var cold = new List<double>();
        var mild = new List<double>();
        var warm = new List<double>();
        foreach (var record in records)
        {
            if (record.AverageConsumption is not { } consumption
                || !double.IsFinite(consumption)
                || consumption < MinEfficiencyKwhPer100Km
                || consumption > MaxEfficiencyKwhPer100Km
                || record.AmbientTemperatureCelsius is not { } temperature
                || !double.IsFinite(temperature))
            {
                continue;
            }

            if (temperature < 5)
            {
                cold.Add(consumption);
            }
            else if (temperature <= 15)
            {
                mild.Add(consumption);
            }
            else
            {
                warm.Add(consumption);
            }
        }

        return new SeasonalEfficiency(Average(cold), Average(mild), Average(warm));
    }

    private static double? Average(IReadOnlyCollection<double> values) =>
        values.Count > 0 ? values.Average() : null;

    public static double? AverageEfficiency(IEnumerable<EfficiencyPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var values = points.Select(point => point.KwhPer100Km)
            .Where(value => double.IsFinite(value)).ToArray();
        return values.Length > 0 ? values.Average() : null;
    }

    public static double? MedianEfficiency(IEnumerable<EfficiencyPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        return Statistics.Median(points.Select(point => point.KwhPer100Km)
            .Where(value => double.IsFinite(value)).ToArray());
    }

    public sealed record MonthlyConsumption(DateTimeOffset Month, double Raw, double Normalised);

    public static IReadOnlyList<MonthlyConsumption> MonthlyNormalisedConsumption(
        IEnumerable<DetectedTrip> trips, double referenceCelsius = 15, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(trips);
        var home = HomeClock.Resolve(zone);
        var usable = trips
            .Where(trip => trip.AmbientTemperatureCelsius is { } temperature
                && double.IsFinite(temperature)
                && trip.AverageConsumption is { } consumption
                && double.IsFinite(consumption)
                && consumption >= MinEfficiencyKwhPer100Km
                && consumption <= MaxEfficiencyKwhPer100Km)
            .Select(trip => (
                Month: MonthBucket(trip.EndedAt, home),
                Temperature: trip.AmbientTemperatureCelsius!.Value,
                Consumption: trip.AverageConsumption!.Value))
            .ToArray();
        var fit = Statistics.LinearRegression(
            usable.Select(item => (item.Temperature, item.Consumption)).ToArray());
        if (fit is not { } line)
        {
            return [];
        }

        double Fitted(double temperature) => line.Intercept + line.Slope * temperature;
        var reference = Fitted(referenceCelsius);
        if (!(reference > 0) || usable.Any(item => Fitted(item.Temperature) <= 0))
        {
            return [];
        }

        return usable
            .GroupBy(item => item.Month)
            .Where(group => group.Count() >= 2)
            .Select(group => new MonthlyConsumption(
                group.Key,
                group.Average(item => item.Consumption),
                group.Average(item => item.Consumption * reference / Fitted(item.Temperature))))
            .OrderBy(item => item.Month)
            .ToArray();
    }

    public sealed record EnergySplit(DateTimeOffset Month, double Driving, double Climate, double Battery, double Other)
    {
        public double Total => Driving + Climate + Battery + Other;
    }

    /// <summary>
    /// Splits recorded "energy used since the last charge" readings by month. The reading only
    /// grows until a charge resets it, so each cycle's highest reading is its tally and a fall of
    /// more than a tenth starts a new cycle. Cycles count in the month of their last reading.
    /// </summary>
    public static IReadOnlyList<EnergySplit> MonthlyEnergySplit(
        IEnumerable<(DateTimeOffset Timestamp, double Driving, double Climate, double Battery, double Other)> samples,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var home = HomeClock.Resolve(zone);
        var finished = new List<(DateTimeOffset At, double Driving, double Climate, double Battery, double Other)>();
        (DateTimeOffset At, double Driving, double Climate, double Battery, double Other)? peak = null;
        foreach (var sample in samples.OrderBy(item => item.Timestamp))
        {
            var total = sample.Driving + sample.Climate + sample.Battery + sample.Other;
            if (peak is { } current
                && total < (current.Driving + current.Climate + current.Battery + current.Other) * 0.9)
            {
                finished.Add(current);
                peak = sample;
            }
            else if (peak is null || total >= peak.Value.Driving + peak.Value.Climate
                + peak.Value.Battery + peak.Value.Other)
            {
                peak = sample;
            }
        }

        if (peak is { } last)
        {
            finished.Add(last);
        }

        var months = new Dictionary<DateTimeOffset, EnergySplit>();
        foreach (var cycle in finished)
        {
            var month = MonthBucket(cycle.At, home);
            var row = months.GetValueOrDefault(month) ?? new EnergySplit(month, 0, 0, 0, 0);
            months[month] = row with
            {
                Driving = row.Driving + cycle.Driving,
                Climate = row.Climate + cycle.Climate,
                Battery = row.Battery + cycle.Battery,
                Other = row.Other + cycle.Other
            };
        }

        return months.Values.OrderBy(row => row.Month).ToArray();
    }

    public sealed record CoverageDay(DateTimeOffset Day, int Hours);

    public static IReadOnlyList<CoverageDay> RecordingCoverage(
        IEnumerable<DateTimeOffset> timestamps, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(timestamps);
        var home = HomeClock.Resolve(zone);
        var hours = new Dictionary<DateTimeOffset, HashSet<int>>();
        foreach (var stamp in timestamps)
        {
            var day = DayBucket(stamp, home);
            var hour = HomeClock.ToHome(stamp, home).Hour;
            if (!hours.TryGetValue(day, out var set))
            {
                set = [];
                hours[day] = set;
            }

            set.Add(hour);
        }

        return hours.OrderBy(entry => entry.Key)
            .Select(entry => new CoverageDay(entry.Key, entry.Value.Count))
            .ToArray();
    }

    public sealed record SoftwareChange(DateTimeOffset Date, string Version);

    /// <summary>Every software version after the first: the first row is the starting version.</summary>
    public static IReadOnlyList<SoftwareChange> SoftwareChanges(
        IEnumerable<(DateTimeOffset Timestamp, string? Version)> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var ordered = records.OrderBy(record => record.Timestamp).ToArray();
        var changes = new List<SoftwareChange>();
        string? previous = null;
        foreach (var record in ordered)
        {
            if (string.IsNullOrWhiteSpace(record.Version))
            {
                continue;
            }

            var version = record.Version.Trim();
            if (previous is not null && !string.Equals(previous, version, StringComparison.Ordinal))
            {
                changes.Add(new SoftwareChange(record.Timestamp, version));
            }

            previous = version;
        }

        return changes;
    }

    public sealed record ServiceProjection(DateTimeOffset? ProjectedDate, double? ProjectedOdometerKm);

    /// <summary>
    /// Projects the next service date from the car's remaining distance/time and the observed
    /// km/day. Derived only from reported values; no provider supplies a predicted date.
    /// </summary>
    public static ServiceProjection? ProjectService(
        double? currentOdometerKm,
        int? distanceToServiceKm,
        int? daysToService,
        IReadOnlyList<OdometerPoint> odometerPoints,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(odometerPoints);
        double? rate = null;
        if (odometerPoints.Count >= 2)
        {
            var days = (odometerPoints[^1].Timestamp - odometerPoints[0].Timestamp).TotalDays;
            var km = odometerPoints[^1].OdometerKm - odometerPoints[0].OdometerKm;
            if (days >= 7 && km > 0)
            {
                rate = km / days;
            }
        }

        DateTimeOffset? fromDistance = distanceToServiceKm is > 0 && rate is > 0
            ? now.AddDays(distanceToServiceKm.Value / rate.Value)
            : null;
        DateTimeOffset? fromDays = daysToService is > 0
            ? now.AddDays(daysToService.Value)
            : null;
        var candidates = new[] { fromDistance, fromDays }.Where(date => date is not null)
            .Select(date => date!.Value).ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var projected = candidates.Min();
        var odometer = currentOdometerKm ?? (odometerPoints.Count > 0 ? odometerPoints[^1].OdometerKm : null);
        return new ServiceProjection(
            projected,
            rate is > 0 && odometer is not null
                ? odometer + rate.Value * Math.Max(0, (projected - now).TotalDays)
                : null);
    }

    public sealed record BatteryWarrantyProjection(
        double KilometresLeft,
        DateTimeOffset? ReachesLimitOn,
        bool DistanceRunsOutFirst);

    public static BatteryWarrantyProjection? BatteryWarrantyOutlook(
        double odometerKm,
        int? limitKm,
        DateTimeOffset? validUntil,
        double? kmPerDay,
        DateTimeOffset now)
    {
        if (limitKm is not > 0 || !double.IsFinite(odometerKm))
        {
            return null;
        }

        var left = Math.Max(0, limitKm.Value - odometerKm);
        DateTimeOffset? reaches = kmPerDay is { } rate && rate > 0 && double.IsFinite(rate)
            ? now.AddDays(left / rate)
            : null;
        var distanceFirst = reaches is { } date && (validUntil is not { } expiry || date < expiry);
        return new BatteryWarrantyProjection(left, reaches, distanceFirst);
    }

    /// <summary>Home charging's share of the period's energy. Unknown when the total is zero.</summary>
    public static double? HouseLoadShare(IEnumerable<HistoryChargingSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var all = 0d;
        var home = 0d;
        foreach (var session in sessions)
        {
            var energy = SessionEnergy(session).Kwh;
            if (!(energy > 0) || !double.IsFinite(energy))
            {
                continue;
            }

            all += energy;
            if (session.Place == ChargingSessionPlace.Home)
            {
                home += energy;
            }
        }

        return all > 0 ? home / all * 100 : null;
    }

    public sealed record FilterLife(double DaysRemaining, double PercentPerDay);

    /// <summary>
    /// Estimated remaining cabin-filter life from the observed decline. It is explicitly a
    /// guesstimate: at least 0.5 points lost over seven days is required.
    /// </summary>
    public static FilterLife? FilterLifeEstimate(IEnumerable<AirQualityReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var chronological = readings
            .Where(reading => reading.FilterRemainingPercent is { } percent
                && double.IsFinite(percent) && percent >= 0 && percent <= 100)
            .OrderBy(reading => reading.Timestamp)
            .Select(reading => (reading.Timestamp, Percent: reading.FilterRemainingPercent!.Value))
            .ToArray();
        if (chronological.Length < 2)
        {
            return null;
        }

        var days = (chronological[^1].Timestamp - chronological[0].Timestamp).TotalDays;
        var dropped = chronological[0].Percent - chronological[^1].Percent;
        if (days < 7 || dropped < 0.5 || !(chronological[^1].Percent > 0))
        {
            return null;
        }

        var perDay = dropped / days;
        return perDay > 0
            ? new FilterLife(chronological[^1].Percent / perDay, perDay)
            : null;
    }

    /// <summary>AQI at or below this is a comfortable cabin; above it the card calls the reading elevated.</summary>
    public const double ModerateAqiThreshold = 50;

    // ---------------------------------------------------------------- air quality (LOG-09)

    public static IReadOnlyList<ObservationChartPoint> AirQualitySeries(
        IEnumerable<AirQualityReading> readings,
        AirQualityMetric metric)
    {
        ArgumentNullException.ThrowIfNull(readings);
        return readings
            .Select(reading => (reading.Timestamp, Value: metric switch
            {
                AirQualityMetric.AirQualityIndex => reading.AirQualityIndex,
                AirQualityMetric.ParticulateMatter25 => reading.ParticulateMatter25,
                AirQualityMetric.ParticulateMatter10 => reading.ParticulateMatter10,
                _ => reading.FilterRemainingPercent
            }))
            .Where(item => item.Value is { } value && double.IsFinite(value))
            .OrderBy(item => item.Timestamp)
            .Select(item => new ObservationChartPoint(item.Timestamp, metric.ToString(), item.Value!.Value))
            .ToArray();
    }

    public static AirQualityMetric? FirstReportedAirQualityMetric(IEnumerable<AirQualityReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var source = readings.ToArray();
        foreach (var metric in Enum.GetValues<AirQualityMetric>())
        {
            if (AirQualitySeries(source, metric).Count > 0)
            {
                return metric;
            }
        }

        return null;
    }

    public static string AirQualityMetricLabel(AirQualityMetric metric) => metric switch
    {
        AirQualityMetric.AirQualityIndex => "AQI",
        AirQualityMetric.ParticulateMatter25 => "PM2.5",
        AirQualityMetric.ParticulateMatter10 => "PM10",
        _ => "Filter"
    };

    public static string AirQualityMetricUnit(AirQualityMetric metric) =>
        metric == AirQualityMetric.FilterRemainingPercent ? "%" : string.Empty;

    // ---------------------------------------------------------------- tyres (LOG-11)

    public static string TyrePositionLabel(TyrePosition position) => position switch
    {
        TyrePosition.FrontLeft => "Front left",
        TyrePosition.FrontRight => "Front right",
        TyrePosition.RearLeft => "Rear left",
        _ => "Rear right"
    };

    public static TyrePosition? ParseTyrePosition(string? value) => value?
        .Trim().ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal) switch
    {
        "frontleft" or "fl" or "front-left" => TyrePosition.FrontLeft,
        "frontright" or "fr" or "front-right" => TyrePosition.FrontRight,
        "rearleft" or "rl" or "rear-left" => TyrePosition.RearLeft,
        "rearright" or "rr" or "rear-right" => TyrePosition.RearRight,
        _ => null
    };

    public sealed record TyreSlowLeak(TyrePosition Position, double DropKilopascals, TimeSpan Span);

    /// <summary>
    /// One tyre losing pressure while the other three hold still. A cold snap or a refill moves
    /// all four, so the stable-others condition separates a leak from weather.
    /// </summary>
    public static TyreSlowLeak? SlowLeak(IEnumerable<TyrePressureReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var source = readings
            .Where(reading => double.IsFinite(reading.Kilopascals) && reading.Kilopascals > 0)
            .ToArray();
        if (source.Length < 6)
        {
            return null;
        }

        var latest = source.Max(reading => reading.Timestamp);
        var windowStart = latest.AddDays(-7);
        var recent = source.Where(reading => reading.Timestamp >= windowStart).ToArray();
        var series = recent.GroupBy(reading => reading.Position)
            .ToDictionary(group => group.Key, group => group.OrderBy(reading => reading.Timestamp).ToArray());
        foreach (var position in Enum.GetValues<TyrePosition>())
        {
            if (!series.TryGetValue(position, out var samples) || samples.Length < 6)
            {
                continue;
            }

            var span = samples[^1].Timestamp - samples[0].Timestamp;
            var drop = samples[0].Kilopascals - samples[^1].Kilopascals;
            if (span < TimeSpan.FromDays(2) || drop < 10)
            {
                continue;
            }

            var othersStable = Enum.GetValues<TyrePosition>()
                .Where(other => other != position)
                .All(other => series.TryGetValue(other, out var values)
                    && values.Length >= 2
                    && Math.Abs(values[^1].Kilopascals - values[0].Kilopascals) < 4);
            if (othersStable)
            {
                return new TyreSlowLeak(position, drop, span);
            }
        }

        return null;
    }

    /// <summary>
    /// One series per reported wheel, converted from stored kilopascals into the reader's unit.
    /// The chart never mixes units or plots a warning flag as a pressure.
    /// </summary>
    public static IReadOnlyList<(TyrePosition Position, IReadOnlyList<ObservationChartPoint> Points)> TyreSeries(
        IEnumerable<TyrePressureReading> readings, PressureUnit unit)
    {
        ArgumentNullException.ThrowIfNull(readings);
        return readings
            .Where(reading => double.IsFinite(reading.Kilopascals) && reading.Kilopascals > 0)
            .GroupBy(reading => reading.Position)
            .OrderBy(group => group.Key)
            .Select(group => (
                group.Key,
                (IReadOnlyList<ObservationChartPoint>)group
                    .OrderBy(reading => reading.Timestamp)
                    .Select(reading => new ObservationChartPoint(
                        reading.Timestamp,
                        TyrePositionLabel(reading.Position),
                        unit.FromKilopascals(reading.Kilopascals)))
                    .ToArray()))
            .ToArray();
    }

    // ---------------------------------------------------------------- consumption & range (LOG-13)

    /// <summary>L/100 km trend for combustion rows, mirroring the electric efficiency trend.</summary>
    public static IReadOnlyList<EfficiencyPoint> CombustionConsumptionTrend(IEnumerable<TelemetrySample> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var points = new List<EfficiencyPoint>();
        foreach (var record in records.OrderBy(record => record.Timestamp))
        {
            if (!string.Equals(record.AverageConsumptionUnit, "l", StringComparison.Ordinal)
                || record.AverageConsumption is not { } value
                || !double.IsFinite(value)
                || value < FuelMinLitersPer100Km
                || value > FuelMaxLitersPer100Km)
            {
                continue;
            }

            if (points.Count > 0)
            {
                var last = points[^1];
                if (Math.Abs(last.KwhPer100Km - value) <= 0.05
                    && record.Timestamp - last.Timestamp < TimeSpan.FromHours(6))
                {
                    continue;
                }
            }

            points.Add(new EfficiencyPoint(record.Id, record.Timestamp, value));
        }

        return points;
    }

    /// <summary>An eight-point moving average; the first point is repeated so the line starts at the data.</summary>
    public static IReadOnlyList<EfficiencyPoint> SmoothedConsumption(
        IReadOnlyList<EfficiencyPoint> points, int window = 8)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0 || window < 2)
        {
            return points;
        }

        var values = Statistics.MovingAverage(
            points.Select(point => point.KwhPer100Km).ToArray(), window);
        return points.Select((point, index) => new EfficiencyPoint(
            point.Id, point.Timestamp, values[index])).ToArray();
    }

    /// <summary>Estimated range on the recorded consumption, or null without both figures.</summary>
    public static double? RangeFromConsumption(double? usableKwh, double? consumptionKwhPer100Km) =>
        usableKwh is > 0 && consumptionKwhPer100Km is > 0
            ? usableKwh / consumptionKwhPer100Km * 100
            : null;

    /// <summary>Cost of 100 km from a recorded consumption and the active average rate.</summary>
    public static double? CostPer100KmFromSessions(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string fallbackCurrency,
        IEnumerable<DetectedTrip> trips)
    {
        var consumption = DrivingKwhPer100Km(trips);
        var priced = sessions
            .Select(session => (Cost: SessionCost(session, policy, fallbackPricePerKwh, fallbackCurrency),
                Energy: SessionEnergy(session).Kwh))
            .Where(item => item.Cost is not null && item.Energy > 0)
            .ToArray();
        if (consumption is not > 0 || priced.Length == 0)
        {
            return null;
        }

        var energy = priced.Sum(item => item.Energy);
        var spend = priced.Sum(item => item.Cost!.Value.Amount);
        return spend > 0 && energy > 0 ? spend / energy * consumption.Value : null;
    }
}

public enum AirQualityMetric
{
    AirQualityIndex,
    ParticulateMatter25,
    ParticulateMatter10,
    FilterRemainingPercent
}
