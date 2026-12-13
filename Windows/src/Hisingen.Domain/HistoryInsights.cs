using System.Globalization;
using Hisingen.Domain.Trips;

namespace Hisingen.Domain;

/// <summary>The history dashboard's period presets. All and Custom have no fixed day count.</summary>
public enum HistoryPeriod
{
    SevenDays,
    ThirtyDays,
    NinetyDays,
    OneYear,
    All,
    Custom
}

/// <summary>A half-open interval: the start instant is included, the end instant is not.</summary>
public readonly record struct HistoryRange(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < End;

    public TimeSpan Duration => End - Start;

    /// <summary>Identity derived only from the bounds, so the same range always has the same key.</summary>
    public string Key => FormattableString.Invariant($"{Start.UtcTicks}|{End.UtcTicks}");
}

public static class HistoryPeriodExtensions
{
    public static int? Days(this HistoryPeriod period) => period switch
    {
        HistoryPeriod.SevenDays => 7,
        HistoryPeriod.ThirtyDays => 30,
        HistoryPeriod.NinetyDays => 90,
        HistoryPeriod.OneYear => 365,
        _ => null
    };

    public static string Title(this HistoryPeriod period) => period switch
    {
        HistoryPeriod.SevenDays => "7 Days",
        HistoryPeriod.ThirtyDays => "30 Days",
        HistoryPeriod.NinetyDays => "90 Days",
        HistoryPeriod.OneYear => "1 Year",
        HistoryPeriod.All => "All",
        HistoryPeriod.Custom => "Custom…",
        _ => throw new ArgumentOutOfRangeException(nameof(period))
    };

    /// <summary>
    /// Resolves a preset to a half-open window. A custom range covers whole local days, in
    /// either order; All spans every stored reading.
    /// </summary>
    public static HistoryRange Range(
        this HistoryPeriod period,
        DateTimeOffset now,
        DateTimeOffset? customStart = null,
        DateTimeOffset? customEnd = null)
    {
        if (period == HistoryPeriod.All)
        {
            return new HistoryRange(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        }

        if (period == HistoryPeriod.Custom)
        {
            var first = customStart ?? now;
            var second = customEnd ?? now;
            var low = first <= second ? first : second;
            var high = first <= second ? second : first;
            var start = new DateTimeOffset(low.Year, low.Month, low.Day, 0, 0, 0, low.Offset);
            var end = new DateTimeOffset(high.Year, high.Month, high.Day, 0, 0, 0, high.Offset).AddDays(1);
            return new HistoryRange(start, end);
        }

        var days = period.Days()
            ?? throw new ArgumentOutOfRangeException(nameof(period), "The period has no fixed length.");
        return new HistoryRange(now.AddDays(-days), now);
    }

    /// <summary>Stable ledger key for a selected period at a given time.</summary>
    public static string Key(
        this HistoryPeriod period,
        DateTimeOffset now,
        DateTimeOffset? customStart = null,
        DateTimeOffset? customEnd = null)
    {
        if (period == HistoryPeriod.All)
        {
            return "all";
        }

        var range = period.Range(now, customStart, customEnd);
        var slug = period switch
        {
            HistoryPeriod.SevenDays => "7d",
            HistoryPeriod.ThirtyDays => "30d",
            HistoryPeriod.NinetyDays => "90d",
            HistoryPeriod.OneYear => "365d",
            HistoryPeriod.Custom => "custom",
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };
        return FormattableString.Invariant(
            $"{slug}|{range.Start.ToUnixTimeSeconds()}|{range.End.ToUnixTimeSeconds()}");
    }
}

/// <summary>How often a period report is produced.</summary>
public enum ReportCadence
{
    Weekly,
    Monthly
}

/// <summary>One reporting window. Half-open bounds keep a trip at midnight in one week only.</summary>
public readonly record struct ReportPeriod(ReportCadence Cadence, DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Duration => End - Start;

    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < End;

    public string Key =>
        FormattableString.Invariant($"{Cadence.ToString().ToLowerInvariant()}|{Start.ToUnixTimeSeconds()}");

    public string TitleText => TitleTextFor(null);

    /// <summary>The same title in the reader's calendar culture; null keeps the invariant form.</summary>
    public string TitleTextFor(CultureInfo? culture) => Cadence switch
    {
        ReportCadence.Weekly =>
            $"{ReportFormatting.ShortDate(Start, culture)} – {ReportFormatting.ShortDate(End.AddDays(-1), culture)}",
        ReportCadence.Monthly => Start.ToString("MMMM yyyy", culture ?? CultureInfo.InvariantCulture),
        _ => throw new ArgumentOutOfRangeException(nameof(Cadence))
    };
}

public static class ReportCadenceExtensions
{
    public static string Title(this ReportCadence cadence) => cadence switch
    {
        ReportCadence.Weekly => "Weekly",
        ReportCadence.Monthly => "Monthly",
        _ => throw new ArgumentOutOfRangeException(nameof(cadence))
    };

    /// <summary>
    /// The calendar window containing <paramref name="date"/>, in the caller's week convention.
    /// Boundaries are local midnights of <paramref name="zone"/> (the machine's zone when null), so
    /// a window that spans a daylight saving change is still one local day or week long.
    /// </summary>
    public static ReportPeriod PeriodContaining(
        this ReportCadence cadence,
        DateTimeOffset date,
        DayOfWeek firstDayOfWeek = DayOfWeek.Monday,
        TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var day = DateOnly.FromDateTime(HomeClock.ToHome(date, home).DateTime);

        if (cadence == ReportCadence.Monthly)
        {
            var first = new DateOnly(day.Year, day.Month, 1);
            return new ReportPeriod(cadence,
                HomeClock.AtWallClock(first, 0, 0, home),
                HomeClock.AtWallClock(first.AddMonths(1), 0, 0, home));
        }

        var weekStart = day;
        while (weekStart.DayOfWeek != firstDayOfWeek)
        {
            weekStart = weekStart.AddDays(-1);
        }

        return new ReportPeriod(cadence,
            HomeClock.AtWallClock(weekStart, 0, 0, home),
            HomeClock.AtWallClock(weekStart.AddDays(7), 0, 0, home));
    }

