using System.Globalization;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class UnitLocaleMatrixTests
{
    private static readonly LocaleInfo Swedish = LocaleCatalog.Resolve("sv");
    private static readonly LocaleInfo English = LocaleCatalog.Resolve("en-US");

    [TestMethod]
    public void EveryUnitSettingConvertsAndLabelsItsValue()
    {
        var metric = new FormatPolicy(Swedish);
        Assert.AreEqual("100,0 km", metric.FormatDistance(100));
        Assert.AreEqual("100 km/h", metric.FormatSpeed(100));
        Assert.AreEqual("240,0 kPa", metric.FormatPressure(240));
        Assert.AreEqual("5,0 L/100 km", metric.FormatFuelEconomy(5));
        Assert.AreEqual("5,0 kWh/100 km", metric.FormatConsumption(5));

        var imperial = new FormatPolicy(
            English,
            DistanceUnit.Miles,
            Pressure: PressureUnit.Psi,
            FuelVolume: FuelVolumeUnit.GallonsUs,
            FuelEconomy: FuelEconomyUnit.MilesPerGallonUs,
            Consumption: EnergyConsumptionUnit.MilesPerKwh);
        Assert.AreEqual("62.1 mi", imperial.FormatDistance(100));
        Assert.AreEqual("62 mph", imperial.FormatSpeed(100));
        Assert.AreEqual("34.8 psi", imperial.FormatPressure(240));
        Assert.AreEqual("13.2 US gal", imperial.FormatFuelVolume(50));
        Assert.AreEqual("47.0 mpg (US)", imperial.FormatFuelEconomy(5));
        Assert.AreEqual("3.11 mi/kWh", imperial.FormatConsumption(20));
        Assert.AreEqual("75.71 kr/US gal", imperial.FormatFuelPrice(20));

        var bar = new FormatPolicy(English, Pressure: PressureUnit.Bar);
        Assert.AreEqual("2.40 bar", bar.FormatPressure(240));

        var uk = new FormatPolicy(
            English,
            FuelVolume: FuelVolumeUnit.GallonsUk,
            FuelEconomy: FuelEconomyUnit.MilesPerGallonUk,
            Consumption: EnergyConsumptionUnit.KwhPer100Miles);
        Assert.AreEqual("11.0 UK gal", uk.FormatFuelVolume(50));
        Assert.AreEqual("56.5 mpg (UK)", uk.FormatFuelEconomy(5));
        Assert.AreEqual("32.2 kWh/100 mi", uk.FormatConsumption(20));
        Assert.AreEqual("90.92 kr/UK gal", uk.FormatFuelPrice(20));

        var kmPerLiter = new FormatPolicy(English, FuelEconomy: FuelEconomyUnit.KmPerLiter);
        Assert.AreEqual("20.0 km/L", kmPerLiter.FormatFuelEconomy(5));

        var fahrenheit = new FormatPolicy(English, TemperatureUnit: TemperatureUnitKind.Fahrenheit);
        Assert.AreEqual("212.0 °F", fahrenheit.FormatTemperature(100));
        Assert.AreEqual("41–59 °F", fahrenheit.FormatTemperatureRange(5, 15));
        Assert.AreEqual("18 °F", fahrenheit.FormatTemperatureDelta(10));
        Assert.AreEqual("5–15 °C", metric.FormatTemperatureRange(5, 15));
        Assert.AreEqual("10 °C", metric.FormatTemperatureDelta(10));
        Assert.AreEqual("20,00 kr/L", metric.FormatFuelPrice(20));
        Assert.AreEqual("1.0 MWh", new FormatPolicy(
            English, EnergyUnit: EnergyUnitKind.MegawattHours).FormatEnergy(1000));
    }

    [TestMethod]
    public void EveryShippedLocaleKeepsItsDecimalSeparatorAndClock()
    {
        foreach (var locale in LocaleCatalog.All)
        {
            var policy = new FormatPolicy(
                locale,
                DistanceUnit.Miles,
                Pressure: PressureUnit.Psi,
                EnergyUnit: EnergyUnitKind.MegawattHours,
                FuelEconomy: FuelEconomyUnit.MilesPerGallonUs,
                Consumption: EnergyConsumptionUnit.KwhPer100Miles);
            var distance = policy.FormatDistance(100);
            Assert.IsTrue(distance.Contains(locale.DecimalSeparator.ToString(), StringComparison.Ordinal),
                $"{locale.SourceCode}: {distance}");
            StringAssert.EndsWith(distance, " mi");
            StringAssert.EndsWith(policy.FormatPressure(240), " psi");
            StringAssert.EndsWith(policy.FormatFuelEconomy(5), "mpg (US)");
            StringAssert.EndsWith(policy.FormatConsumption(20), "kWh/100 mi");
            StringAssert.EndsWith(policy.FormatEnergy(1000), "MWh");
            Assert.AreEqual(
                locale.UsesTwelveHourClockByDefault ? ClockCycle.TwelveHour : ClockCycle.TwentyFourHour,
                policy.EffectiveClock);
        }

        Assert.AreEqual("1.5 kWh", new FormatPolicy(English).FormatEnergy(1.5));
        Assert.AreEqual("1,5 kWh", new FormatPolicy(Swedish).FormatEnergy(1.5));
        Assert.AreEqual(ClockCycle.TwelveHour, new FormatPolicy(English).EffectiveClock);
        Assert.AreEqual(ClockCycle.TwentyFourHour, new FormatPolicy(Swedish).EffectiveClock);
    }

    [TestMethod]
    public void CurrencyAndTimeFollowTheLocale()
    {
        Assert.AreEqual("12.50 kr", new FormatPolicy(English).FormatCurrency(12.5));
        Assert.AreEqual("12,50 kr", new FormatPolicy(Swedish).FormatCurrency(12.5));
        Assert.AreEqual("12,50 €", new FormatPolicy(
            LocaleCatalog.Resolve("de"), CurrencySymbol: "€").FormatCurrency(12.5));

        var utc = TimeZoneInfo.Utc;
        var noon = new DateTimeOffset(2026, 1, 1, 12, 5, 0, TimeSpan.Zero);
        Assert.AreEqual("12:05 PM", new FormatPolicy(English, HomeTimeZone: utc).FormatTime(noon));
        Assert.AreEqual("12:05", new FormatPolicy(Swedish, HomeTimeZone: utc).FormatTime(noon));
        Assert.AreEqual("12:05", new FormatPolicy(
            English, Clock: ClockCycle.TwentyFourHour, ClockOverride: true,
            HomeTimeZone: utc).FormatTime(noon));
    }

    [TestMethod]
    public void ReportPeriodTitlesUseTheReaderCulture()
    {
        var weekly = new ReportPeriod(
            ReportCadence.Weekly,
            new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero));
        Assert.AreEqual("23.11.2026 – 29.11.2026",
            weekly.TitleTextFor(new CultureInfo("de-DE")));
        Assert.AreEqual("Nov 23 2026 – Nov 29 2026", weekly.TitleText);

        var monthly = new ReportPeriod(
            ReportCadence.Monthly,
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.AreEqual("novembre 2026", monthly.TitleTextFor(new CultureInfo("fr-FR")));
        Assert.AreEqual("November 2026", monthly.TitleText);
    }

    [TestMethod]
    public void ReportTextObeysTheReaderCultureButCsvStaysInvariant()
    {
        var input = new PeriodReportInput(
            "Family car",
            "VIN-1",
            new ReportPeriod(
                ReportCadence.Weekly,
                new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero)),
            [new PeriodReportTrip(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero), 42.5, 8.4, 16.8)],
            [new PeriodReportCharge(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero), 30, 60)],
            [],
            null,
            null,
            null,
            null,
            "kr",
            DistanceUnit.Miles,
            new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
            Redacted: false,
            Culture: new CultureInfo("de-DE"));

        var text = VehiclePeriodReport.Text(input);
        StringAssert.Contains(text, "23.11.2026 – 29.11.2026");
        StringAssert.Contains(text, "26,4 mi");
        StringAssert.Contains(text, "30,0 kWh");
        StringAssert.Contains(text, "16,80 kr");
        StringAssert.Contains(text, "24.11.2026");

        var csv = VehiclePeriodReport.Csv(input);
        StringAssert.Contains(csv, "42.50");
        Assert.IsFalse(csv.Contains("42,50", StringComparison.Ordinal));
    }
}
