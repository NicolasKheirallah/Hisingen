using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Pins the wet/snow hour rule behind the Now weather forecast line: a snowfall amount makes
/// the hour wet even when the liquid precipitation and weather code say nothing, so the
/// forecast can neither miss snow nor call a snow hour dry.
/// </summary>
[TestClass]
public sealed class NowWeatherForecastTests
{
    private static readonly DateTimeOffset Hour = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static HourlyWeather At(double temperature = 5d, double? rain = null,
        double? snowfall = null, int? code = null) =>
        new(Hour, temperature, PrecipitationMm: rain, SnowfallCm: snowfall, WeatherCode: code);

    [TestMethod]
    public void SnowfallAmountAloneMakesTheHourWet()
    {
        Assert.IsTrue(App.IsWetHour(At(-1d, rain: 0d, snowfall: 0.4d)));
        Assert.IsTrue(App.IsWetHour(At(-1d, snowfall: 2d, code: 71)));
    }

    [TestMethod]
    public void DryHourWithBothAmountsReportedIsNotWet()
    {
        Assert.IsFalse(App.IsWetHour(At(5d, rain: 0d, snowfall: 0d, code: 0)));
        Assert.IsFalse(App.IsWetHour(At(5d, rain: 0d, snowfall: 0d, code: 2)));
    }

    [TestMethod]
    public void RainAmountsAndWetCodesAreWetSnowCodesAreSnow()
    {
        Assert.IsTrue(App.IsWetHour(At(rain: 0.4d)));
        Assert.IsTrue(App.IsWetHour(At(code: 61)));
        Assert.IsTrue(App.IsWetHour(At(code: 95)));
        Assert.IsFalse(App.IsWetHour(At(rain: 0.05d)));

        Assert.IsTrue(App.IsSnow(71));
        Assert.IsTrue(App.IsSnow(86));
        Assert.IsFalse(App.IsSnow(61));
        Assert.IsFalse(App.IsSnow(null));
    }
}