    /// <summary>The window that ended when the window containing <paramref name="date"/> began.</summary>
    public static ReportPeriod CompletedPeriodEndingAt(
        this ReportCadence cadence,
        DateTimeOffset date,
        DayOfWeek firstDayOfWeek = DayOfWeek.Monday,
        TimeZoneInfo? zone = null)
    {
        var current = cadence.PeriodContaining(date, firstDayOfWeek, zone);
        return cadence.PeriodContaining(current.Start.AddSeconds(-1), firstDayOfWeek, zone);
    }
}

/// <summary>The History dashboard's section filters.</summary>
public enum HistoryGroup
{
    All,
    Charging,
    Driving,
    EnergyAndFuel,
    Cabin,
    Activity,
    Status
}

public static class HistoryGroupExtensions
{
    public static string Title(this HistoryGroup group) => group switch
    {
        HistoryGroup.All => "All",
        HistoryGroup.Charging => "Charging",
        HistoryGroup.Driving => "Driving",
        HistoryGroup.EnergyAndFuel => "Energy & Fuel",
        HistoryGroup.Cabin => "Cabin",
        HistoryGroup.Activity => "Activity",
        HistoryGroup.Status => "Status",
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    /// <summary>The group that owns one stable section id, or null for an unknown id.</summary>
    public static HistoryGroup? ForSection(string sectionId) => sectionId switch
    {
        "charging-sessions" or "charging-curve" or "charging-history" or "monthly-charging" or
            "charge-locations" => HistoryGroup.Charging,
        "trips" or "driving-patterns" or "distance" or "monthly-mileage" or "odometer" =>
            HistoryGroup.Driving,
        "efficiency" or "consumption" or "fuel-economy" or "recent-fills" or "emissions" or
            "reports" => HistoryGroup.EnergyAndFuel,
        "air-cleaning" or "air-quality" or "cabin-climate" => HistoryGroup.Cabin,
        "activity" or "warnings" or "automations" => HistoryGroup.Activity,
        "battery-health" or "tyre-pressure" => HistoryGroup.Status,
        _ => null
    };

    public static bool Contains(this HistoryGroup group, string sectionId)
    {
        if (group == HistoryGroup.All || sectionId == "overview")
        {
            return true;
        }

        if (sectionId == "month")
        {
            return group is HistoryGroup.Charging or HistoryGroup.Driving;
        }

        return ForSection(sectionId) == group;
    }
}

public sealed record TelemetrySample(
    long Id,
    DateTimeOffset Timestamp,
    double? AverageConsumption = null,
    string? AverageConsumptionUnit = null,
    double? AmbientTemperatureCelsius = null);

public sealed record EfficiencyPoint(long Id, DateTimeOffset Timestamp, double KwhPer100Km);

public sealed record OdometerSample(long Id, DateTimeOffset Timestamp, double? OdometerKm = null);

public sealed record OdometerPoint(long Id, DateTimeOffset Timestamp, double OdometerKm);

public sealed record MonthlyMileage(DateTimeOffset Month, double DistanceKm);

public sealed record FuelFill(
    long Id,
    DateTimeOffset Date,
    double Liters,
    double PricePerLiter,
    double? OdometerKm = null,
    string? Station = null,
    string? Note = null);

public sealed record FuelEconomyPoint(
    long Id,
    DateTimeOffset Date,
    double LitersPer100Km,
    double PricePerLiter);

/// <summary>
/// One charge-level reading with its reported cable state. Null means the report did not say,
/// not that the car was unplugged.
/// </summary>
public sealed record BatteryLevelPoint(
    DateTimeOffset Timestamp,
    double Percent,
    bool? Plugged);

/// <summary>A history session with the provenance fields the dashboard needs to price it.</summary>
public sealed record HistoryChargingSession(
    string Id,
    DateTimeOffset StartedAt,
    string? LocationName = null,
    double EnergyKwh = 0,
    double? WallboxEnergyKwh = null,
    double? WallboxCost = null,
    bool HasWallbox = false,
    double? SpotCost = null,
    double? StoredCost = null,
    double? TariffPricePerKwh = null,
    string? CurrencySymbol = null,
    DateTimeOffset? EndedAt = null,
    bool EnergyKnown = true,
    string? Note = null,
    double? OverstayFee = null,
    bool IsActive = false,
    DateTimeOffset? LastObservedAt = null,
    ChargingSessionPlace Place = ChargingSessionPlace.Home,
    bool CostManuallyEdited = false,
    ChargingSessionLifecycleState LifecycleState = ChargingSessionLifecycleState.Completed,
    string? ChargerId = null,
    DateTimeOffset? WallboxEndedAt = null,
    double? SpotEstimatedCost = null,
    string? PricingBasis = null,
    bool SpotCostIsRate = false,
    double? EstimatedCost = null,
    double? TargetSocPercent = null,
    double? AveragePowerKw = null,
    double? PeakPowerKw = null,
    double? SampleCoverage = null,
    string? Confidence = null,
    double? Latitude = null,
    double? Longitude = null,
    double? NightTariffPricePerKwh = null,
    int? NightTariffStartHour = null,
    int? NightTariffEndHour = null,
    double? ChargerMaxPowerKw = null,
    string? ChargingType = null,
    double? StartSocPercent = null,
    double? EndSocPercent = null,
    string? CompletionReason = null,
    string? EnergySource = null,
    double? UsableCapacityKwh = null,
    int? SummaryVersion = null,
    bool? NightTariffEnabled = null)
{
    public bool HasKnownEnergy => EnergyKnown || WallboxEnergyKwh is > 0;
}

/// <summary>One place in one currency. Currencies are never added together.</summary>
public sealed record LocationCostRow(
    string Name,
    string Currency,
    int SessionCount,
    double EnergyKwh,
    double TotalCost)
{
    public string Id => $"{Name}\u001F{Currency}";

    public double? AverageCostPerKwh => EnergyKwh > 0 ? TotalCost / EnergyKwh : null;
}

/// <summary>Whether a figure came from a meter or was derived from vehicle telemetry.</summary>
public enum Attribution
{
    Measured,
    Estimated
}

public readonly record struct AttributedEnergy(double Kwh, Attribution Source)
{
    public string Label => Source == Attribution.Measured ? "Measured Energy" : "Estimated Energy";

    public bool IsEstimated => Source == Attribution.Estimated;
}

public readonly record struct AttributedCost(
    double Amount,
    string Currency,
    Attribution Source,
    string? Note = null)
{
    public string Label => Source == Attribution.Measured ? "Total Price" : "Estimated Cost";

    public bool IsEstimated => Source == Attribution.Estimated;
}

public sealed record EmissionsComparison(double ElectricKgCO2, double PetrolKgCO2)
{
    public double AvoidedKgCO2 => Math.Max(0, PetrolKgCO2 - ElectricKgCO2);
}

public enum MaintenanceKind
{
    Service,
    Repair,
    Inspection,
    Tyres,
    Other
}

public static class MaintenanceKindExtensions
{
    public static string Title(this MaintenanceKind kind) => kind switch
    {
        MaintenanceKind.Service => "Service",
        MaintenanceKind.Repair => "Repair",
        MaintenanceKind.Inspection => "Inspection",
        MaintenanceKind.Tyres => "Tyres",
        MaintenanceKind.Other => "Other",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public sealed record MaintenanceEntry(
    DateTimeOffset Date,
    MaintenanceKind Kind,
    string Title,
    int? OdometerKm = null,
    double? Cost = null,
    long? Id = null,
    string? Note = null);

public sealed record DepreciationFigure(
    double ValueAtStart,
    double ValueAtEnd,
    double YearsOwned)
{
    public double PeriodLoss => Math.Max(0, ValueAtStart - ValueAtEnd);
}

/// <summary>The reader's own ownership assumption, never a market estimate.</summary>
public readonly record struct DepreciationAssumption(
    double PurchasePrice,
    DateTimeOffset PurchaseDate,
    double AnnualDeclinePercent)
{
    public const double MaximumAnnualDeclinePercent = 50;

    public DepreciationAssumption Sanitized => new(
        double.IsFinite(PurchasePrice) ? Math.Max(0, PurchasePrice) : 0,
        PurchaseDate,
        double.IsFinite(AnnualDeclinePercent)
            ? Math.Clamp(AnnualDeclinePercent, 0, MaximumAnnualDeclinePercent)
            : 0);

    public bool IsUsable
    {
        get
        {
            var clean = Sanitized;
            return clean.PurchasePrice > 0 && clean.AnnualDeclinePercent > 0;
        }
    }
}

public static class Depreciation
{
    private const double SecondsPerYear = 365.25 * 24 * 3_600;

    public static double? Value(DepreciationAssumption assumption, DateTimeOffset at)
    {
        var clean = assumption.Sanitized;
        if (!(clean.PurchasePrice > 0))
        {
            return null;
        }

        if (!(clean.AnnualDeclinePercent > 0))
        {
            return clean.PurchasePrice;
        }

        var years = Math.Max(0, (at - clean.PurchaseDate).TotalSeconds) / SecondsPerYear;
        return Math.Max(0, clean.PurchasePrice * Math.Pow(1 - clean.AnnualDeclinePercent / 100, years));
    }

    public static DepreciationFigure? Figure(
        DepreciationAssumption assumption,
        ReportPeriod period)
    {
        var clean = assumption.Sanitized;
        if (!clean.IsUsable ||
            Value(clean, period.Start) is not { } start ||
            Value(clean, period.End) is not { } end)
        {
            return null;
        }

        var years = Math.Max(0, (period.End - clean.PurchaseDate).TotalSeconds) / SecondsPerYear;
        return new DepreciationFigure(start, end, years);
    }

    public static string BasisText(DepreciationAssumption assumption, string currencySymbol)
    {
        var clean = assumption.Sanitized;
        if (!clean.IsUsable)
        {
            return string.Empty;
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "Assumes {0:F0}% a year from {1:F0} {2} paid on {3}. Hisingen does not estimate a market value.",
            clean.AnnualDeclinePercent,
            clean.PurchasePrice,
            currencySymbol,
            ReportFormatting.ShortDate(clean.PurchaseDate));
    }
}

/// <summary>
/// Pure history analytics. Thresholds and units live here; the numeric fits and cost resolution
/// come from <see cref="Statistics"/>, <see cref="EnergyPricing"/> and <see cref="TripCost"/>.
/// </summary>
public static partial class HistoryInsights
{
    public const double PetrolCarGramsCO2PerKm = 170.0;
    public const double MaxPlausiblePowerKw = 500.0;
    public const double FuelMinLitersPer100Km = 1.0;
    public const double FuelMaxLitersPer100Km = 30.0;

    public static readonly TimeSpan ChargingCurveGapThreshold = TimeSpan.FromSeconds(900);
    public static readonly TimeSpan DefaultChartGapThreshold = TimeSpan.FromDays(3);

    public static double MinEfficiencyKwhPer100Km => TripCost.MinPlausibleConsumptionKwhPer100Km;

    public static double MaxEfficiencyKwhPer100Km => TripCost.MaxPlausibleConsumptionKwhPer100Km;

    public static (double Lower, double Upper) EfficiencyBounds =>
        (MinEfficiencyKwhPer100Km, MaxEfficiencyKwhPer100Km);

    public static (double Lower, double Upper) FuelConsumptionBounds =>
        (FuelMinLitersPer100Km, FuelMaxLitersPer100Km);

    /// <summary>
    /// Splits an ordered series at gaps longer than <paramref name="maxGap"/>, so a chart does not
    /// draw one line across a stretch with no observations.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<T>> Segments<T>(
        IReadOnlyList<T> points,
        TimeSpan maxGap,
        Func<T, DateTimeOffset> timestamp)
    {
        if (points.Count == 0)
        {
            return [];
        }

        var runs = new List<List<T>> { new List<T> { points[0] } };
        for (var index = 1; index < points.Count; index++)
        {
            if (timestamp(points[index]) - timestamp(runs[^1][^1]) > maxGap)
            {
                runs.Add(new List<T> { points[index] });
            }
            else
            {
                runs[^1].Add(points[index]);
            }
        }

        return runs.Select(run => (IReadOnlyList<T>)run.ToArray()).ToArray();
    }

    /// <summary>Long-term electric consumption, oldest first, with plateaus and bad units removed.</summary>
    public static IReadOnlyList<EfficiencyPoint> EfficiencyTrend(IEnumerable<TelemetrySample> records)
    {
        var points = new List<EfficiencyPoint>();
        foreach (var record in records.OrderBy(record => record.Timestamp))
        {
            if (string.Equals(record.AverageConsumptionUnit, "l", StringComparison.Ordinal) ||
                record.AverageConsumption is not { } value ||
                !double.IsFinite(value) ||
                value < MinEfficiencyKwhPer100Km || value > MaxEfficiencyKwhPer100Km)
            {
                continue;
            }

            if (points.Count > 0)
            {
                var last = points[^1];
                if (Math.Abs(last.KwhPer100Km - value) <= 0.05 &&
                    record.Timestamp - last.Timestamp < TimeSpan.FromHours(6))
                {
                    continue;
                }
            }

            points.Add(new EfficiencyPoint(record.Id, record.Timestamp, value));
        }

        return points;
    }

    public static double? EfficiencyTrendSlopePerDay(IReadOnlyList<EfficiencyPoint> points)
    {
        if (points.Count < 5)
        {
            return null;
        }

        var first = points[0].Timestamp;
        var fit = points.Select(point => (
            X: (point.Timestamp - first).TotalDays,
            Y: point.KwhPer100Km)).ToArray();
        return Statistics.LinearRegression(fit)?.Slope;
    }

    /// <summary>Odometer growth, oldest first, without resets or provider glitches.</summary>
    public static IReadOnlyList<OdometerPoint> OdometerTrend(IEnumerable<OdometerSample> samples)
    {
        var points = new List<OdometerPoint>();
        foreach (var sample in samples.OrderBy(sample => sample.Timestamp))
        {
            if (sample.OdometerKm is not { } value || !(value > 0) || !double.IsFinite(value))
            {
                continue;
            }

            if (points.Count > 0)
            {
                var previous = points[^1].OdometerKm;
                if (value < previous * 0.5 || Math.Abs(value - previous) > 1_000_000)
                {
                    continue;
                }
            }

            points.Add(new OdometerPoint(sample.Id, sample.Timestamp, value));
        }

        return points;
    }

    public static double? DistanceCovered(IReadOnlyList<OdometerPoint> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var delta = points[^1].OdometerKm - points[0].OdometerKm;
        return delta >= 0 ? delta : null;
    }

    public static double? AverageKmPerDay(IReadOnlyList<OdometerPoint> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var days = (points[^1].Timestamp - points[0].Timestamp).TotalDays;
        return days >= 1 ? DistanceCovered(points) / days : null;
    }

    /// <summary>
    /// Positive odometer deltas attributed to the home-zone month of the later reading. Each month
    /// is keyed by its local midnight on the first day.
    /// </summary>
    public static IReadOnlyList<MonthlyMileage> MonthlyMileage(
        IEnumerable<OdometerPoint> points,
        TimeZoneInfo? zone = null)
    {
        var home = HomeClock.Resolve(zone);
        var ordered = points.OrderBy(point => point.Timestamp).ToArray();
        if (ordered.Length < 2)
        {
            return [];
        }

        var totals = new Dictionary<DateTimeOffset, double>();
        for (var index = 1; index < ordered.Length; index++)
        {
            var delta = ordered[index].OdometerKm - ordered[index - 1].OdometerKm;
            if (!(delta > 0))
            {
                continue;
            }

            var stamp = HomeClock.ToHome(ordered[index].Timestamp, home).DateTime;
            var month = HomeClock.AtWallClock(new DateOnly(stamp.Year, stamp.Month, 1), 0, 0, home);
            totals[month] = totals.GetValueOrDefault(month) + delta;
        }

        return totals.OrderBy(entry => entry.Key)
            .Select(entry => new MonthlyMileage(entry.Key, entry.Value))
            .ToArray();
    }

    /// <summary>Tank-to-tank consumption, oldest first, for fills supplied newest first.</summary>
    public static IReadOnlyList<FuelEconomyPoint> FuelEconomyBetweenFills(IEnumerable<FuelFill> entries)
    {
        var chronological = entries.OrderBy(entry => entry.Date).ToArray();
        var points = new List<FuelEconomyPoint>();
        for (var index = 1; index < chronological.Length; index++)
        {
            var previous = chronological[index - 1];
            var current = chronological[index];
            if (previous.OdometerKm is not { } startOdo || current.OdometerKm is not { } endOdo ||
                !(endOdo > startOdo) || !(current.Liters > 0) || !double.IsFinite(current.Liters))
            {
                continue;
            }

            var litersPer100Km = current.Liters / (endOdo - startOdo) * 100;
            if (litersPer100Km < FuelMinLitersPer100Km || litersPer100Km > FuelMaxLitersPer100Km)
            {
                continue;
            }

            points.Add(new FuelEconomyPoint(
                current.Id, current.Date, litersPer100Km, current.PricePerLiter));
        }

        return points;
    }

    public static EmissionsComparison? EmissionsComparison(
        double electricKm,
        double consumptionKwhPer100Km,
        double gridGramsCO2PerKwh,
        double petrolGramsCO2PerKm = PetrolCarGramsCO2PerKm)
    {
        if (!(electricKm > 0) || !(consumptionKwhPer100Km > 0) ||
            !double.IsFinite(electricKm) || !double.IsFinite(consumptionKwhPer100Km) ||
            gridGramsCO2PerKwh < 0 || !double.IsFinite(gridGramsCO2PerKwh))
        {
            return null;
        }

        var energyKwh = electricKm / 100 * consumptionKwhPer100Km;
        return new EmissionsComparison(
            energyKwh * gridGramsCO2PerKwh / 1_000,
            electricKm * Math.Max(0, petrolGramsCO2PerKm) / 1_000);
    }

    /// <summary>Charger-measured energy outranks the battery-side estimate.</summary>
    public static AttributedEnergy SessionEnergy(HistoryChargingSession session)
    {
        if (session.WallboxEnergyKwh is { } measured && measured > 0)
        {
            return new AttributedEnergy(measured, Attribution.Measured);
        }

        return new AttributedEnergy(session.EnergyKwh, Attribution.Estimated);
    }

    /// <summary>
    /// Time-weighted market price over a period, or null when no slot covers any of it. Missing
    /// slots stay missing: they are never filled with a zero or an adjacent price.
    /// </summary>
    public static double? AverageSpotPrice(
        IEnumerable<PlannerPriceSlot> slots, DateTimeOffset start, DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var covered = 0d;
        var cost = 0d;
        foreach (var slot in slots)
        {
            var from = slot.Start > start ? slot.Start : start;
            var until = slot.End < end ? slot.End : end;
            var seconds = (until - from).TotalSeconds;
            if (seconds <= 0 || !double.IsFinite(slot.SekPerKwh))
            {
                continue;
            }

            covered += seconds;
            cost += seconds * slot.SekPerKwh;
        }

        return covered > 0 ? cost / covered : null;
    }

    /// <summary>
    /// The price one report trip uses. A market average is retailed once unless the series is
    /// already all-in (Tibber or a non-SEK market); with no market average the reader's fixed
    /// fallback applies, and with neither the trip stays unpriced.
    /// </summary>
    public static double? ReportTripPrice(
        double? marketAverage, bool allIn, ElectricityRatePolicy policy, double fallbackPricePerKwh)
    {
        if (marketAverage is { } spot && double.IsFinite(spot))
        {
            return allIn ? spot : policy.RetailPrice(spot);
        }

        return fallbackPricePerKwh > 0 && double.IsFinite(fallbackPricePerKwh)
            ? fallbackPricePerKwh
            : null;
    }

    /// <summary>One command's receipt tally.</summary>
    public readonly record struct CommandAuditCommand(string Name, int Total, int Succeeded);

    /// <summary>
    /// The command-audit figures shared by the Log panel and the report. A terminal receipt is a
    /// success when its outcome is Confirmed, Completed or success; everything else is a failure.
    /// </summary>
    public sealed record CommandAuditSummary(
        int Total,
        int Succeeded,
        int Failed,
        string? MostUsed,
        int MostUsedCount,
        double? AverageLatencyMs,
        IReadOnlyList<CommandAuditCommand> Commands)
    {
        public double? SuccessRate => Total > 0 ? (double)Succeeded / Total : null;
    }

    public static CommandAuditSummary SummarizeCommandAudit(
        IEnumerable<(string Command, string Outcome, double? LatencyMs)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var audit = rows.Select(row => (
            Command: row.Command.Trim(),
            Succeeded: row.Outcome is "Confirmed" or "Completed"
                || row.Outcome.Equals("acknowledged", StringComparison.OrdinalIgnoreCase)
                || row.Outcome.Equals("success", StringComparison.OrdinalIgnoreCase),
            row.LatencyMs)).ToArray();
        var latencies = audit
            .Where(row => row.LatencyMs is { } value && double.IsFinite(value) && value >= 0)
            .Select(row => row.LatencyMs!.Value)
            .ToArray();
        var commands = audit
            .GroupBy(row => row.Command, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new CommandAuditCommand(
                group.Key, group.Count(), group.Count(row => row.Succeeded)))
            .ToArray();
        return new CommandAuditSummary(
            audit.Length,
            audit.Count(row => row.Succeeded),
            audit.Count(row => !row.Succeeded),
            commands.FirstOrDefault().Name,
            commands.FirstOrDefault().Total,
            latencies.Length > 0 ? latencies.Average() : null,
            commands);
    }

    /// <summary>
    /// The session cost a card can show: metered when the charger reported a total, estimated
    /// otherwise. Every amount is resolved through the shared rate policy.
    /// </summary>
    public static AttributedCost? SessionCost(
        HistoryChargingSession session,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string defaultCurrency)
    {
        if (!session.HasKnownEnergy && session.WallboxCost is null)
        {
            return null;
        }

        var sessionCurrency = CurrencyCode.Normalize(session.CurrencySymbol, defaultCurrency);
        var attributedEnergy = SessionEnergy(session).Kwh;
        // A reader-entered cost and tariff outrank both the charger's total and every automatic
        // spot figure; that is the point of correcting a session by hand.
        if (session.CostManuallyEdited
            && (session.StoredCost ?? session.TariffPricePerKwh * attributedEnergy) is { } manual
            && double.IsFinite(manual))
        {
            return new AttributedCost(manual, sessionCurrency, Attribution.Measured, "Entered by hand");
        }

        if (session.WallboxCost is { } measured)
        {
            return new AttributedCost(measured, sessionCurrency, Attribution.Measured);
        }

        var resolved = EnergyPricing.ResolveCost(
            policy,
            session.WallboxCost,
            session.HasWallbox,
            session.SpotCostIsRate && session.SpotCost is { } rate
                ? rate * attributedEnergy
                : session.SpotCost,
            attributedEnergy,
            session.StoredCost,
            session.TariffPricePerKwh,
            fallbackPricePerKwh,
            session.Place,
            session.CostManuallyEdited,
            session.SpotEstimatedCost,
            session.PricingBasis,
            session.EstimatedCost);
        var note = resolved.UsedFallback
            ? "Priced with your fixed rate; no charger or session price was available."
            : null;
        // The fixed fallback is priced in the reader's configured currency; a foreign label on a
        // session that had no price of its own must not relabel that amount.
        var currency = resolved.UsedFallback
            ? CurrencyCode.Normalize(null, defaultCurrency)
            : sessionCurrency;
        return new AttributedCost(resolved.Amount, currency, Attribution.Estimated, note);
    }

    /// <summary>
    /// State of health from a reported usable capacity and the reference pack size. The display
    /// value is capped at 100 %; a pack that reports more than its reference has no degradation
    /// to show, and the raw capacity stays visible beside it.
    /// </summary>
    public static double? StateOfHealthPercent(double? usableCapacityKwh, double? referenceCapacityKwh)
    {
        if (usableCapacityKwh is not { } usable || referenceCapacityKwh is not { } reference
            || !(usable > 0) || !(reference > 0)
            || !double.IsFinite(usable) || !double.IsFinite(reference))
        {
            return null;
        }

        return RoundToTenths(Math.Min(100, usable / reference * 100));
    }

    /// <summary>The degradation the capped state of health leaves: 100 % minus SoH.</summary>
    public static double? DegradationPercent(double? stateOfHealthPercent) =>
        stateOfHealthPercent is { } soh && double.IsFinite(soh)
            ? RoundToTenths(Math.Max(0, 100 - Math.Min(100, soh)))
            : null;

    /// <summary>
    /// Slope of stored state-of-health milestones against distance, in percentage points per
    /// 10,000 km. Theil-Sen ignores one noisy milestone; a straight fit is the fallback when every
    /// milestone shares the same odometer and no pair has a slope.
    /// </summary>
    public static double? BatteryHealthTrendSlope(IReadOnlyList<BatteryHealthRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        return BatteryHealthTrendSlope(records
            .Select(record => (record.OdometerKm, record.StateOfHealthPct))
            .ToArray());
    }

    public static double? BatteryHealthTrendSlope(
        IReadOnlyList<(double OdometerKm, double StateOfHealthPct)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var scaled = ScaledBatteryHealthPoints(points);
        if (scaled.Length < 2)
        {
            return null;
        }

        // A dense imported ledger can hold a reading per refresh. Theil-Sen is quadratic,
        // so fit the same evenly spaced sample the log charts use, for every caller.
        var fitPoints = EvenlyThinnedBatteryHealthPoints(scaled, MaxBatteryHealthTrendPoints);
        return Statistics.TheilSenSlope(fitPoints)
            ?? Statistics.LinearRegression(fitPoints)?.Slope;
    }

    /// <summary>
    /// State of health at a future odometer reading from the same straight fit the slope uses.
    /// A projection outside 0…100 % is not a physical reading, so it stays unavailable.
    /// </summary>
    public static double? ProjectedStateOfHealth(
        IReadOnlyList<BatteryHealthRecord> records, double targetOdometerKm)
    {
        ArgumentNullException.ThrowIfNull(records);
        return ProjectedStateOfHealth(
            records.Select(record => (record.OdometerKm, record.StateOfHealthPct)).ToArray(),
            targetOdometerKm);
    }

    public static double? ProjectedStateOfHealth(
        IReadOnlyList<(double OdometerKm, double StateOfHealthPct)> points,
        double targetOdometerKm)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (!double.IsFinite(targetOdometerKm))
        {
            return null;
        }

        var scaled = ScaledBatteryHealthPoints(points);
        if (scaled.Length < 2 ||
            Statistics.LinearRegression(scaled) is not { } fit)
        {
            return null;
        }

        var projected = fit.ValueAt(targetOdometerKm / 10_000);
        return double.IsFinite(projected) && projected is >= 0 and <= 100
            ? projected
            : null;
    }

