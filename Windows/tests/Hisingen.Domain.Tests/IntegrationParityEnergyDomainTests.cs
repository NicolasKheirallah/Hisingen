using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class IntegrationParityEnergyDomainTests
{
    private static readonly TimeZoneInfo Stockholm =
        GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

    [TestMethod]
    public void GridWallTimesResolveBothDstTransitionsWithoutInventingOffsets()
    {
        var springGap = GridTariffZones.ResolveWallTime(
            new DateTime(2026, 3, 29, 2, 30, 0), Stockholm);
        var autumnRepeat = GridTariffZones.ResolveWallTime(
            new DateTime(2026, 10, 25, 2, 30, 0), Stockholm);

        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), springGap);
        Assert.AreEqual(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), autumnRepeat);
        Assert.AreEqual(TimeSpan.FromHours(2), autumnRepeat.Offset);
    }

    [TestMethod]
    public void WeightedTariffCostKeepsNegativePricesSeparateAndSkipsUnmeteredHours()
    {
        var tariff = GridTariff.Flat(30);
        var start = new DateTimeOffset(2026, 11, 1, 1, 0, 0, TimeSpan.Zero);

        var cost = GridTariff.WeightedCost(
        [
            (start, start.AddHours(1), 2d),
            (start.AddHours(1), start.AddHours(2), double.NaN),
            (start.AddHours(2), start.AddHours(3), -1d)
        ], tariff);

        Assert.AreEqual(0.6d, cost, 1e-9);
        Assert.IsTrue(GridTariffVat.RetailPrice(-0.2, 0.3) > 0);
        Assert.IsTrue(double.IsNaN(GridTariffVat.RetailPrice(double.NaN, 0.3)));
    }

    [TestMethod]
    public void SessionImportsRejectInvalidIntervalsAndDeduplicateOverlaps()
    {
        var at = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        var imports = new ChargingSessionImportSet();
        var invalid = NormalizedChargingSession.Estimated(
            ChargerKind.NexBlue, "charger-1", at, at, 3);
        var estimated = NormalizedChargingSession.Estimated(
            ChargerKind.NexBlue, "charger-1", at, at.AddHours(1), 4);
        var measured = NormalizedChargingSession.Measured(
            ChargerKind.NexBlue, "charger-1", at.AddMinutes(10), at.AddMinutes(50), 3);

        Assert.IsFalse(imports.Import(invalid));
        Assert.IsTrue(imports.Import(estimated));
        Assert.IsFalse(imports.Import(measured));
        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(EnergyProvenance.Measured, imports.Sessions[0].Provenance);
        Assert.AreEqual(3d, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void CliParserReportsAnUnclosedQuoteWithoutCreatingARequest()
    {
        var parsed = CliCommandTable.Parse("lock --vin \"VIN-1 --confirm");

        Assert.IsInstanceOfType<CliParseResult.Rejected>(parsed);
        StringAssert.Contains(((CliParseResult.Rejected)parsed).Message, "unmatched quote");
    }
}
