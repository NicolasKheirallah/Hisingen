using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Capacity-peak billing, the new market presets and the fee a series pays per slot.</summary>
[TestClass]
public sealed class GridCapacityTariffTests
{
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

    [TestMethod]
    public void EllevioPresetCarriesItsTransferFeeAndCapacityPeak()
    {
        var tariff = GridTariff.Ellevio();

        Assert.AreEqual(GridTariffKind.EllevioSweden, tariff.Kind);
        Assert.AreEqual(GridTariffRegion.Sweden, tariff.Region);
        Assert.IsTrue(tariff.IsPreset);
        Assert.AreEqual("Ellevio AB", tariff.PresetOperatorName);
        Assert.AreEqual(0.0625d, tariff.FeePerKwhAt(DateTimeOffset.UtcNow), 1e-9);
        Assert.IsTrue(tariff.HasCapacityPeak);
        Assert.AreEqual(81.25d, tariff.CapacityPeak!.RatePerKw, 1e-9);
        Assert.AreEqual(3, tariff.CapacityPeak.TopPeaksCount);
        Assert.AreEqual(0.5d, tariff.CapacityPeak.NightDiscountFactor, 1e-9);
    }

    [TestMethod]
    public void CapacityPeakAveragesTheThreeHighestDistinctDaysWithNightWeighting()
    {
        var peak = CapacityPeakTariff.Ellevio2026;
        var day1 = new DateTimeOffset(2026, 1, 5, 18, 0, 0, TimeSpan.FromHours(1));
        var day2 = new DateTimeOffset(2026, 1, 6, 18, 0, 0, TimeSpan.FromHours(1));
        var day3 = new DateTimeOffset(2026, 1, 7, 18, 0, 0, TimeSpan.FromHours(1));
        var day4 = new DateTimeOffset(2026, 1, 8, 18, 0, 0, TimeSpan.FromHours(1));
        var night = new DateTimeOffset(2026, 1, 9, 23, 0, 0, TimeSpan.FromHours(1));

        var cost = peak.MonthlyCost(new[]
        {
            (day1, 10d), (day1, 9d),   // one day, highest wins
            (day2, 8d),
            (day3, 6d),
            (day4, 4d),                // outside the top three
            (night, 20d)               // 20 kW at night counts as 10
        }, Stockholm);

        // The three highest distinct days are 10 (night), 10 (day one) and 8.
        Assert.AreEqual((10d + 10d + 8d) / 3d * 81.25d, cost, 1e-9);
    }

    [TestMethod]
    public void CapacityPeakDoesNotBorrowWeeksOrInventDays()
    {
        var peak = CapacityPeakTariff.Ellevio2026;
        var at = new DateTimeOffset(2026, 1, 5, 18, 0, 0, TimeSpan.FromHours(1));

        Assert.AreEqual(0d, peak.MonthlyCost(Array.Empty<(DateTimeOffset, double)>(), Stockholm));
        Assert.AreEqual(5d * 81.25d, peak.MonthlyCost(new[] { (at, 5d) }, Stockholm), 1e-9,
            "One observed day bills that day, not a full three-day average.");
        Assert.AreEqual(0d, peak.MonthlyCost(new[] { (at, double.NaN) }, Stockholm));
        Assert.AreEqual(0d, peak.MonthlyCost(new[] { (at, -5d) }, Stockholm));
    }

    [TestMethod]
    public void NewPresetsMarkTheirMarketAndClearWhenMoved()
    {
        var radius = GridTariff.RadiusDenmark();
        Assert.AreEqual(GridTariffRegion.Denmark, radius.Region);
        Assert.AreEqual("Radius Elnet A/S", radius.PresetOperatorName);
        Assert.AreEqual("DKK", radius.CurrencyCode);
        Assert.IsTrue(radius.IsTimeVarying);

        var german = GridTariff.GermanStandard();
        Assert.AreEqual(GridTariffRegion.Germany, german.Region);
        Assert.AreEqual("€", german.Currency);
        Assert.AreEqual("EUR", german.CurrencyCode);

        var liander = GridTariff.LianderNetherlands();
        Assert.AreEqual(GridTariffRegion.Netherlands, liander.Region);
        Assert.IsFalse(liander.HasFee);

        var moved = GridTariff.Ellevio().MovedTo(GridTariffRegion.Norway);
        Assert.AreEqual(GridTariffKind.Custom, moved.Kind);
        Assert.IsFalse(moved.HasCapacityPeak);
        Assert.AreEqual(0d, moved.PeakOrePerKwh);
    }