    private static (double X, double Y)[] ScaledBatteryHealthPoints(
        IReadOnlyList<(double OdometerKm, double StateOfHealthPct)> points) =>
        points
            .Where(point => double.IsFinite(point.OdometerKm)
                && double.IsFinite(point.StateOfHealthPct))
            .Select(point => (X: point.OdometerKm / 10_000, Y: point.StateOfHealthPct))
            .ToArray();

    private const int MaxBatteryHealthTrendPoints = 400;

    /// <summary>At most <paramref name="limit"/> evenly spaced points, keeping the first and last.</summary>
    private static (double X, double Y)[] EvenlyThinnedBatteryHealthPoints(
        (double X, double Y)[] points, int limit)
    {
        if (points.Length <= limit || limit < 2)
        {
            return points;
        }

        var stride = (double)(points.Length - 1) / (limit - 1);
        var thinned = new (double X, double Y)[limit];
        for (var index = 0; index < limit; index++)
        {
            var sourceIndex = (int)Math.Round(index * stride);
            thinned[index] = points[Math.Min(sourceIndex, points.Length - 1)];
        }

        return thinned;
    }

    /// <summary>Charge lost on one home-zone day while the car stood unplugged.</summary>
    public readonly record struct ParkedDrainDay(
        DateTimeOffset Day, double PercentLost, double Hours);

