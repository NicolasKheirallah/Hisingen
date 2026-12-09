using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The durable price series and the supplier-currency rule. The cache is a local JSON file; every
/// test uses its own temporary path and invented prices.
/// </summary>
[TestClass]
public sealed class EnergyCacheParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ASeriesIsReadOnlyForItsOwnZoneCurrencyAndToken()
    {
        var path = TempFile();
        try
        {
            var cache = new EnergyPriceCache(path, () => Now);
            var series = Series(EnergyPriceKinds.SwedishSpot, "SEK",
                EnergyPriceCache.Identity("SE3", "token-a"));

            cache.Write(series);

            var restarted = new EnergyPriceCache(path, () => Now.AddMinutes(1));
            var loaded = restarted.Read(EnergyPriceKinds.SwedishSpot,
                EnergyPriceCache.Identity("SE3", "token-a"), "SEK");
            Assert.IsNotNull(loaded);
            Assert.AreEqual(1, loaded!.Slots.Count);
            Assert.AreEqual(1.25d, loaded.Slots[0].SekPerKwh);
            Assert.IsNull(restarted.Read(EnergyPriceKinds.SwedishSpot,
                EnergyPriceCache.Identity("SE3", "token-a"), "EUR"));
            Assert.IsNull(restarted.Read(EnergyPriceKinds.SwedishSpot,
                EnergyPriceCache.Identity("SE4", "token-a"), "SEK"));
            Assert.IsNull(restarted.Read(EnergyPriceKinds.SwedishSpot,
                EnergyPriceCache.Identity("SE3", "token-b"), "SEK"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void TheServerCurrencyIsPartOfTheEuropeanIdentity()
    {
        var path = TempFile();
        try
        {
            var cache = new EnergyPriceCache(path, () => Now);
            var identity = EnergyPriceCache.Identity("DK1", "token");
            cache.Write(new EnergyPriceSeries(EnergyPriceKinds.EuropeanSpot, identity, "EUR", Now,
                [new PriceSlot(Now, Now.AddHours(1), 0.42, null, "ENTSO-E")]));

            Assert.IsNotNull(cache.Read(EnergyPriceKinds.EuropeanSpot, identity, "EUR"));
            Assert.IsNull(cache.Read(EnergyPriceKinds.EuropeanSpot, identity, "DKK"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ClearingAKindRemovesThePersistedSeries()
    {
        var path = TempFile();
        try
        {
            var cache = new EnergyPriceCache(path, () => Now);
            cache.Write(Series(EnergyPriceKinds.Tibber, "EUR",
                EnergyPriceCache.Identity("home-1", "token-a")));
            Assert.IsNotNull(cache.Read(EnergyPriceKinds.Tibber,
                EnergyPriceCache.Identity("home-1", "token-a")));

            cache.ClearKind(EnergyPriceKinds.Tibber);

            Assert.IsNull(new EnergyPriceCache(path, () => Now).Read(EnergyPriceKinds.Tibber,
                EnergyPriceCache.Identity("home-1", "token-a")));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void AnOldSeriesBackfillsButNeverCoversTheCurrentInstant()
    {
        var path = TempFile();
        try
        {
            var yesterday = Now.AddDays(-1);
            var old = new EnergyPriceSeries(EnergyPriceKinds.EuropeanSpot,
                EnergyPriceCache.Identity("DE-LU", "token"), "EUR", Now,
                [new PriceSlot(yesterday, yesterday.AddHours(1), 0.20, null, "ENTSO-E")]);
            var cache = new EnergyPriceCache(path, () => Now);
            cache.Write(old);

            var loaded = cache.Read(EnergyPriceKinds.EuropeanSpot,
                EnergyPriceCache.Identity("DE-LU", "token"), "EUR");

            Assert.IsNotNull(loaded, "A verified series may be used for backfill.");
            Assert.IsFalse(loaded!.Covers(Now));
            Assert.IsNull(ChargingPlanner.CurrentPrice(
                loaded.Slots.Select(slot => slot.ToPlannerSlot()), Now));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void SevenDayOldSeriesIsNotRestored()
    {
        var path = TempFile();
        try
        {
            var cache = new EnergyPriceCache(path, () => Now.AddDays(8));
            cache.Write(new EnergyPriceSeries(EnergyPriceKinds.SwedishSpot,
                "SE3", "SEK", Now,
                [new PriceSlot(Now.AddDays(8), Now.AddDays(8).AddHours(1), 1.0, null, "Spot")]));

            Assert.IsNull(cache.Read(EnergyPriceKinds.SwedishSpot, "SE3", "SEK"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void MalformedCacheIsIgnoredRatherThanHalfRead()
    {
        var path = TempFile();
        try
        {
            File.WriteAllText(path, "{\"version\":1,\"series\":[{\"kind\":\"tibber\"");
            var cache = new EnergyPriceCache(path, () => Now);

            Assert.IsNull(cache.Read(EnergyPriceKinds.Tibber, "anything"));
            cache.Write(Series(EnergyPriceKinds.Tibber, "SEK", "home-1"));
            Assert.IsNotNull(cache.Read(EnergyPriceKinds.Tibber, "home-1", "SEK"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void TibberNonSekSeriesIsConvertedOnlyWithAnExplicitRate()
    {
        var slots = new[]
        {
            new PriceSlot(Now, Now.AddMinutes(15), 0.20, PriceLevel.Cheap, "Tibber"),
            new PriceSlot(Now.AddMinutes(15), Now.AddMinutes(30), 0.30, PriceLevel.Normal, "Tibber")
        };

        Assert.IsTrue(EnergyCurrencyGuard.TryConvertToSek(slots, "SEK", 0, out var sek));
        Assert.AreEqual(0.20d, sek[0].SekPerKwh);

        Assert.IsFalse(EnergyCurrencyGuard.TryConvertToSek(slots, "EUR", 0, out var refused));
        Assert.IsEmpty(refused);
        Assert.IsFalse(EnergyCurrencyGuard.TryConvertToSek(slots, "EUR", -1, out _));
        Assert.IsFalse(EnergyCurrencyGuard.TryConvertToSek(slots, null, 11.5, out _));

        Assert.IsTrue(EnergyCurrencyGuard.TryConvertToSek(slots, "eur", 11.5, out var converted));
        Assert.AreEqual(2.30d, converted[0].SekPerKwh, 0.0001);
        Assert.AreEqual(3.45d, converted[1].SekPerKwh, 0.0001);
        Assert.IsTrue(EnergyCurrencyGuard.IsSek("sek"));
        Assert.IsFalse(EnergyCurrencyGuard.IsSek("eur"));
    }

    private static EnergyPriceSeries Series(string kind, string currency, string identity) => new(
        kind, identity, currency, Now,
        [new PriceSlot(Now, Now.AddMinutes(15), 1.25, PriceLevel.Normal, "Tibber")]);

    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), "hisingen-price-" + Guid.NewGuid().ToString("N") + ".json");
}
