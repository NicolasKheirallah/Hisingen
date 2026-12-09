using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class PlanGridFeeTests
{
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

    [TestMethod]
    public void FlatTariffIsAddedOnceToEachSlot()
    {
        var start = new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);
        var slots = new[]
        {
            new PlannerPriceSlot(start, start.AddHours(1), 1.5),
            new PlannerPriceSlot(start.AddHours(1), start.AddHours(2), -0.25)
        };

        var priced = PlanGridFee.Apply(slots, GridTariff.Flat(50));

        Assert.AreEqual(2, priced.Count);
        Assert.AreEqual(2.0, priced[0].SekPerKwh, 1e-9);
        Assert.AreEqual(0.25, priced[1].SekPerKwh, 1e-9);
    }

    [TestMethod]
    public void AWindowCrossingThePeakBoundaryUsesTheWeightedFee()
    {
        var from = GridTariffZones.ResolveWallTime(new DateTime(2026, 12, 9, 5, 0, 0), Stockholm);
        var to = GridTariffZones.ResolveWallTime(new DateTime(2026, 12, 9, 7, 0, 0), Stockholm);
        var tariff = new GridTariff
        {
            Kind = GridTariffKind.Custom,
            Region = GridTariffRegion.Sweden,
            PeakOrePerKwh = 100,
            OffPeakOrePerKwh = 20,
            PeakMonths = GridTariff.AllMonths,
            PeakStartHour = 6,
            PeakEndHour = 22,
            PeakWeekdaysOnly = false
        };

        var priced = PlanGridFee.Apply([new PlannerPriceSlot(from, to, 10)], tariff);

        Assert.AreEqual(10.6, priced[0].SekPerKwh, 1e-9);
    }

    [TestMethod]
    public void AFlatInstantOrAnEmptySeriesKeepsThePricesItWasGiven()
    {
        var start = new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);
        PlannerPriceSlot[] slots = [new(start, start.AddHours(1), 0.75)];

        Assert.AreSame(slots, PlanGridFee.Apply(slots, GridTariff.Flat(0)));
        Assert.AreSame(slots, PlanGridFee.Apply(slots, GridTariff.None));
        Assert.IsEmpty(PlanGridFee.Apply([], GridTariff.Flat(50)));
    }
}