    /// <summary>
    /// Observed parked drain. It is a floor: only stretches between two unplugged readings,
    /// without an overlapping trip and without an impossible parked rate, contribute.
    /// </summary>
    public sealed record ParkedDrainResult(
        IReadOnlyList<ParkedDrainDay> Days,
        double? PercentPerDay,
        double ObservedHours);

    public static ParkedDrainResult ParkedDrain(
        IEnumerable<BatteryLevelPoint> levels,
        IEnumerable<DetectedTrip>? trips = null,
        TimeSpan? maxGap = null,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(levels);
        var home = HomeClock.Resolve(zone);
        var gap = maxGap ?? TimeSpan.FromHours(12);
        var ordered = levels
            .Where(level => level.Percent is >= 0 and <= 100
                && double.IsFinite(level.Percent))
            .OrderBy(level => level.Timestamp)
            .ToArray();
        var detected = trips?.ToArray() ?? [];
        // Sweep trips in start order alongside the chronological levels. Levels ascend, so the
        // set of trips with StartedAt < later only grows: maintaining the furthest EndedAt in
        // that prefix answers the old Any(...) overlap test in O(1) instead of O(trips) per
        // level pair (O(levels * trips) overall).
        Array.Sort(detected, (left, right) => left.StartedAt.CompareTo(right.StartedAt));
        var tripCursor = 0;
        var furthestTripEnd = DateTimeOffset.MinValue;
        var byDay = new Dictionary<DateOnly, (double Lost, double Hours)>();
        for (var index = 1; index < ordered.Length; index++)
        {
            var earlier = ordered[index - 1];
            var later = ordered[index];
            while (tripCursor < detected.Length && detected[tripCursor].StartedAt < later.Timestamp)
            {
                if (detected[tripCursor].EndedAt > furthestTripEnd)
                {
                    furthestTripEnd = detected[tripCursor].EndedAt;
                }

                tripCursor++;
            }

            // Only two reports that both prove the cable was out count. A missing cable state
            // must not be treated as parked, and a plugged report must not either.
            if (earlier.Plugged != false || later.Plugged != false)
            {
                continue;
            }

            var seconds = (later.Timestamp - earlier.Timestamp).TotalSeconds;
            if (seconds < 60 || seconds > gap.TotalSeconds || later.Percent > earlier.Percent)
            {
                continue;
            }

            if (furthestTripEnd > earlier.Timestamp)
            {
                continue;
            }

            var hours = seconds / 3_600;
            var lost = earlier.Percent - later.Percent;
            // A parked car cannot lose 25 points a day; that is an unrecorded drive.
            if (lost / hours * 24 > 25)
            {
                continue;
            }

            var local = HomeClock.ToHome(earlier.Timestamp, home).DateTime;
            var day = new DateOnly(local.Year, local.Month, local.Day);
            byDay.TryGetValue(day, out var existing);
            byDay[day] = (existing.Lost + lost, existing.Hours + hours);
        }

        var days = byDay
            .OrderBy(entry => entry.Key)
            .Select(entry => new ParkedDrainDay(
                HomeClock.AtWallClock(entry.Key, 0, 0, home),
                entry.Value.Lost,
                entry.Value.Hours))
            .ToArray();
        var observedHours = days.Sum(day => day.Hours);
        return new ParkedDrainResult(
            days,
            observedHours >= 6
                ? days.Sum(day => day.PercentLost) / observedHours * 24
                : null,
            observedHours);
    }

