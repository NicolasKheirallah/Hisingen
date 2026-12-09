namespace Hisingen.Domain;

/// <summary>One forecast hour. Fields the provider did not report stay null.</summary>
public readonly record struct HourlyWeather(
    DateTimeOffset Time,
    double TemperatureCelsius,
    double? WindSpeedKmh = null,
    double? WindGustsKmh = null,
    double? PrecipitationMm = null,
    double? SnowfallCm = null,
    int? WeatherCode = null);

/// <summary>
/// The car's range at the next departure's forecast temperature, from what its own history says
/// about cold. The reported range is scaled by the fitted consumption difference; the result never
/// claims an absolute range the car did not report.
/// </summary>
public sealed record RangeForecast(
    DateTimeOffset Departure,
    double TemperatureCelsius,
    double ConsumptionChangePercent,
    int RangeKm,
    int TripCount)
{
    public const int MinimumTrips = 15;
    public const double MinimumSpanCelsius = 8.0;
    public const double ExtrapolationMargin = 5.0;
    public const double ReportingThresholdPercent = 5.0;
    public const double ImplausiblePercent = 50.0;
    public static readonly TimeSpan ForecastTolerance = TimeSpan.FromHours(1);

    public static RangeForecast? Forecast(
        IReadOnlyList<(double TemperatureCelsius, double Consumption)> points,
        int? reportedRangeKm,
        double? currentTemperatureCelsius,
        DateTimeOffset? departure,
        IReadOnlyList<HourlyWeather> hourly)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(hourly);
        if (reportedRangeKm is not > 0
            || currentTemperatureCelsius is not { } current
            || !double.IsFinite(current)
            || departure is not { } target
            || Nearest(hourly, target) is not { } reading
            || !double.IsFinite(reading.TemperatureCelsius))
        {
            return null;
        }

        var usable = points
            .Where(point => double.IsFinite(point.TemperatureCelsius)
                && double.IsFinite(point.Consumption) && point.Consumption > 0)
            .ToArray();
        if (usable.Length < MinimumTrips)
        {
            return null;
        }

        var coldest = usable.Min(point => point.TemperatureCelsius);
        var warmest = usable.Max(point => point.TemperatureCelsius);
        if (warmest - coldest < MinimumSpanCelsius)
        {
            return null;
        }

        var fit = Statistics.LinearRegression(
            usable.Select(point => (point.TemperatureCelsius, point.Consumption)).ToArray());
        if (fit is not { Slope: < 0 } line)
        {
            return null;
        }

        var coveredLow = coldest - ExtrapolationMargin;
        var coveredHigh = warmest + ExtrapolationMargin;
        var forecast = reading.TemperatureCelsius;
        if (forecast < coveredLow || forecast > coveredHigh
            || current < coveredLow || current > coveredHigh)
        {
            return null;
        }

        var now = line.ValueAt(current);
        var then = line.ValueAt(forecast);
        if (!(now > 0) || !(then > 0))
        {
            return null;
        }

        var change = (then / now - 1) * 100;
        if (Math.Abs(change) < ReportingThresholdPercent || Math.Abs(change) > ImplausiblePercent)
        {
            return null;
        }

        var range = (int)Math.Round(reportedRangeKm.Value * now / then);
        return range > 0
            ? new RangeForecast(target, forecast, change, range, usable.Length)
            : null;
    }

    private static HourlyWeather? Nearest(IReadOnlyList<HourlyWeather> hourly, DateTimeOffset target)
    {
        HourlyWeather? nearest = null;
        var distance = TimeSpan.MaxValue;
        foreach (var hour in hourly)
        {
            var candidate = (hour.Time - target).Duration();
            if (candidate < distance)
            {
                distance = candidate;
                nearest = hour;
            }
        }

        return distance <= ForecastTolerance ? nearest : null;
    }
}

