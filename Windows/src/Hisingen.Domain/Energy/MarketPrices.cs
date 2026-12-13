namespace Hisingen.Domain;

/// <summary>
/// The European day-ahead bidding zones this build can price. Each zone has one ENTSO-E EIC code
/// and one delivery calendar; the code is what the A44 request and the XML answer are matched on.
/// </summary>
public enum EuropeanSpotZone
{
    No1,
    No2,
    No3,
    No4,
    No5,
    Dk1,
    Dk2,
    Fi,
    DeLu,
    Fr,
    Nl,
    Be,
    At
}

public static class EuropeanSpotZones
{
    public static string RawValue(this EuropeanSpotZone zone) => zone switch
    {
        EuropeanSpotZone.No1 => "NO1",
        EuropeanSpotZone.No2 => "NO2",
        EuropeanSpotZone.No3 => "NO3",
        EuropeanSpotZone.No4 => "NO4",
        EuropeanSpotZone.No5 => "NO5",
        EuropeanSpotZone.Dk1 => "DK1",
        EuropeanSpotZone.Dk2 => "DK2",
        EuropeanSpotZone.Fi => "FI",
        EuropeanSpotZone.DeLu => "DE-LU",
        EuropeanSpotZone.Fr => "FR",
        EuropeanSpotZone.Nl => "NL",
        EuropeanSpotZone.Be => "BE",
        EuropeanSpotZone.At => "AT",
        _ => throw new ArgumentOutOfRangeException(nameof(zone))
    };

    public static EuropeanSpotZone? FromRaw(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var normalized = raw.Trim().ToUpperInvariant();
        foreach (var zone in Enum.GetValues<EuropeanSpotZone>())
        {
            if (zone.RawValue() == normalized)
            {
                return zone;
            }
        }

        return null;
    }

    /// <summary>The ENTSO-E Energy Identification Code of the bidding zone.</summary>
    public static string Eic(this EuropeanSpotZone zone) => zone switch
    {
        EuropeanSpotZone.No1 => "10YNO-1--------2",
        EuropeanSpotZone.No2 => "10YNO-2--------T",
        EuropeanSpotZone.No3 => "10YNO-3--------J",
        EuropeanSpotZone.No4 => "10YNO-4--------9",
        EuropeanSpotZone.No5 => "10Y1001A1001A48H",
        EuropeanSpotZone.Dk1 => "10YDK-1--------W",
        EuropeanSpotZone.Dk2 => "10YDK-2--------M",
        EuropeanSpotZone.Fi => "10YFI-1--------U",
        EuropeanSpotZone.DeLu => "10Y1001A1001A82H",
        EuropeanSpotZone.Fr => "10YFR-RTE------C",
        EuropeanSpotZone.Nl => "10YNL----------L",
        EuropeanSpotZone.Be => "10YBE----------2",
        EuropeanSpotZone.At => "10YAT-APG------L",
        _ => throw new ArgumentOutOfRangeException(nameof(zone))
    };

    /// <summary>The zone's own delivery clock, used to find the local delivery day.</summary>
    public static string TimeZoneId(this EuropeanSpotZone zone) => zone switch
    {
        EuropeanSpotZone.No1 or EuropeanSpotZone.No2 or EuropeanSpotZone.No3 or EuropeanSpotZone.No4
            or EuropeanSpotZone.No5 => "Europe/Oslo",
        EuropeanSpotZone.Dk1 or EuropeanSpotZone.Dk2 => "Europe/Copenhagen",
        EuropeanSpotZone.Fi => "Europe/Helsinki",
        EuropeanSpotZone.DeLu => "Europe/Berlin",
        EuropeanSpotZone.Fr => "Europe/Paris",
        EuropeanSpotZone.Nl => "Europe/Amsterdam",
        EuropeanSpotZone.Be => "Europe/Brussels",
        EuropeanSpotZone.At => "Europe/Vienna",
        _ => "Europe/Stockholm"
    };

    public static TimeZoneInfo Zone(this EuropeanSpotZone zone) =>
        GridTariffZones.TryZoneFor(zone.TimeZoneId(), out var found) ? found : TimeZoneInfo.Utc;

    /// <summary>The ISO code the zone's day-ahead prices are published in.</summary>
    public static string CurrencyCode(this EuropeanSpotZone zone) => zone switch
    {
        EuropeanSpotZone.No1 or EuropeanSpotZone.No2 or EuropeanSpotZone.No3 or EuropeanSpotZone.No4
            or EuropeanSpotZone.No5 => "NOK",
        EuropeanSpotZone.Dk1 or EuropeanSpotZone.Dk2 => "DKK",
        EuropeanSpotZone.Fi => "EUR",
        _ => "EUR"
    };
}