    /// <summary>
    /// A session's average cost per kWh for the price filter and the comparison figure. A
    /// measured charger total wins, then the session's own price; a zero-cost fallback with no
    /// configured rate is not a price.
    /// </summary>
    public static double? SessionPricePerKwh(
        HistoryChargingSession session,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string defaultCurrency)
    {
        var energy = SessionEnergy(session).Kwh;
        if (!(energy > 0))
        {
            return null;
        }

        var cost = SessionCost(session, policy, fallbackPricePerKwh, defaultCurrency);
        return cost is { } priced && (priced.Source == Attribution.Measured || priced.Amount > 0)
            ? priced.Amount / energy
            : null;
    }

    /// <summary>Which side of the period's average session price to keep.</summary>
    public enum SessionPriceSelection
    {
        All,
        AtOrBelowAverage,
        AboveAverage
    }

    /// <summary>
    /// The price filter compares a session's own average against the average of the priced
    /// sessions in the same set. Unpriced sessions cannot match a price filter, and a set with
    /// no priced session yields an empty result rather than every row at a made-up zero average.
    /// </summary>
    public static IReadOnlyList<HistoryChargingSession> FilterSessionsByPrice(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string defaultCurrency,
        SessionPriceSelection selection)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var source = sessions.ToArray();
        if (selection == SessionPriceSelection.All)
        {
            return source;
        }