    [TestMethod]
    public void ACustomCapacityPeakKeepsEveryFieldTheSettingsPageStores()
    {
        var peak = new CapacityPeakTariff
        {
            RatePerKw = 42.5,
            TopPeaksCount = 4,
            NightDiscountFactor = 0.75,
            NightStartHour = 23,
            NightEndHour = 5
        };
        var tariff = new GridTariff
        {
            Kind = GridTariffKind.Custom,
            Region = GridTariffRegion.Sweden,
            PeakOrePerKwh = 12.5,
            OffPeakOrePerKwh = 12.5,
            PeakMonths = GridTariff.AllMonths,
            CapacityPeak = peak
        };

        Assert.IsTrue(peak.IsUsable);
        Assert.IsTrue(tariff.HasCapacityPeak);
        Assert.AreEqual(42.5d, tariff.CapacityPeak!.RatePerKw, 1e-9);
        Assert.AreEqual(4, tariff.CapacityPeak.TopPeaksCount);
        Assert.AreEqual(0.75d, tariff.CapacityPeak.NightDiscountFactor, 1e-9);
        var at = new DateTimeOffset(2026, 1, 15, 18, 0, 0, TimeSpan.FromHours(1));
        Assert.AreEqual(8d * 42.5d, tariff.MonthlyCapacityCharge(new[] { (at, 8d) }), 1e-9);

        Assert.IsFalse(new CapacityPeakTariff { RatePerKw = 0 }.IsUsable,
            "A zero rate is no capacity fee.");
        Assert.IsFalse(new CapacityPeakTariff { RatePerKw = 10, NightStartHour = 24 }.IsUsable);
    }

    [TestMethod]
    public void ACapacityPeakIsNotChargedAgainOnEachSlot()
    {
        var start = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.FromHours(1));
        var plain = new GridTariff
        {
            Kind = GridTariffKind.Custom,
            Region = GridTariffRegion.Sweden,
            PeakOrePerKwh = 10,
            OffPeakOrePerKwh = 10,
            PeakMonths = GridTariff.AllMonths,
            PeakWeekdaysOnly = false
        };
        var withPeak = plain with { CapacityPeak = CapacityPeakTariff.Ellevio2026 };
        PlannerPriceSlot[] slots = [new(start, start.AddHours(1), 1.0)];

        var pricedPlain = PlanGridFee.Apply(slots, plain);
        var pricedPeak = PlanGridFee.Apply(slots, withPeak);

        Assert.AreEqual(1.1d, pricedPlain[0].SekPerKwh, 1e-9);
        Assert.AreEqual(pricedPlain[0].SekPerKwh, pricedPeak[0].SekPerKwh, 1e-9,
            "The monthly capacity charge is shown separately, not added per kWh.");
    }

    [TestMethod]
    public void SwedishHolidaysNameTheDaysTheGridLeavesOut()
    {
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 1, 1));
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 1, 6));
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 5, 1), "1 May is a named holiday.");
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 6, 6), "6 June is a named holiday.");
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 6, 20), "Midsummer Day 2026 is 20 June.");
        Assert.IsFalse(SwedishHolidays.IsNamedHoliday(2026, 6, 19));
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 5, 14), "Ascension Day 2026 is 14 May.");
        Assert.IsTrue(SwedishHolidays.IsNamedHoliday(2026, 4, 3), "Good Friday 2026 is 3 April.");
        Assert.IsFalse(SwedishHolidays.IsNamedHoliday(2026, 4, 4));
    }

    [TestMethod]
    public void RatePolicyAddsTheGridFeeAfterVat()
    {
        var policy = new ElectricityRatePolicy(
            ElectricityRateMode.Automatic, MarkupOrePerKwh: 10, OtherChargesOrePerKwh: 5, IncludesVAT: true);
        var tariff = GridTariff.Flat(30);
        var from = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.FromHours(1));
        var to = from.AddHours(1);

        var withoutFee = policy.RetailPrice(0.40);
        Assert.AreEqual(0.6875d, withoutFee, 1e-9);
        Assert.AreEqual(0.9875d, policy.RetailPrice(0.40, tariff, from, to), 1e-9);
        Assert.AreEqual(0.9875d * 2, policy.RetailCost(0.80, 2, tariff, from, to), 1e-9);
    }
}
