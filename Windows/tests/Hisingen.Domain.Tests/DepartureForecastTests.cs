using Hisingen.Domain;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class DepartureForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 6, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void TooFewTripsCannotBackAForecast()
    {
        var points = Enumerable.Range(0, 10)
            .Select(index => ((double)index, 20d - index * 0.5)).ToArray();

        Assert.IsNull(RangeForecast.Forecast(points, 100, 10, Now.AddHours(2),
            [new HourlyWeather(Now.AddHours(2), 0)]));
    }

    [TestMethod]
    public void ANarrowTemperatureSpanCannotBackAForecast()
    {
        var points = Enumerable.Range(0, 20)
            .Select(index => (10d + index % 2, 15d)).ToArray();

        Assert.IsNull(RangeForecast.Forecast(points, 100, 10, Now.AddHours(2),
            [new HourlyWeather(Now.AddHours(2), 0)]));
    }

    [TestMethod]
    public void AColdDepartureScalesTheReportedRange()
    {
        var points = Enumerable.Range(0, 20)
            .Select(index => ((double)index, 20d - index * 0.5)).ToArray();

        var forecast = RangeForecast.Forecast(points, 100, 10, Now.AddHours(2),
            [new HourlyWeather(Now.AddHours(2), 0)]);

        Assert.IsNotNull(forecast);
        Assert.AreEqual(75, forecast.RangeKm);
        Assert.IsTrue(forecast.ConsumptionChangePercent > 30);
        Assert.AreEqual(20, forecast.TripCount);
    }

    [TestMethod]
    public void AnImplausibleChangeIsRejected()
    {
        var points = Enumerable.Range(0, 20)
            .Select(index => ((double)index, 100d - index * 9)).ToArray();

        Assert.IsNull(RangeForecast.Forecast(points, 100, 10, Now.AddHours(2),
            [new HourlyWeather(Now.AddHours(2), 0)]));
    }

    [TestMethod]
    public void AFrostyDepartureWithoutClimateCoverageNeedsATimer()
    {
        var departure = DepartureAt(8);
        var advice = DepartureWeatherAdvice.Advice(
            [departure], [], null,
            [new HourlyWeather(Now.AddHours(2), -2)], Now);

        Assert.IsNotNull(advice);
        Assert.IsTrue(advice.NeedsClimateTimer);
        Assert.IsFalse(advice.ColdBattery);
    }

    [TestMethod]
    public void AClimateTimerBeforeDepartureCoversFrost()
    {
        var departure = DepartureAt(8);
        var climate = ClimateAt(7);

        Assert.IsNull(DepartureWeatherAdvice.Advice(
            [departure], [climate], null,
            [new HourlyWeather(Now.AddHours(2), -2)], Now));
    }

    [TestMethod]
    public void WetRoadsNearFreezingAreIcyEvenWithClimateCoverage()
    {
        var departure = DepartureAt(8);
        var climate = ClimateAt(7);
        var advice = DepartureWeatherAdvice.Advice(
            [departure], [climate], null,
            [new HourlyWeather(Now.AddHours(2), 1, PrecipitationMm: 0.4)], Now);

        Assert.IsNotNull(advice);
        Assert.IsTrue(advice.IcyRoad);
    }

    [TestMethod]
    public void TheEarliestUpcomingDepartureWins()
    {
        var next = DepartureWeatherAdvice.NextDeparture(
            [DepartureAt(9), DepartureAt(8)], Now.AddHours(3), Now, TimeZoneInfo.Utc);

        Assert.AreEqual(Now.AddHours(2), next);
    }

    private static PlanSchedule DepartureAt(int hour) => new(
        ScheduleKind.Departure,
        StartHour: hour,
        StartMinute: 0,
        Weekdays: Enum.GetValues<PlanWeekday>());

    private static PlanSchedule ClimateAt(int hour) => new(
        ScheduleKind.Climate,
        StartHour: hour,
        StartMinute: 0,
        Weekdays: Enum.GetValues<PlanWeekday>());
}