        var priced = source
            .Select(session => (Session: session,
                Currency: CurrencyCode.Normalize(session.CurrencySymbol, defaultCurrency),
                Price: SessionPricePerKwh(session, policy, fallbackPricePerKwh, defaultCurrency)))
            .Where(entry => entry.Price is not null)
            .ToArray();
        if (priced.Length == 0)
        {
            return [];
        }

        // Prices are compared only inside one currency. Averaging SEK and EUR as raw numbers
        // would call a cheap euro session expensive just because its figure is larger.
        var averages = priced
            .GroupBy(entry => entry.Currency, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.Average(entry => entry.Price!.Value), StringComparer.Ordinal);
        return priced
            .Where(entry => selection == SessionPriceSelection.AtOrBelowAverage
                ? entry.Price <= averages[entry.Currency]
                : entry.Price > averages[entry.Currency])
            .Select(entry => entry.Session)
            .ToArray();
    }

    /// <summary>
    /// Driving consumption for a set of trips: the car's reported energy per 100 km, weighted by
    /// distance. Charging energy is wall-side and is not a substitute for this figure.
    /// </summary>
    public static double? DrivingKwhPer100Km(IEnumerable<DetectedTrip> trips)
    {
        ArgumentNullException.ThrowIfNull(trips);
        var distance = 0d;
        var energy = 0d;
        foreach (var trip in trips)
        {
            if (TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption) is not { } tripEnergy)
            {
                continue;
            }

            distance += trip.DistanceKm;
            energy += tripEnergy;
        }

        return distance > 0 && energy > 0 ? energy / distance * 100 : null;
    }

    private static double RoundToTenths(double value) =>
        Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;

    /// <summary>A trip's energy and cost are estimates by construction, never metered totals.</summary>
    public static AttributedCost? TripCostFigure(
        double distanceKm,
        double? consumptionKwhPer100Km,
        double? pricePerKwh,
        string currency)
    {
        var energy = TripCost.EnergyKwh(distanceKm, consumptionKwhPer100Km);
        return TripCost.Cost(energy, pricePerKwh) is { } cost
            ? new AttributedCost(
                cost,
                currency,
                Attribution.Estimated,
                "Energy is the car's reported consumption priced with your rate settings.")
            : null;
    }

    /// <summary>Per place and currency, most-used first, then by name and currency.</summary>
    public static IReadOnlyList<LocationCostRow> LocationCostRows(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string fallbackCurrency,
        string unknownLabel)
    {
        var byKey = new Dictionary<string, (string Name, string Currency, int Count, double Energy, double Cost)>();
        foreach (var session in sessions)
        {
            if (!session.HasKnownEnergy)
            {
                continue;
            }

            var name = string.IsNullOrWhiteSpace(session.LocationName)
                ? unknownLabel
                : session.LocationName!.Trim();
            var currency = CurrencyCode.Normalize(session.CurrencySymbol, fallbackCurrency);
            var attributedEnergy = SessionEnergy(session).Kwh;
            var resolved = EnergyPricing.ResolveCost(
                policy,
                session.WallboxCost,
                session.HasWallbox,
                session.SpotCostIsRate && session.SpotCost is { } rate
                    ? rate * attributedEnergy
                    : session.SpotCost,
                attributedEnergy,
                session.StoredCost,
                session.TariffPricePerKwh,
                fallbackPricePerKwh,
                session.Place,
                session.CostManuallyEdited,
                session.SpotEstimatedCost,
                session.PricingBasis,
                session.EstimatedCost);
            if (resolved.UsedFallback)
            {
                currency = CurrencyCode.Normalize(null, fallbackCurrency);
            }

            var key = $"{name}\u001F{currency}";
            byKey.TryGetValue(key, out var entry);
            entry.Name = name;
            entry.Currency = currency;
            entry.Count++;
            entry.Energy += attributedEnergy;
            entry.Cost += resolved.Amount;
            byKey[key] = entry;
        }

        return byKey.Values
            .Select(entry => new LocationCostRow(entry.Name, entry.Currency, entry.Count, entry.Energy, entry.Cost))
            .OrderByDescending(row => row.SessionCount)
            .ThenBy(row => row.Name, StringComparer.Ordinal)
            .ThenBy(row => row.Currency, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// The home-versus-public split the trends card shows. It is the one caller of
    /// <see cref="ChargingCostSplit.Resolve"/> and reports null when the set mixes currencies.
    /// </summary>
    public static ChargingCostSplit? HomePublicCostSplit(
        IEnumerable<HistoryChargingSession> sessions,
        ElectricityRatePolicy policy,
        double fallbackPricePerKwh,
        string defaultCurrency)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        return ChargingCostSplit.Resolve(
            sessions.Select(session => new PricedChargingSession(
                session.Id,
                session.Place,
                SessionEnergy(session).Kwh,
                session.WallboxCost,
                session.HasWallbox,
                session.SpotCostIsRate && session.SpotCost is { } rate
                    ? rate * SessionEnergy(session).Kwh
                    : session.SpotCost,
                session.StoredCost,
                session.TariffPricePerKwh,
                session.CurrencySymbol,
                session.CostManuallyEdited,
                session.SpotEstimatedCost,
                session.EstimatedCost)),
            policy,
            fallbackPricePerKwh,
            defaultCurrency);
    }
}

public enum DistanceUnit
{
    Kilometers,
    Miles
}

public static class DistanceUnitExtensions
{
    private const double KilometersPerMile = 1.609344;

