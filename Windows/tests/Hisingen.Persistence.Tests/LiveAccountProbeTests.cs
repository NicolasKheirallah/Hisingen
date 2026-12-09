using System.Net.Http;
using System.Text;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Opt-in live probes. They read environment variables from <c>.env.secrets</c> and perform one
/// read-only sign-in/read through the production clients. Without
/// <c>HISINGEN_LIVE_PROBES=1</c> every test is inconclusive, so ordinary CI never reaches a
/// live account.
/// </summary>
[TestClass]
[TestCategory("Live")]
public sealed class LiveAccountProbeTests
{
    private const string EnableVariable = "HISINGEN_LIVE_PROBES";

    private static bool Enabled =>
        string.Equals(Environment.GetEnvironmentVariable(EnableVariable), "1", StringComparison.Ordinal);

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Missing required environment variable {name}.");

    [TestMethod]
    public async Task Polestar_password_login_discovers_the_car_and_reads_portal_telemetry()
    {
        if (!Enabled)
        {
            Assert.Inconclusive($"Set {EnableVariable}=1 to run live account probes.");
        }

        using var transport = new PolestarHttpTransport();
        var verifier = new LivePolestarVerifier(
            transport, PolestarLiveCredentials.FromEnvironment());

        var summary = await verifier.VerifyAsync(allowLive: true);

        Assert.AreEqual(1, summary.LoginCount, "The password grant should produce one consumer login.");
        Assert.IsTrue(summary.DiscoveryVehicleCount > 0, "Discovery should list at least one car.");
        Assert.IsTrue(summary.ObservedReadingCount > 0,
            $"Telemetry should carry readings; missing={summary.MissingReadings.Count}.");
    }

    [TestMethod]
    public async Task Tibber_token_lists_a_home_and_currency()
    {
        if (!Enabled)
        {
            Assert.Inconclusive($"Set {EnableVariable}=1 to run live account probes.");
        }

        var client = new TibberPriceClient(
            new InMemoryCredentialStore(), new HttpClientPriceTransport());

        var setup = await client.SetUpAsync(Required("TIBBER_ACCESS_TOKEN"));

        Assert.IsTrue(setup.Homes.Count > 0, "The token should expose at least one Tibber home.");
        Assert.IsTrue(setup.Homes.Any(home => !string.IsNullOrWhiteSpace(home.Currency)),
            "At least one home should report its currency.");

        var prices = await client.FetchTodayTomorrowAsync(setup.Homes[0].Id);
        Assert.IsTrue(prices.Count > 0, "Today/tomorrow prices should not be empty.");
        Assert.IsTrue(prices.Any(slot => slot.SekPerKwh > 0), "At least one slot should carry a price.");
    }

    [TestMethod]
    public async Task NexBlue_login_lists_the_owners_chargers()
    {
        if (!Enabled)
        {
            Assert.Inconclusive($"Set {EnableVariable}=1 to run live account probes.");
        }

        var setup = await NexBlueProvider.SignInAsync(
            new DirectChargerCredentials(
                Required("NEXBLUE_USERNAME"), Required("NEXBLUE_PASSWORD")),
            new HttpClientPriceTransport());

        Assert.IsFalse(string.IsNullOrEmpty(setup.RefreshToken), "A refresh grant should be issued.");
        Assert.IsTrue(setup.Chargers.Count > 0, "The account should list at least one charger.");

        var provider = new NexBlueProvider(new HttpClientPriceTransport(), setup.RefreshToken);
        var telemetry = await provider.TelemetryAsync(setup.Chargers[0].Id, DateTimeOffset.UtcNow);
        Assert.IsNotNull(telemetry, "The charger status read should decode a telemetry object.");
    }

    [TestMethod]
    public async Task Perific_login_lists_the_owners_meters()
    {
        if (!Enabled)
        {
            Assert.Inconclusive($"Set {EnableVariable}=1 to run live account probes.");
        }

        var client = new PerificPriceClient(
            new InMemoryCredentialStore(), new HttpClientPriceTransport());

        var setup = await client.SetUpAsync(
            Required("PERIFIC_USERNAME"), Required("PERIFIC_PASSWORD"));

        Assert.IsTrue(setup.Meters.Count > 0, "The account should list at least one meter.");

        var reading = await client.FetchLatestAsync(setup.Meters[0].Id);
        // A meter can be idle, so null is a valid answer; the read itself must complete.
        Assert.IsTrue(reading is null
            || ((reading.ImportedKwh is null or >= 0) && (reading.ExportedKwh is null or >= 0)),
            "A reported meter register must not be negative.");
    }

    private sealed class HttpClientPriceTransport : IPriceTransport, IDisposable
    {
        private readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(30) };

        public async Task<PriceResponse> SendAsync(
            PriceRequest request, CancellationToken cancellationToken)
        {
            using var message = new HttpRequestMessage(
                new HttpMethod(request.Method), request.Uri);
            foreach (var (name, value) in request.Headers)
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }

            if (request.Body is { } body)
            {
                message.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(message, cancellationToken)
                .ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            return new PriceResponse((int)response.StatusCode, text);
        }

        public void Dispose() => client.Dispose();
    }
}
