using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Regression tests for price gaps and per-hour meter cost (BUG-19, BUG-21). Offline only: every
/// payload is a small fake delivered through a fake transport.
/// </summary>
[TestClass]
public sealed class PriceBugFixTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

    [TestMethod]
    public void MissingTibberSlotStaysAGapInsteadOfInheritingThePreviousPrice()
    {
        var slots = TibberPriceClient.ParseHomeAssistantResponse(
            TibberJson(("2026-11-16T02:00:00.000+01:00", 0.62),
                ("2026-11-16T02:15:00.000+01:00", 0.58),
                ("2026-11-16T02:45:00.000+01:00", 0.41)),
            "Home");

        Assert.AreEqual(3, slots.Count);
        Assert.AreEqual(Local(2, 30), slots[1].End, "A slot lasts one step; it does not stretch over the missing slot.");
        Assert.AreEqual(0.58d, PriceSlots.PriceAt(slots, Local(2, 20)) ?? -1, 1e-9);
        Assert.IsNull(PriceSlots.PriceAt(slots, Local(2, 30)), "The 02:30 slot is missing, so its price is unknown.");
        Assert.IsNull(PriceSlots.PriceAt(slots, Local(2, 40)));
        Assert.AreEqual(0.41d, PriceSlots.PriceAt(slots, Local(2, 50)) ?? -1, 1e-9);
    }

    [TestMethod]
    public void PlannerDoesNotChargeAcrossAMissingTibberSlot()
    {
        // 01:00 UTC is 02:00 local, so the first reported slot is the current one; the planner
        // must not invent a price when no current slot is reported.
        var now = new DateTimeOffset(2026, 11, 16, 1, 0, 0, TimeSpan.Zero);
        var withGap = TibberPriceClient.ParseHomeAssistantResponse(
                TibberJson(("2026-11-16T02:00:00.000+01:00", 0.10),
                    ("2026-11-16T02:15:00.000+01:00", 0.10),
                    ("2026-11-16T02:45:00.000+01:00", 0.10)),
                "Home")
            .Select(slot => slot.ToPlannerSlot())
            .ToArray();
        var complete = TibberPriceClient.ParseHomeAssistantResponse(
                TibberJson(("2026-11-16T02:00:00.000+01:00", 0.10),
                    ("2026-11-16T02:15:00.000+01:00", 0.10),
                    ("2026-11-16T02:30:00.000+01:00", 0.10),
                    ("2026-11-16T02:45:00.000+01:00", 0.10)),
                "Home")
            .Select(slot => slot.ToPlannerSlot())
            .ToArray();

        // Three kWh at 3 kW needs one whole hour, which a 30-minute gap cannot deliver.
        Assert.IsNull(ChargingPlanner.CheapestWindow(withGap, now, 3, 3, TimeSpan.FromMinutes(15)));
        Assert.IsNotNull(ChargingPlanner.CheapestWindow(complete, now, 3, 3, TimeSpan.FromMinutes(15)));
    }

    [TestMethod]
    public void HourCostIsThePriceTimesTheHoursUseNotTheLifetimeRegister()
    {
        var prices = new[] { Slot(Utc(1, 0), Utc(2, 0), 0.62) };
        var points = new[]
        {
            new PerificRegisterPoint(Utc(0, 30), 10.0, 2.0),
            new PerificRegisterPoint(Utc(1, 45), 11.5, 2.2)
        };

        var priced = PerificPriceClient.PriceRegisters(points, prices, PriceProvenance.PerificMeter, Stockholm);

        Assert.AreEqual(2, priced.Count);
        Assert.AreEqual(0.93d, priced[1].CostSek ?? -1, 1e-9, "0.62 SEK/kWh times the 1.5 kWh used in the hour.");
        Assert.AreEqual(1.5d, priced[1].ImportedKwh ?? -1, 1e-9, "The hour's use is the change in the cumulative register.");
        Assert.AreEqual(0.2d, priced[1].ExportedKwh ?? -1, 1e-9);
        Assert.IsNull(priced[0].CostSek, "The first hour has no price slot.");
    }

    [TestMethod]
    public void HourWithoutAPreviousHourReadingHasUnknownCost()
    {
        var prices = new[] { Slot(Utc(1, 0), Utc(2, 0), 0.62) };
        var points = new[] { new PerificRegisterPoint(Utc(1, 45), 11.5, 2.2) };

        var priced = PerificPriceClient.PriceRegisters(points, prices, PriceProvenance.PerificMeter, Stockholm);

        Assert.AreEqual(1, priced.Count);
        Assert.IsNull(priced[0].CostSek, "Without the previous register the hour's use is unknown.");
    }

    [TestMethod]
    public void PreviousHourWithoutARegisterValueHasUnknownCost()
    {
        var prices = new[] { Slot(Utc(1, 0), Utc(2, 0), 0.62) };
        var points = new[]
        {
            new PerificRegisterPoint(Utc(0, 30), null, null),
            new PerificRegisterPoint(Utc(1, 45), 11.5, 2.2)
        };

        var priced = PerificPriceClient.PriceRegisters(points, prices, PriceProvenance.PerificMeter, Stockholm);

        Assert.IsNull(priced[1].CostSek);
    }

    [TestMethod]
    public void MeterResetGivesUnknownCostNotANegativeOne()
    {
        var prices = new[] { Slot(Utc(1, 0), Utc(2, 0), 0.62) };
        var points = new[]
        {
            new PerificRegisterPoint(Utc(0, 30), 500.0, 2.0),
            new PerificRegisterPoint(Utc(1, 45), 1.0, 0.1)
        };

        var priced = PerificPriceClient.PriceRegisters(points, prices, PriceProvenance.PerificMeter, Stockholm);

        Assert.IsNull(priced[1].CostSek, "A register that went down is a reset, not negative use.");
        Assert.IsNull(priced[1].ImportedKwh, "A reset leaves the hour's use unknown.");
        Assert.IsNull(priced[1].ExportedKwh);
    }

    [TestMethod]
    public async Task FirstHourOfAFetchedWindowIsPricedFromTheRegisterBeforeIt()
    {
        var transport = new ScriptedPriceTransport(request => request.Uri.AbsolutePath switch
        {
            "/createtoken" => new PriceResponse(200, """{"TokenInfo":{"Token":"fixture-token-not-real"}}"""),
            "/getaccountoverview" => new PriceResponse(
                200, """{"Items":[{"ItemType":"Phase","ItemId":"77","TimeZone":"Europe/Stockholm"}]}"""),
            "/getphasedata" => new PriceResponse(
                200,
                """[{"ts":"2026-11-16T01:30:00","data":{"hwi":10.0,"hwo":1.0}},"""
                + """{"ts":"2026-11-16T02:30:00","data":{"hwi":11.5,"hwo":1.0}}]"""),
            _ => throw new InvalidOperationException($"Unexpected path '{request.Uri.AbsolutePath}'.")
        });
        var client = new PerificPriceClient(new MemoryCredentialStore(), transport, now: () => Now);
        await client.SetUpAsync("fixture@example.invalid", "fixture-password", "perific-account");

        var from = Utc(1, 0);
        var to = Utc(3, 0);
        var prices = new[] { Slot(Utc(1, 0), Utc(2, 0), 0.62) };
        var hours = await client.FetchTodayTomorrowAsync("77", from, to, prices, "Europe/Stockholm");

        var registerRequest = transport.Requests.Single(request => request.Uri.AbsolutePath == "/getphasedata");
        StringAssert.Contains(registerRequest.Body, "2026-11-16T00:00:00", "The window is fetched one hour earlier.");
        Assert.IsTrue(hours.All(hour => hour.End > from), "The earlier hour is not part of the result.");
        Assert.AreEqual(0.93d, hours.Single(hour => hour.Start == from).CostSek ?? -1, 1e-9);
    }

    private static DateTimeOffset Local(int hour, int minute) =>
        new(2026, 11, 16, hour, minute, 0, TimeSpan.FromHours(1));

    private static DateTimeOffset Utc(int hour, int minute) =>
        new(2026, 11, 16, hour, minute, 0, TimeSpan.Zero);

    private static PriceSlot Slot(DateTimeOffset start, DateTimeOffset end, double price) =>
        new(start, end, price, PriceLevel.Normal, PriceProvenance.TibberApi);

    private static string TibberJson(params (string Time, double Price)[] slots)
    {
        var entries = slots.Select(slot =>
            $"{{\"start_time\":\"{slot.Time}\",\"price\":{slot.Price.ToString(CultureInfo.InvariantCulture)}}}");
        return "{\"prices\":{\"Home\":[" + string.Join(",", entries) + "]}}";
    }

    private sealed class MemoryCredentialStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> secrets = [];

        public void Write(CredentialScope scope, string secret) => secrets[scope] = secret;

        public string? Read(CredentialScope scope) => secrets.GetValueOrDefault(scope);

        public bool Delete(CredentialScope scope) => secrets.Remove(scope);

        public int DeleteAccount(string provider, string accountId)
        {
            var matching = secrets.Keys
                .Where(scope => scope.Provider == provider && scope.AccountId == accountId)
                .ToArray();
            foreach (var scope in matching)
            {
                secrets.Remove(scope);
            }

            return matching.Length;
        }
    }

    private sealed class ScriptedPriceTransport : IPriceTransport
    {
        private readonly Func<PriceRequest, PriceResponse> respond;

        public ScriptedPriceTransport(Func<PriceRequest, PriceResponse> respond)
        {
            this.respond = respond ?? throw new ArgumentNullException(nameof(respond));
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