    public static string Suffix(this DistanceUnit unit) => unit switch
    {
        DistanceUnit.Kilometers => "km",
        DistanceUnit.Miles => "mi",
        _ => throw new ArgumentOutOfRangeException(nameof(unit))
    };

    public static double ConvertedKm(this DistanceUnit unit, double km) =>
        unit == DistanceUnit.Miles ? km / KilometersPerMile : km;
}

internal static class ReportFormatting
{
    public static string Number(double value, int decimals, bool grouped = false, CultureInfo? culture = null) =>
        value.ToString(grouped ? "N" + decimals.ToString(CultureInfo.InvariantCulture)
            : "F" + decimals.ToString(CultureInfo.InvariantCulture),
            culture ?? CultureInfo.InvariantCulture);

    public static string Distance(
        double km, DistanceUnit unit, int decimals, bool grouped = false, CultureInfo? culture = null) =>
        $"{Number(unit.ConvertedKm(km), decimals, grouped, culture)} {unit.Suffix()}";

    public static string Energy(
        double kwh, EnergyUnitKind unit = EnergyUnitKind.KilowattHours, CultureInfo? culture = null) =>
        $"{Number(unit.ToDisplay(kwh), 1, culture: culture)} {unit.Suffix()}";

    public static string Currency(
        double amount, string symbol, int decimals = 2, CultureInfo? culture = null) =>
        $"{Number(amount, decimals, culture: culture)} {symbol}";

    public static string ShortDate(DateTimeOffset value, CultureInfo? culture = null) =>
        value.ToString(culture is null ? "MMM d yyyy" : "d", culture ?? CultureInfo.InvariantCulture);

    /// <summary>Stable UTC ISO-8601 stamp for report exports and file names.</summary>
    public static string Iso(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
}

public sealed record PeriodReportTrip(
    DateTimeOffset EndedAt,
    double DistanceKm,
    double? EnergyKwh = null,
    double? Cost = null,
    bool PriceUsedFallback = false,
    string? Currency = null);

public sealed record PeriodReportCharge(
    DateTimeOffset StartedAt,
    double EnergyKwh,
    double? Cost = null,
    string? Currency = null);

/// <summary>The same inputs feed the History card and a scheduled report.</summary>
public sealed record PeriodReportInput(
    string VehicleName,
    string Vin,
    ReportPeriod Period,
    IReadOnlyList<PeriodReportTrip> Trips,
    IReadOnlyList<PeriodReportCharge> Charges,
    IReadOnlyList<MaintenanceEntry> Maintenance,
    int? OdometerStartKm,
    int? OdometerEndKm,
    DepreciationFigure? Depreciation,
    string? DepreciationBasis,
    string CurrencySymbol,
    DistanceUnit DistanceUnit,
    DateTimeOffset GeneratedAt,
    bool Redacted,
    CultureInfo? Culture = null,
    EnergyUnitKind EnergyUnit = EnergyUnitKind.KilowattHours)
{
    public double DistanceKm => Trips.Sum(trip => trip.DistanceKm);

    public double TripEnergyKwh => Trips.Sum(trip => trip.EnergyKwh ?? 0);

    public double TripCost => Trips.Sum(trip => trip.Cost ?? 0);

    public int TripCostCoverage => Trips.Count(trip => trip.Cost is not null);

    public double ChargingEnergyKwh => Charges.Sum(charge => charge.EnergyKwh);

    public double ChargingCost => Charges.Sum(charge => charge.Cost ?? 0);

    public int ChargingCostCoverage => Charges.Count(charge => charge.Cost is not null);

    public double MaintenanceCost => Maintenance.Sum(entry => entry.Cost ?? 0);

    public int? OdometerKm =>
        OdometerStartKm is { } start && OdometerEndKm is { } end && end >= start ? end - start : null;

    public bool IsEmpty => Trips.Count == 0 && Charges.Count == 0 && Maintenance.Count == 0;
}

/// <summary>
/// The prose labels a period report prints. The English defaults keep the domain tests and the
/// technical CSV stable; the Log page supplies the reader's language.
/// </summary>
public sealed class PeriodReportLabels
{
    public static PeriodReportLabels English { get; } = new();

    public string PeriodReport { get; init; } = "Period Report";
    public string Vehicle { get; init; } = "Vehicle";
    public string Vin { get; init; } = "VIN";
    public string Period { get; init; } = "Period";
    public string Generated { get; init; } = "Generated";
    public string Totals { get; init; } = "Totals";
    public string Distance { get; init; } = "Distance";
    public string OdometerCovered { get; init; } = "Odometer Covered";
    public string EnergyUsed { get; init; } = "Energy Used";
    public string Trips { get; init; } = "Trips";
    public string Charges { get; init; } = "Charges";
    public string EstimatedTripCost { get; init; } = "Estimated Trip Cost";
    public string ChargingCost { get; init; } = "Charging Cost";
    public string Maintenance { get; init; } = "Maintenance";
    public string Depreciation { get; init; } = "Depreciation";
    public string ValueAtStart { get; init; } = "Value at Start";
    public string ValueAtEnd { get; init; } = "Value at End";
    public string LossInPeriod { get; init; } = "Loss in Period";
    public string NoTrips { get; init; } = "No trips in this period.";
    public string Charging { get; init; } = "Charging";
    public string NoCharges { get; init; } = "No charging sessions in this period.";
    public string MaintenanceLog { get; init; } = "Maintenance Log";
    public string NoMaintenance { get; init; } = "No maintenance entries in this period.";
    public string CostsNote { get; init; } =
        "Costs are estimates from your electricity rate; depreciation is arithmetic on the figures you entered.";
}

/// <summary>Writes one period as text for copying or as CSV for a spreadsheet.</summary>
public static class VehiclePeriodReport
{
    public const string CsvHeader =
        "Type,Date,Distance (km),Energy (kWh),Cost,Currency,Kind,Title,Odometer (km)";

    public static string Text(PeriodReportInput input, PeriodReportLabels? labels = null)
    {
        labels ??= PeriodReportLabels.English;
        var culture = input.Culture;
        var energyUnit = input.EnergyUnit;
        var lines = new List<string>();

        void Row(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                lines.Add($"{key}: {value}");
            }
        }

        void Heading(string title)
        {
            lines.Add(string.Empty);
            lines.Add(title.ToUpperInvariant());
            lines.Add(new string('-', Math.Max(12, title.Length)));
        }

        lines.Add(labels.PeriodReport);
        lines.Add(new string('=', 44));
        Row(labels.Vehicle, input.VehicleName);
        Row(labels.Vin, input.Redacted ? MaskedVin(input.Vin) : input.Vin);
        Row(labels.Period, $"{input.Period.TitleTextFor(input.Culture)} ({input.Period.Cadence.Title()})");
        Row(labels.Generated, ReportFormatting.Iso(input.GeneratedAt));

        Heading(labels.Totals);
        Row(labels.Distance,
            ReportFormatting.Distance(input.DistanceKm, input.DistanceUnit, 1, culture: culture));
        if (input.OdometerKm is { } odometer)
        {
            Row(labels.OdometerCovered,
                ReportFormatting.Distance(odometer, input.DistanceUnit, 0, grouped: true, culture: culture));
        }

