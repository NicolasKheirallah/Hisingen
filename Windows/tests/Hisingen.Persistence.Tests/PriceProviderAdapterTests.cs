using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Offline contract tests for the two energy adapters and the tariff they price against. The
/// Tibber payload comes from the sanitized macOS fixture; every other payload is a small fake,
/// delivered through a fake transport. Nothing here opens a socket or calls a live service.
/// </summary>
[TestClass]
public sealed class PriceProviderAdapterTests
{
    private const string TibberPrices = "home-assistant-tibber-prices.json";
    private const string Token = "fixture-token-not-real";
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

    private const string HomesJson =
        """{"data":{"viewer":{"homes":[{"id":"home-1","appNickname":"Home","timeZone":"Europe/Stockholm","meteringPointData":{"priceAreaCode":"SE3","gridCompany":"Vattenfall"}}]}}}""";

    private const string UpcomingJson =
        """{"data":{"viewer":{"home":{"currentSubscription":{"priceInfo":{"today":[{"total":0.62,"startsAt":"2026-11-16T02:00:00+01:00","level":"CHEAP"}],"tomorrow":[{"total":0.41,"startsAt":"2026-11-17T02:00:00+01:00","level":"NORMAL"}]}}}}}}""";

    [TestMethod]
    public void FixtureDrivenTibberParseKeepsFourQuarterHourSlotsAndTheirInstants()
    {
        var slots = TibberPriceClient.ParseHomeAssistantResponse(Text(TibberPrices));

        Assert.AreEqual(4, slots.Count);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 2, 0, 0, TimeSpan.FromHours(1)), slots[0].Start);
        Assert.AreEqual(slots[1].Start, slots[0].End);
        Assert.AreEqual(TimeSpan.FromMinutes(15), slots[0].End - slots[0].Start);
        Assert.AreEqual(TimeSpan.FromMinutes(15), slots[3].End - slots[3].Start);
        Assert.AreEqual(0.62d, slots[0].SekPerKwh, 1e-9);
        Assert.AreEqual(0.58d, slots[1].SekPerKwh, 1e-9);
        Assert.AreEqual(0.41d, slots[2].SekPerKwh, 1e-9);
        Assert.AreEqual(0.39d, slots[3].SekPerKwh, 1e-9);
        Assert.AreEqual(PriceProvenance.TibberHomeAssistant, slots[0].Source);
        Assert.IsTrue(slots.All(slot => slot.ToPlannerSlot().SekPerKwh == slot.SekPerKwh));
    }

    [TestMethod]
    public void NegativeTibberPricesArePreservedAndUnusableSlotsAreDropped()
    {
        var json =
            """{"prices":{"Home":[{"start_time":"2026-11-16T02:00:00.000+01:00","price":-0.12},"""
            + """{"start_time":"2026-11-16T02:15:00.000+01:00","price":null},"""
            + """{"start_time":"2026-11-16T02:30:00.000+01:00","price":0.44}]}}""";

        var slots = TibberPriceClient.ParseHomeAssistantResponse(json, "Home");

        Assert.AreEqual(2, slots.Count, "A null price is not a zero-price slot.");
        Assert.AreEqual(-0.12d, slots[0].SekPerKwh, 1e-9);
        Assert.AreEqual(0.44d, slots[1].SekPerKwh, 1e-9);
        Assert.IsTrue(slots.All(slot => double.IsFinite(slot.SekPerKwh)));
    }

    [TestMethod]
    public void TibberDstTransitionKeepsAbsoluteHourBoundariesAcrossTheStockholmClockChange()
    {
        var beforeJump = GridTariffZones.ResolveHour(
            new DateTimeOffset(2026, 3, 29, 0, 30, 0, TimeSpan.Zero), Stockholm);
        var afterJump = GridTariffZones.ResolveHour(
            new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero), Stockholm);

        Assert.AreEqual(1, beforeJump.Hour);
        Assert.AreEqual(3, afterJump.Hour, "02:00 local does not exist on the spring-forward day.");
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), afterJump.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 2, 0, 0, TimeSpan.Zero), afterJump.End);
        Assert.AreEqual(TimeSpan.FromHours(2), afterJump.Offset);

        var firstAutumnHour = GridTariffZones.ResolveHour(new DateTime(2026, 10, 25, 2, 0, 0), Stockholm);
        var secondAutumnHour = GridTariffZones.ResolveHour(
            new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero), Stockholm);
        Assert.IsTrue(firstAutumnHour.IsAmbiguous);
        Assert.AreEqual(new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero), firstAutumnHour.Start);
        Assert.AreEqual(TimeSpan.FromHours(2), firstAutumnHour.Offset);
        Assert.AreEqual(TimeSpan.FromHours(1), secondAutumnHour.Offset);
        Assert.AreEqual(new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero), secondAutumnHour.Start);
    }

    [TestMethod]
    public void GridTariffPresetsCarryZoneCurrencyVatAndWeightedFee()
    {
        var time = GridTariff.Vattenfall(GridTariffKind.VattenfallTime);
        Assert.AreEqual(GridTariffRegion.Sweden, time.Region);
        Assert.AreEqual("kr", time.Currency);
        Assert.AreEqual("öre", time.FeeUnit);
        Assert.AreEqual("Europe/Stockholm", time.Region.TimeZoneId());
        Assert.IsTrue(time.IsPreset);
        Assert.IsTrue(time.IsTimeVarying);
        Assert.AreEqual(1.25d, GridTariff.VatMultiplier, 1e-9);
        Assert.AreEqual(0.88125d, GridTariffVat.RetailPrice(0.4, 0.305), 1e-9);

        var elvia = GridTariff.Elvia();
        Assert.AreEqual(GridTariffRegion.Norway, elvia.Region);
        Assert.AreEqual("Europe/Oslo", elvia.Region.TimeZoneId());
        Assert.AreEqual(12, elvia.PeakMonths.Count);
        Assert.AreEqual("Elvia AS", elvia.PresetOperatorName);
        Assert.AreEqual(GridTariffZones.ZoneFor(GridTariffRegion.Norway), elvia.Zone);

        // 05:30-06:30 local on a winter weekday straddles the high-load edge: half off-peak, half peak.
        var from = new DateTimeOffset(2026, 1, 15, 4, 30, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 1, 15, 5, 30, 0, TimeSpan.Zero);
        Assert.AreEqual(0.535d, time.AverageFeePerKwh(from, to), 1e-9);
        Assert.IsFalse(time.IsPeakAt(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero)),
            "A named Swedish holiday is not a high-load day.");
        Assert.IsTrue(GridTariff.WeightedCost(new[] { (from, to, 10.0) }, time) > 0);
    }

    [TestMethod]
    public void PerificTokenMetersAndRegistersDecodeWithTolerantShapesAndLocalLabels()
    {
        var token = PerificPriceClient.ParseToken(
            """{"TokenInfo":{"Token":"fixture-token","Created":"2026-11-16T09:00:00.1234567Z","ValidTo":"2027-11-16T09:00:00.1234567Z"}}""");
        Assert.AreEqual("fixture-token", token.Token);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero), token.Created);

        var meters = PerificPriceClient.ParseMeters(
            """{"Items":[{"ItemType":"Phase","ItemId":12345,"Name":"House","TimeZone":"Europe/Stockholm"},"""
            + """{"ItemType":"Charger","ItemId":"charge-1"}]}""");
        Assert.AreEqual(1, meters.Count, "A charger is not a meter.");
        Assert.AreEqual("12345", meters[0].Id);
        Assert.AreEqual("House", meters[0].Name);
        Assert.AreEqual("Europe/Stockholm", meters[0].TimeZoneIdentifier);

        var registers = PerificPriceClient.ParseRegisters(
            """[{"ts":"2026-11-16T02:00:00.1234567","data":{"hwi":100.5,"hwo":4.5}},"""
            + """{"data":[{"ts":"2026-11-16T02:15:00","data":{"hwi":101.0,"hwo":4.5}}]}]""", Stockholm);
        Assert.AreEqual(2, registers.Count);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 2, 0, 0, TimeSpan.FromHours(1)), registers[0].At);
        Assert.AreEqual(100.5d, registers[0].ImportedKwh ?? -1, 1e-9);
        Assert.AreEqual(101.0d, registers[1].ImportedKwh ?? -1, 1e-9);
    }

    [TestMethod]
    public void PerificPricedHoursUseRegisterDeltasAndLeaveMissingDataNull()
    {
        var prices = new[]
        {
            new PriceSlot(
                new DateTimeOffset(2026, 11, 16, 2, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 11, 16, 3, 0, 0, TimeSpan.Zero),
                0.62, PriceLevel.Normal, PriceProvenance.TibberApi)
        };
        var points = new[]
        {
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 1, 15, 0, TimeSpan.Zero), 10.0, 2.0),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 1, 45, 0, TimeSpan.Zero), 11.5, 2.2),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 2, 15, 0, TimeSpan.Zero), 12.0, 2.5),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 3, 15, 0, TimeSpan.Zero), 12.5, 2.8),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 4, 15, 0, TimeSpan.Zero), null, null)
        };

        var priced = PerificPriceClient.PriceRegisters(points, prices, PriceProvenance.PerificMeter, Stockholm);

        Assert.AreEqual(4, priced.Count, "Two register readings in the same hour collapse to one hour.");
        Assert.IsNull(priced[0].ImportedKwh, "The first lifetime total is a baseline, not hourly consumption.");
        Assert.IsNull(priced[0].CostSek, "The baseline hour has no price slot.");
        Assert.AreEqual(0.5d, priced[1].ImportedKwh ?? -1, 1e-9);
        Assert.AreEqual(0.3d, priced[1].ExportedKwh ?? -1, 1e-9);
        Assert.AreEqual(0.62d, priced[1].PricePerKwh ?? -1, 1e-9);
        Assert.AreEqual(0.31d, priced[1].CostSek ?? -1, 1e-9);
        Assert.AreEqual(PriceProvenance.PerificMeter, priced[1].Source);
        Assert.IsNull(priced[2].PricePerKwh, "No slot covers this hour, so no price is invented.");
        Assert.IsNull(priced[2].CostSek);
        Assert.IsNull(priced[2].ToPlannerSlot());
        Assert.IsNull(priced[3].ImportedKwh, "A missing register stays missing.");
        Assert.IsNotNull(priced[1].ToPlannerSlot());
    }

    [TestMethod]
    public void PerificRegisterResetsAndLongGapsDoNotCreateHourlyConsumption()
    {
        var points = new[]
        {
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 0, 15, 0, TimeSpan.Zero), 10, 2),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 1, 15, 0, TimeSpan.Zero), 11, 2.5),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 2, 15, 0, TimeSpan.Zero), 0.2, 0.1),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 2, 59, 0, TimeSpan.Zero), 0.4, 0.2),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 3, 59, 0, TimeSpan.Zero), 0.7, 0.3),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 5, 0, 0, TimeSpan.Zero), 1.2, 0.5),
            new PerificRegisterPoint(new DateTimeOffset(2026, 11, 16, 6, 0, 0, TimeSpan.Zero), 1.5, 0.7)
        };
        var price = new[] { new PriceSlot(points[0].At.AddHours(-1), points[^1].At.AddHours(1),
            1, PriceLevel.Normal, PriceProvenance.TibberApi) };

        var priced = PerificPriceClient.PriceRegisters(points, price, PriceProvenance.PerificMeter, Stockholm);

        Assert.AreEqual(6, priced.Count);
        Assert.IsNull(priced[0].ImportedKwh);
        Assert.AreEqual(1d, priced[1].ImportedKwh ?? -1, 1e-9);
        Assert.IsNull(priced[2].ImportedKwh, "A register decrease indicates a reset.");
        Assert.AreEqual(0.3d, priced[3].ImportedKwh ?? -1, 1e-9);
        Assert.IsNull(priced[4].ImportedKwh, "A missing hour is not one hour of consumption.");
        Assert.AreEqual(0.3d, priced[5].ImportedKwh ?? -1, 1e-9);
    }

    [TestMethod]
    public async Task AdapterSetupsStoreOnlyApiKeyGrantsAndNeverExposeTheToken()
    {
        var tibberCredentials = new RecordingCredentialStore();
        var tibber = new TibberPriceClient(
            tibberCredentials,
            new FakePriceTransport(request => request.Body!.Contains("homes", StringComparison.Ordinal)
                ? new PriceResponse(200, HomesJson)
                : new PriceResponse(200, UpcomingJson)),
            now: () => Now);

        var setup = await tibber.SetUpAsync(Token, "tibber-account");

        Assert.AreEqual(1, setup.Homes.Count);
        Assert.AreEqual(PlannerZone.Se3, setup.Homes[0].PriceZone!.Value);
        Assert.AreEqual(1, tibberCredentials.Writes.Count);
        Assert.AreEqual(CredentialGrant.ApiKey, tibberCredentials.Writes[0].Scope.Grant);
        Assert.AreEqual(Token, tibberCredentials.Writes[0].Secret);
        Assert.IsFalse(tibber.ToString().Contains(Token, StringComparison.Ordinal));

        var perificCredentials = new RecordingCredentialStore();
        var perific = new PerificPriceClient(
            perificCredentials,
            new FakePriceTransport(request => request.Uri.AbsolutePath switch
            {
                "/createtoken" => new PriceResponse(200, """{"TokenInfo":{"Token":"perific-fixture-token"}}"""),
                "/getaccountoverview" => new PriceResponse(
                    200, """{"Items":[{"ItemType":"Phase","ItemId":"77","TimeZone":"Europe/Stockholm"}]}"""),
                _ => throw new InvalidOperationException($"Unexpected path '{request.Uri.AbsolutePath}'.")
            }),
            now: () => Now);

        var meterSetup = await perific.SetUpAsync("fixture@example.invalid", "fixture-password", "perific-account");

        Assert.AreEqual(1, meterSetup.Meters.Count);
        Assert.AreEqual("77", meterSetup.Meters[0].Id);
        Assert.AreEqual(1, perificCredentials.Writes.Count);
        Assert.AreEqual(CredentialGrant.ApiKey, perificCredentials.Writes[0].Scope.Grant);
        Assert.IsFalse(perificCredentials.Writes.Any(write =>
            write.Secret.Contains("fixture-password", StringComparison.Ordinal)));
        Assert.IsFalse(perific.ToString().Contains("perific-fixture-token", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task FetchTodayTomorrowUsesTheUpcomingQueryAndNamesItsSource()
    {
        var credentials = new RecordingCredentialStore();
        var transport = new FakePriceTransport(request => request.Body!.Contains("homes", StringComparison.Ordinal)
            ? new PriceResponse(200, HomesJson)
            : new PriceResponse(200, UpcomingJson));
        var client = new TibberPriceClient(credentials, transport, now: () => Now);
        await client.SetUpAsync(Token);

        var slots = await client.FetchTodayTomorrowAsync("home-1");

        Assert.AreEqual(2, slots.Count);
        Assert.AreEqual(0.62d, slots[0].SekPerKwh, 1e-9);
        Assert.AreEqual(PriceLevel.Cheap, slots[0].Level);
        Assert.AreEqual(PriceProvenance.TibberApi, slots[0].Source);
        Assert.IsTrue(transport.Requests.Any(request => request.Uri.AbsolutePath == "/v1-beta/gql"));
    }

    [TestMethod]
    public async Task PerificOnlyStoresAGrantAfterMeterDiscoveryAndCanRestoreIt()
    {
        var credentials = new RecordingCredentialStore();
        const string accountOverview = """{"Items":[{"ItemType":"Phase","ItemId":"77"}]}""";
        var fail = true;
        var transport = new FakePriceTransport(request => request.Uri.AbsolutePath switch
        {
            "/createtoken" => new PriceResponse(200, """{"TokenInfo":{"Token":"fixture-grant"}}"""),
            "/getaccountoverview" when fail => new PriceResponse(403, "{}"),
            "/getaccountoverview" => new PriceResponse(200, accountOverview),
            _ => throw new InvalidOperationException()
        });
        var client = new PerificPriceClient(credentials, transport);

        await Assert.ThrowsExactlyAsync<PriceProviderException>(() =>
            client.SetUpAsync("fixture@example.invalid", "fixture-password"));
        Assert.IsEmpty(credentials.Writes);
        Assert.IsFalse(client.IsConfigured);

        fail = false;
        await client.SetUpAsync("fixture@example.invalid", "fixture-password");
        var restored = await new PerificPriceClient(credentials, transport).RestoreAsync();
        Assert.AreEqual("77", restored?.Meters.Single().Id);
        Assert.AreEqual(1, credentials.Writes.Count);
        Assert.AreEqual("fixture-grant", transport.Requests.Last().Headers["X-Authorization"]);
    }

    [TestMethod]
    public void MissingTibberApiSlotsStayMissingInsteadOfBeingInterpolated()
    {
        var json = """
            {"data":{"viewer":{"home":{"currentSubscription":{"priceInfo":{"today":[
            {"total":-0.05,"startsAt":"2026-11-16T02:00:00+01:00","level":"VERY_CHEAP"},
            {"total":0.4,"startsAt":"2026-11-16T02:15:00+01:00","level":"NORMAL"}],
            "tomorrow":[{"total":null,"startsAt":"2026-11-17T02:00:00+01:00"}]}}}}}}
            """;

        var slots = TibberPriceClient.ParseApiResponse(json);

        Assert.AreEqual(2, slots.Count, "A null total is an absent slot, not a zero.");
        Assert.AreEqual(-0.05d, slots[0].SekPerKwh, 1e-9);
        Assert.AreEqual(PriceLevel.VeryCheap, slots[0].Level);
        Assert.AreEqual(PriceProvenance.TibberApi, slots[0].Source);
    }

    private static string FixtureDirectory()
    {
        var copied = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        if (Directory.Exists(copied))
        {
            return copied;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "Tests", "HisingenTests", "Fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not find Tests/HisingenTests/Fixtures from '{AppContext.BaseDirectory}'.");
    }

    private static string Text(string file)
    {
        var path = Path.Combine(FixtureDirectory(), file);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Sanitized fixture '{file}' is missing.", path);
        }

        return File.ReadAllText(path);
    }

    private sealed class RecordingCredentialStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> secrets = [];

        public List<(CredentialScope Scope, string Secret)> Writes { get; } = [];

        public void Write(CredentialScope scope, string secret)
        {
            Writes.Add((scope, secret));
            secrets[scope] = secret;
        }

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

    private sealed class FakePriceTransport : IPriceTransport
    {
        private readonly Func<PriceRequest, PriceResponse> respond;

        public FakePriceTransport(Func<PriceRequest, PriceResponse> respond)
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
