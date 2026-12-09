using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The Perific caller the supplier card now uses: its register hours are priced from a real series
/// and summed without turning a missing price into a cheaper total.
/// </summary>
[TestClass]
public sealed class PerificPriceCallerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    private const string RegisterJson = """
        [
          {"ts":"2026-11-16T00:15:00","data":{"hwi":100.0,"hwo":10.0}},
          {"ts":"2026-11-16T01:15:00","data":{"hwi":101.5,"hwo":10.4}},
          {"ts":"2026-11-16T02:15:00","data":{"hwi":103.0,"hwo":10.8}},
          {"ts":"2026-11-16T03:15:00","data":{"hwi":104.0,"hwo":11.0}}
        ]
        """;

    [TestMethod]
    public void SummaryAddsPricedHoursAndClearsTheCostWhenAPriceIsMissing()
    {
        var start = new DateTimeOffset(2026, 11, 16, 1, 0, 0, TimeSpan.Zero);
        var priced = new[]
        {
            new PerificPricedHour(start, start.AddHours(1), 2.0, 0.1, 0.5, 1.0, "x"),
            new PerificPricedHour(start.AddHours(1), start.AddHours(2), 3.0, 0.2, 0.6, 1.8, "x")
        };

        var summary = PerificPriceSummaryExtensions.Summarize(priced);

        Assert.AreEqual(2, summary.MeteredHours);
        Assert.AreEqual(0, summary.MissingPriceHours);
        Assert.AreEqual(5.0, summary.ImportedKwh, 1e-9);
        Assert.AreEqual(0.3, summary.ExportedKwh, 1e-9);
        Assert.AreEqual(2.8, summary.CostSek ?? -1, 1e-9);
        Assert.IsTrue(summary.HasCost);
        Assert.AreEqual("SEK", summary.Currency);

        var incomplete = priced.Append(new PerificPricedHour(
            start.AddHours(2), start.AddHours(3), 1.0, null, null, null, "x"));
        var missing = PerificPriceSummaryExtensions.Summarize(incomplete);

        Assert.AreEqual(6.0, missing.ImportedKwh, 1e-9);
        Assert.AreEqual(1, missing.MissingPriceHours);
        Assert.IsNull(missing.CostSek, "One unpriced imported hour makes the day's cost unknown.");
        Assert.IsFalse(missing.HasCost);
    }

    [TestMethod]
    public void SummaryIgnoresHoursWithNoReadingAndNoPositiveImport()
    {
        var start = new DateTimeOffset(2026, 11, 16, 1, 0, 0, TimeSpan.Zero);
        var summary = PerificPriceSummaryExtensions.Summarize(new[]
        {
            new PerificPricedHour(start, start.AddHours(1), null, null, 0.5, null, "x"),
            new PerificPricedHour(start.AddHours(1), start.AddHours(1), 4, null, 0.5, 2, "x"),
            new PerificPricedHour(start.AddHours(2), start.AddHours(3), 0, 1.5, 0.5, 0, "x")
        });

        Assert.AreEqual(1, summary.MeteredHours);
        Assert.AreEqual(0, summary.ImportedKwh, 1e-9);
        Assert.AreEqual(1.5, summary.ExportedKwh, 1e-9);
        Assert.AreEqual(0, summary.CostSek ?? -1, 1e-9);
        Assert.IsFalse(summary.HasEnergy, "Export alone is not imported energy.");
    }

    [TestMethod]
    public async Task FetchTodayTomorrowCallsTheRegisterEndpointAndPricesTheHours()
    {
        var credentials = new InMemoryCredentialStore();
        var transport = new FakeTransport();
        transport.Set("/createtoken", """{"TokenInfo":{"Token":"fixture-perific-token"}}""");
        transport.Set("/getaccountoverview",
            """{"Items":[{"ItemType":"Phase","ItemId":"77","TimeZone":"Europe/Stockholm"}]}""");
        transport.Set("/getphasedata", RegisterJson);
        var client = new PerificPriceClient(credentials, transport, now: () => Now);
        await client.SetUpAsync("fixture@example.invalid", "fixture-password");
        var prices = new[]
        {
            new PriceSlot(new DateTimeOffset(2026, 11, 15, 22, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 11, 16, 4, 0, 0, TimeSpan.Zero), 0.5, null, "fixture")
        };

        var hours = await client.FetchTodayTomorrowAsync("77", prices);

        Assert.IsTrue(hours.Count >= 2);
        var priced = hours.Where(hour => hour.ImportedKwh is > 0).ToArray();
        Assert.IsNotEmpty(priced, "The register deltas are priced from the supplied series.");
        Assert.IsTrue(priced.All(hour => hour.CostSek is > 0));
        var request = transport.Requests.Single(item => item.Uri.AbsolutePath == "/getphasedata");
        StringAssert.Contains(request.Body!, "\"itemId\":77");
        StringAssert.Contains(request.Body!, "startTime");
        StringAssert.Contains(request.Body!, "endTime");
        Assert.AreEqual("fixture-perific-token", request.Headers["X-Authorization"]);
    }

    [TestMethod]
    public void PriceSlotFeeHelpersNeverAddTheFeeTwiceOrToANonFiniteSlot()
    {
        var start = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.FromHours(1));
        var slots = new[]
        {
            new PriceSlot(start, start.AddHours(1), 1.0, PriceLevel.Normal, "x"),
            new PriceSlot(start.AddHours(1), start.AddHours(2), double.NaN, null, "x")
        };

        var flat = PriceSlots.AddFlatFee(slots, 25);
        Assert.AreEqual(1.25, flat[0].SekPerKwh, 1e-9);
        Assert.AreEqual(1, flat.Count, "A non-finite slot is dropped, not priced.");
        Assert.AreEqual(1.0, slots[0].SekPerKwh, 1e-12);

        var tariff = GridTariff.Vattenfall(GridTariffKind.VattenfallTime);
        var priced = PriceSlots.AddFee(new[]
        {
            new PriceSlot(new DateTimeOffset(2026, 1, 15, 4, 30, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 15, 5, 30, 0, TimeSpan.Zero), 1.0, null, "x")
        }, tariff);
        Assert.AreEqual(1.535, priced[0].SekPerKwh, 1e-9);
        Assert.AreEqual(1.0, PriceSlots.AddFlatFee(new[]
        {
            new PriceSlot(start, start.AddHours(1), 1.0, null, "x")
        }, 0)[0].SekPerKwh, 1e-9, "A zero fee changes nothing.");
    }

    private sealed class FakeTransport : IPriceTransport
    {
        private readonly Dictionary<string, string> routes = new(StringComparer.Ordinal);

        public List<PriceRequest> Requests { get; } = [];

        public void Set(string path, string body) => routes[path] = body;

        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(routes.TryGetValue(request.Uri.AbsolutePath, out var body)
                ? new PriceResponse(200, body)
                : new PriceResponse(404, "{}"));
        }
    }
}