        Row(labels.EnergyUsed, ReportFormatting.Energy(input.ChargingEnergyKwh, energyUnit, culture));
        Row(labels.Trips, input.Trips.Count.ToString(culture ?? CultureInfo.InvariantCulture));
        Row(labels.Charges, input.Charges.Count.ToString(culture ?? CultureInfo.InvariantCulture));
        Row(labels.EstimatedTripCost, input.TripCostCoverage > 0
            ? ReportFormatting.Currency(input.TripCost, input.CurrencySymbol, culture: culture)
            : null);
        Row(labels.ChargingCost, input.ChargingCostCoverage > 0
            ? ReportFormatting.Currency(input.ChargingCost, input.CurrencySymbol, culture: culture)
            : null);
        Row(labels.Maintenance, input.Maintenance.Count == 0
            ? null
            : ReportFormatting.Currency(input.MaintenanceCost, input.CurrencySymbol, culture: culture));

        if (input.Depreciation is { } depreciation)
        {
            Heading(labels.Depreciation);
            Row(labels.ValueAtStart,
                ReportFormatting.Currency(depreciation.ValueAtStart, input.CurrencySymbol, 0, culture));
            Row(labels.ValueAtEnd,
                ReportFormatting.Currency(depreciation.ValueAtEnd, input.CurrencySymbol, 0, culture));
            Row(labels.LossInPeriod,
                ReportFormatting.Currency(depreciation.PeriodLoss, input.CurrencySymbol, 0, culture));
            if (!string.IsNullOrEmpty(input.DepreciationBasis))
            {
                lines.Add(input.DepreciationBasis!);
            }
        }

        Heading(labels.Trips);
        if (input.Trips.Count == 0)
        {
            lines.Add(labels.NoTrips);
        }
        else
        {
            foreach (var trip in input.Trips)
            {
                lines.Add(TripLine(trip, input));
            }
        }

        Heading(labels.Charging);
        if (input.Charges.Count == 0)
        {
            lines.Add(labels.NoCharges);
        }
        else
        {
            foreach (var charge in input.Charges)
            {
                lines.Add(ChargeLine(charge, input));
            }
        }

        Heading(labels.MaintenanceLog);
        if (input.Maintenance.Count == 0)
        {
            lines.Add(labels.NoMaintenance);
        }
        else
        {
            foreach (var entry in input.Maintenance)
            {
                lines.Add(MaintenanceLine(entry, input));
            }
        }

        lines.Add(string.Empty);
        lines.Add(labels.CostsNote);
        return string.Join("\n", lines);
    }

    public static string Csv(PeriodReportInput input)
    {
        var rows = new List<string> { CsvHeader };
        foreach (var trip in input.Trips)
        {
            rows.Add(CsvRow([
                "trip",
                ReportFormatting.Iso(trip.EndedAt),
                Number(trip.DistanceKm),
                Number(trip.EnergyKwh),
                Number(trip.Cost),
                trip.Currency ?? input.CurrencySymbol,
                string.Empty,
                string.Empty,
                string.Empty
            ]));
        }

        foreach (var charge in input.Charges)
        {
            rows.Add(CsvRow([
                "charging",
                ReportFormatting.Iso(charge.StartedAt),
                string.Empty,
                Number(charge.EnergyKwh),
                Number(charge.Cost),
                charge.Currency ?? input.CurrencySymbol,
                string.Empty,
                string.Empty,
                string.Empty
            ]));
        }

        foreach (var entry in input.Maintenance)
        {
            rows.Add(CsvRow([
                "maintenance",
                ReportFormatting.Iso(entry.Date),
                string.Empty,
                string.Empty,
                Number(entry.Cost),
                input.CurrencySymbol,
                entry.Kind.ToString().ToLowerInvariant(),
                entry.Title,
                entry.OdometerKm?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            ]));
        }

        if (input.Depreciation is { } depreciation)
        {
            rows.Add(CsvRow([
                "depreciation",
                ReportFormatting.Iso(input.Period.End),
                string.Empty,
                string.Empty,
                Number(depreciation.PeriodLoss),
                input.CurrencySymbol,
                "value-at-start "
                    + Number(depreciation.ValueAtStart)
                    + " / value-at-end "
                    + Number(depreciation.ValueAtEnd),
                input.DepreciationBasis ?? string.Empty,
                string.Empty
            ]));
        }

        return string.Join("\n", rows);
    }

    public static string SummaryText(PeriodReportInput input) =>
        $"{ReportFormatting.Distance(input.DistanceKm, input.DistanceUnit, 0, culture: input.Culture)} driven · " +
        $"{ReportFormatting.Energy(input.ChargingEnergyKwh, input.EnergyUnit, input.Culture)} energy used · " +
        $"{ReportFormatting.Currency(input.TripCost + input.ChargingCost, input.CurrencySymbol, culture: input.Culture)} estimated cost";

    public static string FileName(PeriodReportInput input) =>
        $"hisingen-report-{ReportFormatting.Iso(input.Period.Start).Replace(":", "-")}.txt";

    /// <summary>The last four characters stay visible; every earlier character is masked.</summary>
    public static string MaskedVin(string vin)
    {
        if (string.IsNullOrEmpty(vin))
        {
            return string.Empty;
        }

        var visible = Math.Min(4, vin.Length);
        return new string('•', Math.Max(0, vin.Length - 4)) + vin[^visible..];
    }

    private static string TripLine(PeriodReportTrip trip, PeriodReportInput input)
    {
        var parts = new List<string>
        {
            ReportFormatting.ShortDate(trip.EndedAt, input.Culture),
            ReportFormatting.Distance(trip.DistanceKm, input.DistanceUnit, 1, culture: input.Culture)
        };
        if (trip.EnergyKwh is { } energy)
        {
            parts.Add(ReportFormatting.Energy(energy, input.EnergyUnit, input.Culture));
        }

        if (trip.Cost is { } cost)
        {
            parts.Add(ReportFormatting.Currency(cost, trip.Currency ?? input.CurrencySymbol,
                culture: input.Culture));
        }

        return "• " + string.Join(" · ", parts);
    }

    private static string ChargeLine(PeriodReportCharge charge, PeriodReportInput input)
    {
        var parts = new List<string>
        {
            ReportFormatting.ShortDate(charge.StartedAt, input.Culture),
            ReportFormatting.Energy(charge.EnergyKwh, input.EnergyUnit, input.Culture)
        };
        if (charge.Cost is { } cost)
        {
            parts.Add(ReportFormatting.Currency(cost, charge.Currency ?? input.CurrencySymbol,
                culture: input.Culture));
        }

        return "• " + string.Join(" · ", parts);
    }

    private static string MaintenanceLine(MaintenanceEntry entry, PeriodReportInput input)
    {
        var parts = new List<string>
        {
            ReportFormatting.ShortDate(entry.Date, input.Culture),
            entry.Kind.Title(),
            entry.Title
        };
        if (entry.OdometerKm is { } odometer)
        {
            parts.Add(ReportFormatting.Distance(odometer, input.DistanceUnit, 0, grouped: true,
                culture: input.Culture));
        }

        if (entry.Cost is { } cost)
        {
            parts.Add(ReportFormatting.Currency(cost, input.CurrencySymbol, culture: input.Culture));
        }

        return "• " + string.Join(" · ", parts);
    }

    private static string Number(double? value) =>
        value is { } number ? ReportFormatting.Number(number, 2) : string.Empty;

    private static string CsvRow(IReadOnlyList<string> fields) =>
        string.Join(",", fields.Select(CsvField));

    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
}
