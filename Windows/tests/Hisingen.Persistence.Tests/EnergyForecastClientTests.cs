using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Solar forecast and live grid carbon: URL shape, strict decoding and the caches.</summary>
[TestClass]
public sealed class EnergyForecastClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
    private const string CarbonKey = "fixture-carbon-key-not-real";

    private const string SolarJson = """
        {"timezone":"Europe/Stockholm",
         "hourly":{"time":[1782036000,1782039600,1782043200,1782046800],
                   "shortwave_radiation":[0,120,150,300],
                   "global_tilted_irradiance":[0,140,null,320]}}
        """;

    [TestMethod]
    public void SolarUrlRoundsACoordinateAndSendsAnglesOnlyWithAnArray()
    {
        var plain = SolarForecastClient.BuildUrl(59.3293, 18.0686);
        Assert.IsNotNull(plain);
        StringAssert.Contains(plain!.AbsoluteUri, "latitude=59.33");
        StringAssert.Contains(plain.AbsoluteUri, "longitude=18.07");
        StringAssert.Contains(plain.AbsoluteUri, "hourly=shortwave_radiation");
        StringAssert.Contains(plain.AbsoluteUri, "timeformat=unixtime");
        StringAssert.Contains(plain.AbsoluteUri, "timezone=auto");
        Assert.IsFalse(plain.AbsoluteUri.Contains("tilt=", StringComparison.Ordinal));

        var withArray = SolarForecastClient.BuildUrl(59.3293, 18.0686, new SolarArray(35, 170));
        Assert.IsNotNull(withArray);
        StringAssert.Contains(withArray!.AbsoluteUri, "global_tilted_irradiance");
        StringAssert.Contains(withArray.AbsoluteUri, "tilt=35");
        StringAssert.Contains(withArray.AbsoluteUri, "azimuth=170");

        Assert.IsNull(SolarForecastClient.BuildUrl(100, 18));
        Assert.IsNull(SolarForecastClient.BuildUrl(59, 200));
    }

    [TestMethod]
    public void SolarParseStampsTheHourStartAndNeverFillsATiltedGap()
    {
        var forecast = SolarForecastClient.Parse(SolarJson);

        Assert.IsNotNull(forecast);
        Assert.AreEqual("Europe/Stockholm", forecast!.TimeZone.Id);
        Assert.AreEqual(4, forecast.Points.Count);
        var first = forecast.Points[0];
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1782036000) - TimeSpan.FromHours(1), first.Start);
        Assert.AreEqual(0d, first.WattsPerSquareMeter, 1e-9);
        Assert.AreEqual(0d, first.TiltedWattsPerSquareMeter ?? -1, 1e-9);
        Assert.AreEqual(140d, forecast.Points[1].TiltedWattsPerSquareMeter ?? -1, 1e-9);
        Assert.IsNull(forecast.Points[2].TiltedWattsPerSquareMeter,
            "A null tilted hour stays missing; it is never taken from the flat figure.");
        Assert.AreEqual(300d, forecast.Points[3].WattsPerSquareMeter, 1e-9);

        Assert.IsNull(SolarForecastClient.Parse("{}"));
        Assert.IsNull(SolarForecastClient.Parse("""{"hourly":{"time":["x"],"shortwave_radiation":[1]}}"""));
    }

    [TestMethod]
    public async Task SolarCacheServesASuccessForThirtyMinutesAndAStaleForecastAfterAFailure()
    {
        var clock = Now;
        var fail = false;
        var transport = new FakeTransport(_ => fail
            ? new PriceResponse(503, string.Empty)
            : new PriceResponse(200, SolarJson));
        var client = new SolarForecastClient(transport, () => clock);

        Assert.IsNotNull(await client.FetchAsync(59.33, 18.07));
        clock = clock.AddMinutes(10);
        Assert.IsNotNull(await client.FetchAsync(59.33, 18.07));
        Assert.AreEqual(1, transport.Requests.Count);

        clock = clock.AddMinutes(25);
        fail = true;
        var stale = await client.FetchAsync(59.33, 18.07);
        Assert.IsNotNull(stale, "A failure inside six hours keeps the last good line.");
        Assert.AreEqual(4, stale!.Points.Count);
        Assert.AreEqual(2, transport.Requests.Count);

        clock = clock.AddMinutes(1);
        var cachedFailure = await client.FetchAsync(59.33, 18.07);
        Assert.IsNotNull(cachedFailure);
        Assert.AreEqual(2, transport.Requests.Count, "A failure is remembered for five minutes.");
    }

    [TestMethod]
    public void CarbonZonesMapTheSwedishAndEuropeanMarkets()
    {
        Assert.AreEqual("SE-SE1", ElectricityMapsClient.ZoneId(PlannerZone.Se1));
        Assert.AreEqual("SE-SE3", ElectricityMapsClient.ZoneId(PlannerZone.Se3));
        Assert.AreEqual("NO-NO5", ElectricityMapsClient.ZoneId(EuropeanSpotZone.No5));
        Assert.AreEqual("DK-DK2", ElectricityMapsClient.ZoneId(EuropeanSpotZone.Dk2));
        Assert.AreEqual("DE", ElectricityMapsClient.ZoneId(EuropeanSpotZone.DeLu));
        Assert.AreEqual("SE-SE2", ElectricityMapsClient.ZoneId(true, PlannerZone.Se2, null));
        Assert.AreEqual("FI", ElectricityMapsClient.ZoneId(false, PlannerZone.Se3, EuropeanSpotZone.Fi));
        Assert.IsNull(ElectricityMapsClient.ZoneId(false, PlannerZone.Se3, null),
            "A non-Swedish market with no European zone must not request Swedish carbon.");
    }

    [TestMethod]
    public void CarbonParseNeedsAFiniteNonNegativeIntensity()
    {
        var reading = ElectricityMapsClient.Parse(
            """{"zone":"SE-SE3","carbonIntensity":42.5,"updatedAt":"2026-06-20T12:00:00Z"}""",
            "SE-SE3");
        Assert.IsNotNull(reading);
        Assert.AreEqual(42.5, reading!.GramsCO2PerKwh, 1e-9);
        Assert.AreEqual(GridCarbonBand.VeryLow, reading.Band);
        Assert.AreEqual(new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero), reading.ObservedAt);
        Assert.AreEqual(GridCarbonReading.ElectricityMapsSource, reading.Source);

        Assert.IsNull(ElectricityMapsClient.Parse("""{"zone":"SE-SE3"}""", "SE-SE3"));
        Assert.IsNull(ElectricityMapsClient.Parse(
            """{"zone":"SE-SE3","carbonIntensity":-1}""", "SE-SE3"));
        Assert.IsNull(ElectricityMapsClient.Parse("not json", "SE-SE3"));
    }

    [TestMethod]
    public async Task CarbonSendsTheTokenInItsOwnHeaderAndCachesHitAndMiss()
    {
        var clock = Now;
        var transport = new FakeTransport(_ => new PriceResponse(200,
            """{"zone":"SE-SE3","carbonIntensity":125,"datetime":"2026-06-20T11:00:00Z"}"""));
        var client = new ElectricityMapsClient(transport, () => clock);

        var reading = await client.FetchAsync(PlannerZone.Se3, CarbonKey);
        Assert.IsNotNull(reading);
        Assert.AreEqual(125d, reading!.GramsCO2PerKwh, 1e-9);
        Assert.AreEqual(GridCarbonBand.Low, reading.Band);
        Assert.AreEqual(CarbonKey, transport.Requests.Single().Headers["auth-token"]);
        Assert.IsFalse(transport.Requests.Single().Uri.Query.Contains(CarbonKey, StringComparison.Ordinal),
            "The key never travels in the query.");

        clock = clock.AddMinutes(10);
        await client.FetchAsync(PlannerZone.Se3, CarbonKey);
        Assert.AreEqual(1, transport.Requests.Count);

        clock = clock.AddMinutes(10);
        await client.FetchAsync(PlannerZone.Se3, CarbonKey);
        Assert.AreEqual(2, transport.Requests.Count);

        var rejected = new FakeTransport(_ => new PriceResponse(401, "{}"));
        var missClient = new ElectricityMapsClient(rejected, () => clock);
        Assert.IsNull(await missClient.FetchAsync(PlannerZone.Se3, CarbonKey));
        clock = clock.AddMinutes(1);
        Assert.IsNull(await missClient.FetchAsync(PlannerZone.Se3, CarbonKey));
        Assert.AreEqual(1, rejected.Requests.Count, "A failed key is not retried on every redraw.");
    }

    private sealed class FakeTransport : IPriceTransport
    {
        private readonly Func<PriceRequest, PriceResponse> respond;

        public FakeTransport(Func<PriceRequest, PriceResponse> respond)
        {
            this.respond = respond;
        }

        public List<PriceRequest> Requests { get; } = [];

        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