/// <summary>One day-ahead slot: an absolute start and end and the market price in the series'
/// own currency per kWh, excluding taxes and supplier markup.</summary>
public readonly record struct SpotPricePoint(DateTimeOffset Start, DateTimeOffset End, double PricePerKwh)
{
    public bool IsUsable => End > Start && double.IsFinite(PricePerKwh);

    public PlannerPriceSlot ToPlannerSlot() => new(Start, End, PricePerKwh);
}

/// <summary>A day-ahead series and the currency its numbers are written in. Nothing converts it.</summary>
public sealed record EuropeanSpotPrices(IReadOnlyList<SpotPricePoint> Points, string Currency)
{
    public bool IsUsable => Points.Count > 0 && !string.IsNullOrWhiteSpace(Currency);
}

/// <summary>The panel array the reader described. Only the two angles ever leave the machine;
/// the array size is used locally for display and is never part of a request.</summary>
public readonly record struct SolarArray(double TiltDegrees, double AzimuthDegrees, double Kwp = 0)
{
    public const double SystemEfficiency = 0.8;
    public const double MaximumKwp = 100;

    public bool IsUsable => double.IsFinite(TiltDegrees) && double.IsFinite(AzimuthDegrees)
        && TiltDegrees is >= 0 and <= 90 && AzimuthDegrees is >= -180 and <= 180;

    public bool HasSize => double.IsFinite(Kwp) && Kwp > 0;

    /// <summary>Estimated output for an hour with `tiltedWatts` W/m² on the panel plane, in kW.
    /// The size is clamped to the documented maximum; no size means no estimate.</summary>
    public double EstimatedKw(double tiltedWatts) =>
        HasSize && double.IsFinite(tiltedWatts)
            ? Math.Min(Kwp, MaximumKwp) * Math.Max(0, tiltedWatts) / 1_000 * SystemEfficiency
            : 0;
}

/// <summary>One forecast hour. Open-Meteo stamps the end of the hour each mean covers.</summary>
public readonly record struct SolarForecastPoint(
    DateTimeOffset Start,
    double WattsPerSquareMeter,
    double? TiltedWattsPerSquareMeter)
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public DateTimeOffset End => Start + Interval;

    public bool IsUsable => double.IsFinite(WattsPerSquareMeter) && WattsPerSquareMeter >= 0;
}

/// <summary>How Tibber groups a whole-home consumption or production total.</summary>
public enum TibberEnergyResolution
{
    Hourly,
    Daily,
    Monthly
}

/// <summary>One Tibber whole-home consumption period. A null cost stays unknown; it is never a
/// zero. The currency travels beside the cost the vendor billed.</summary>
public sealed record TibberConsumptionPeriod(
    DateTimeOffset Start,
    DateTimeOffset End,
    double Kwh,
    double? Cost = null,
    string? Currency = null)
{
    public bool IsUsable => End > Start && double.IsFinite(Kwh) && Kwh >= 0;
}

/// <summary>One Tibber production period. A home without a production meter answers with no
/// periods at all, which stays an empty answer and never becomes zeros.</summary>
public sealed record TibberProductionPeriod(DateTimeOffset Start, DateTimeOffset End, double Kwh)
{
    public bool IsUsable => End > Start && double.IsFinite(Kwh) && Kwh >= 0;
}

/// <summary>What the Tibber API names for the live stream: whether the home has a Pulse or Watty
/// reader paired, and the subscription URL when one is published.</summary>
public sealed record TibberLiveStream(bool RealTimeEnabled, Uri? Url);

/// <summary>One live frame, reduced to what a card reads. Power is the grid meter's momentary
/// import in watts; production is the production meter's momentary net output.</summary>
public sealed record TibberLiveMeasurement(
    DateTimeOffset ObservedAt,
    double PowerW,
    double? ProductionW = null,
    IReadOnlyDictionary<int, double>? PhaseCurrentsAmps = null,
    IReadOnlyDictionary<int, double>? PhaseVoltages = null,
    double? AccumulatedConsumptionKwh = null,
    double? AccumulatedCost = null,
    string? Currency = null)
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(180);

    public double ImportKw => Math.Max(0, PowerW) / 1_000;

    public double? ProductionKw => ProductionW is { } watts ? Math.Max(0, watts) / 1_000 : null;

    public TimeSpan Age(DateTimeOffset now) =>
        now > ObservedAt ? now - ObservedAt : TimeSpan.Zero;

    public bool IsCurrent(DateTimeOffset now) => Age(now) <= StaleAfter;
}