/// <summary>Weather advice for the next scheduled departure. It is quiet when no departure is
/// scheduled, when the forecast misses the hour, or when a climate timer already covers it.</summary>
public sealed record DepartureWeatherAdvice(
    DateTimeOffset Departure,
    double TemperatureCelsius,
    bool NeedsClimateTimer,
    bool ColdBattery,
    bool Wet,
    bool Windy,
    bool IcyRoad,
    double? SnowfallCm,
    bool Hot,
    double? WindSpeedKmh,
    double? WindGustsKmh,
    double? PrecipitationMm)
{
    public static readonly TimeSpan CoverageLead = TimeSpan.FromHours(2);
    public static readonly TimeSpan ForecastTolerance = TimeSpan.FromHours(1);
    public const double FrostThreshold = 0.0;
    public const double ColdBatteryThreshold = -5.0;
    public const double WindyThresholdKmh = 40.0;
    public const double IcyRoadThreshold = 1.0;
    public const double HotThreshold = 28.0;
    public static readonly IReadOnlySet<int> FreezingPrecipitationCodes = new HashSet<int> { 56, 57, 66, 67 };

    public static DepartureWeatherAdvice? Advice(
        IReadOnlyList<PlanSchedule> departures,
        IReadOnlyList<PlanSchedule> climateTimers,
        DateTimeOffset? calendarDeparture,
        IReadOnlyList<HourlyWeather> forecast,
        DateTimeOffset now,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(departures);
        ArgumentNullException.ThrowIfNull(climateTimers);
        ArgumentNullException.ThrowIfNull(forecast);

        var next = NextDeparture(departures, calendarDeparture, now, zone);
        if (next is not { } departure
            || Nearest(forecast, departure) is not { } reading
            || !double.IsFinite(reading.TemperatureCelsius))
        {
            return null;
        }

        var cold = reading.TemperatureCelsius <= FrostThreshold;
        var wet = (reading.PrecipitationMm ?? 0) > 0;
        var windy = Math.Max(reading.WindGustsKmh ?? 0, reading.WindSpeedKmh ?? 0) >= WindyThresholdKmh;
        var icy = reading.TemperatureCelsius <= IcyRoadThreshold
            && (wet || (reading.WeatherCode is { } code && FreezingPrecipitationCodes.Contains(code)));
        var snowfall = (reading.SnowfallCm ?? 0) > 0 ? reading.SnowfallCm : null;
        var hot = reading.TemperatureCelsius >= HotThreshold;
        if (!cold && !wet && !windy && !icy && !hot)
        {
            return null;
        }

        var covered = climateTimers.Any(timer =>
        {
            if (timer.Kind != ScheduleKind.Climate || !timer.IsActive)
            {
                return false;
            }

            var start = PlanTimeline.NextStart(timer, departure - CoverageLead - TimeSpan.FromTicks(1), zone);
            return start is { } value && value <= departure;
        });

        var advice = new DepartureWeatherAdvice(
            departure,
            reading.TemperatureCelsius,
            cold && !covered,
            reading.TemperatureCelsius <= ColdBatteryThreshold,
            wet && !covered,
            windy && !covered,
            icy,
            snowfall,
            hot && !covered,
            reading.WindSpeedKmh,
            reading.WindGustsKmh,
            reading.PrecipitationMm);
        return advice.NeedsClimateTimer || advice.ColdBattery || advice.Wet || advice.Windy
            || advice.IcyRoad || advice.Hot ? advice : null;
    }

    public static DateTimeOffset? NextDeparture(
        IReadOnlyList<PlanSchedule> departures,
        DateTimeOffset? calendarDeparture,
        DateTimeOffset now,
        TimeZoneInfo? zone = null)
    {
        var candidates = departures
            .Where(schedule => schedule.Kind == ScheduleKind.Departure && schedule.IsActive)
            .Select(schedule => PlanTimeline.NextStart(schedule, now, zone))
            .OfType<DateTimeOffset>()
            .ToList();
        if (calendarDeparture is { } calendar && calendar > now)
        {
            candidates.Add(calendar);
        }

        return candidates.Count == 0 ? null : candidates.Min();
    }

    private static HourlyWeather? Nearest(IReadOnlyList<HourlyWeather> hourly, DateTimeOffset target)
    {
        HourlyWeather? nearest = null;
        var distance = TimeSpan.MaxValue;
        foreach (var hour in hourly)
        {
            var candidate = (hour.Time - target).Duration();
            if (candidate < distance)
            {
                distance = candidate;
                nearest = hour;
            }
        }

        return distance <= ForecastTolerance ? nearest : null;
    }
}
