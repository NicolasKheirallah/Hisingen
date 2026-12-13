namespace Hisingen.Domain;

/// <summary>Where the radiation is forecast: the car's reported position or one of the saved
/// charge locations the reader picked, so a car parked away from home still gets the sun over the
/// place it will charge.</summary>
public sealed record SolarForecastPlace(
    string? Id,
    string Alias,
    double Latitude,
    double Longitude)
{
    public bool IsSaved => !string.IsNullOrEmpty(Id);

    public bool HasCoordinates =>
        double.IsFinite(Latitude) && double.IsFinite(Longitude)
        && Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180;

    public static SolarForecastPlace Vehicle(double latitude, double longitude) =>
        new(null, "Car's location", latitude, longitude);

    public static SolarForecastPlace Saved(string id, string alias, double latitude, double longitude) =>
        new(id, string.IsNullOrWhiteSpace(alias) ? id : alias, latitude, longitude);
}

/// <summary>Where the momentary grid export came from. The two sources are never mixed in one
/// calculation because they read different meters.</summary>
public enum SolarGridExportSource
{
    Tibber,
    Perific
}

public readonly record struct SolarGridExport(double Kw, SolarGridExportSource Source)
{
    public bool IsUsable => double.IsFinite(Kw) && Kw >= 0;
}

/// <summary>The vehicle battery facts the surplus advice needs. A cached or stale reading is not
/// current; a missing target or percentage is unknown, never zero.</summary>
public sealed record SolarAdvisorBattery(
    double? Percent,
    double? TargetPercent,
    DateTimeOffset? ReportedAt,
    bool IsCached,
    bool IsCharging);

public readonly record struct SolarPanelOutput(DateTimeOffset Start, double Kw)
{
    public bool IsUsable => double.IsFinite(Kw) && Kw >= 0;
}

public enum SolarSurplusAdvice
{
    AlreadyCharging,
    CoversPlannedDraw,
    BelowPlannedDraw
}

public enum SolarSurplusResultKind
{
    NeedsBattery,
    ChargeLimitReached,
    NeedsGridExport,
    NeedsForecast,
    Available
}

public sealed record SolarSurplusResult(
    SolarSurplusResultKind Kind,
    SolarGridExport? GridExport = null,
    SolarPanelOutput? CurrentOutput = null,
    SolarSurplusAdvice? Advice = null,
    SolarPanelOutput? NextStrongerHour = null)
{
    public bool IsAvailable => Kind == SolarSurplusResultKind.Available;
}

/// <summary>
/// Decides whether the panels can cover a planned draw right now. It is deliberately conservative:
/// the battery must be current and below its target, the grid export must be current, and the
/// forecast must carry a tilted-plane figure for the hour running now. No figure is inferred from
/// a different meter or from a gap.
/// </summary>
public static class SolarSurplusAdvisor
{
    public static readonly TimeSpan MaximumForecastAge = TimeSpan.FromHours(1);
    public static readonly TimeSpan MaximumParkedReadingAge = TimeSpan.FromHours(1);
    public static readonly TimeSpan MaximumChargingReadingAge = TimeSpan.FromMinutes(15);

    public static SolarGridExport? GridExport(
        TibberLiveMeasurement? tibber, double? perificNetWatts,
        DateTimeOffset? perificObservedAt, DateTimeOffset now)
    {
        if (tibber is { } live && live.IsCurrent(now)
            && live.ProductionW is { } production && double.IsFinite(production) && production >= 0
            && double.IsFinite(live.PowerW) && live.PowerW >= 0)
        {
            // A+ and A- come from the same frame; never subtract readings from different meters.
            return new SolarGridExport(
                Math.Max(0, production - live.PowerW) / 1_000, SolarGridExportSource.Tibber);
        }

        if (perificNetWatts is { } net && double.IsFinite(net) && perificObservedAt is { } observedAt
            && observedAt != default && now >= observedAt
            && now - observedAt <= MaximumParkedReadingAge)
        {
            return new SolarGridExport(Math.Max(0, -net) / 1_000, SolarGridExportSource.Perific);
        }

        return null;
    }

    public static SolarSurplusResult Evaluate(
        SolarAdvisorBattery battery, double drawKw, SolarGridExport? grid, SolarArray array,
        SolarForecast? forecast, DateTimeOffset now)
    {
        var age = battery.IsCharging ? MaximumChargingReadingAge : MaximumParkedReadingAge;
        if (battery.IsCached || battery.ReportedAt is not { } reportedAt || now < reportedAt
            || now - reportedAt > age
            || battery.Percent is not { } percent || percent is < 0 or > 100
            || battery.TargetPercent is not { } target || target is < 1 or > 100)
        {
            return new SolarSurplusResult(SolarSurplusResultKind.NeedsBattery);
        }

        if (percent >= target)
        {
            return new SolarSurplusResult(SolarSurplusResultKind.ChargeLimitReached);
        }

        if (grid is not { } export || !export.IsUsable)
        {
            return new SolarSurplusResult(SolarSurplusResultKind.NeedsGridExport);
        }

        if (!double.IsFinite(drawKw) || drawKw <= 0 || forecast is not { } sun
            || sun.FetchedAt is not { } fetchedAt || now < fetchedAt
            || now - fetchedAt > MaximumForecastAge
            || CurrentPoint(sun, now) is not { } current
            || Output(current, array) is not { } output)
        {
            return new SolarSurplusResult(SolarSurplusResultKind.NeedsForecast);
        }

        var advice = battery.IsCharging
            ? SolarSurplusAdvice.AlreadyCharging
            : Math.Min(export.Kw, output.Kw) >= drawKw
                ? SolarSurplusAdvice.CoversPlannedDraw
                : SolarSurplusAdvice.BelowPlannedDraw;
        var next = advice == SolarSurplusAdvice.BelowPlannedDraw
            ? sun.Upcoming(now)
                .Where(point => point.Start >= current.End)
                .Select(point => Output(point, array))
                .Where(candidate => candidate is { } value
                    && value.Kw > output.Kw && value.Kw >= drawKw)
                .FirstOrDefault()
            : (SolarPanelOutput?)null;
        return new SolarSurplusResult(
            SolarSurplusResultKind.Available, export, output, advice, next);
    }

    private static SolarForecastPoint? CurrentPoint(SolarForecast forecast, DateTimeOffset now)
    {
        foreach (var point in forecast.Points)
        {
            if (point.Start <= now && now < point.End)
            {
                return point;
            }
        }

        return null;
    }

    private static SolarPanelOutput? Output(SolarForecastPoint point, SolarArray array)
    {
        if (!array.HasSize || point.TiltedWattsPerSquareMeter is not { } tilted
            || !double.IsFinite(tilted) || tilted < 0)
        {
            return null;
        }

        var kw = array.EstimatedKw(tilted);
        return double.IsFinite(kw) && kw >= 0 ? new SolarPanelOutput(point.Start, kw) : null;
    }
}