/// <summary>Open-Meteo's hourly radiation for one rounded place, in that place's own clock.</summary>
public sealed record SolarForecast(
    IReadOnlyList<SolarForecastPoint> Points,
    TimeZoneInfo TimeZone,
    DateTimeOffset? FetchedAt = null)
{
    public bool IsEmpty => Points.Count == 0;

    /// <summary>Radiation over the half-open window, per point, in order. A point that does not
    /// intersect the window is left out rather than clamped to a zero.</summary>
    public IReadOnlyList<SolarForecastPoint> PointsBetween(DateTimeOffset from, DateTimeOffset to) =>
        Points.Where(point => point.End > from && point.Start < to).OrderBy(point => point.Start).ToArray();

    /// <summary>The hours that have not ended by `now` and begin before the horizon ahead.</summary>
    public IReadOnlyList<SolarForecastPoint> Upcoming(
        DateTimeOffset now, TimeSpan? horizon = null)
    {
        var limit = now + (horizon ?? TimeSpan.FromHours(48));
        return Points.Where(point => point.End > now && point.Start < limit)
            .OrderBy(point => point.Start).ToArray();
    }

    public SolarForecastPoint? Peak(DateTimeOffset now, TimeSpan? horizon = null)
    {
        var points = Upcoming(now, horizon);
        return points.Count == 0
            ? null
            : points.OrderByDescending(point => point.WattsPerSquareMeter).First();
    }

    /// <summary>Today's and tomorrow's whole-day totals, each null when that day is incomplete.</summary>
    public (double? Today, double? Tomorrow) DayTotals(DateTimeOffset now)
    {
        var today = DailyTotal(now);
        var tomorrow = DailyTotal(now.AddDays(1));
        return (today, tomorrow);
    }

    /// <summary>Today's and tomorrow's estimated output, each null when the day is incomplete or
    /// any hour lacks a tilted-plane reading.</summary>
    public (double? Today, double? Tomorrow) DayEstimates(DateTimeOffset now, SolarArray array)
    {
        var today = DailyEstimate(now, array);
        var tomorrow = DailyEstimate(now.AddDays(1), array);
        return (today, tomorrow);
    }

    private IReadOnlyList<SolarForecastPoint>? CompleteHours(DateTimeOffset date)
    {
        var local = TimeZoneInfo.ConvertTime(date, TimeZone);
        var day = local.Date;
        var hours = Points.Where(point =>
        {
            var pointLocal = TimeZoneInfo.ConvertTime(point.Start, TimeZone);
            return pointLocal.Date == day;
        }).ToArray();
        var present = hours.Select(point => TimeZoneInfo.ConvertTime(point.Start, TimeZone).Hour).ToHashSet();
        return Enumerable.Range(0, 23).All(present.Contains) ? hours : null;
    }

    private double? DailyTotal(DateTimeOffset date)
    {
        if (CompleteHours(date) is not { } hours)
        {
            return null;
        }

        var wattHours = hours.Sum(point => point.WattsPerSquareMeter);
        return double.IsFinite(wattHours) ? wattHours / 1_000 : null;
    }

    private double? DailyEstimate(DateTimeOffset date, SolarArray array)
    {
        if (CompleteHours(date) is not { } hours)
        {
            return null;
        }

        var total = 0.0;
        foreach (var hour in hours)
        {
            if (hour.TiltedWattsPerSquareMeter is not { } tilted)
            {
                return null;
            }

            total += array.EstimatedKw(tilted);
        }

        return double.IsFinite(total) ? total : null;
    }
}

/// <summary>Live grid carbon intensity for one zone. A reading needs a finite, non-negative
/// figure; anything else is not a reading.</summary>
public sealed record GridCarbonReading(
    string Zone,
    double GramsCO2PerKwh,
    DateTimeOffset? ObservedAt,
    string Source)
{
    public const string ElectricityMapsSource = "Electricity Maps";

    public bool IsUsable => !string.IsNullOrWhiteSpace(Zone) && double.IsFinite(GramsCO2PerKwh)
        && GramsCO2PerKwh >= 0;

    /// <summary>The five-step band the planner line colours, with the same thresholds the source
    /// app uses for Swedish/European zones.</summary>
    public GridCarbonBand Band => GramsCO2PerKwh switch
    {
        < 50 => GridCarbonBand.VeryLow,
        < 150 => GridCarbonBand.Low,
        < 300 => GridCarbonBand.Moderate,
        < 500 => GridCarbonBand.High,
        _ => GridCarbonBand.VeryHigh
    };
}

public enum GridCarbonBand
{
    VeryLow,
    Low,
    Moderate,
    High,
    VeryHigh
}
