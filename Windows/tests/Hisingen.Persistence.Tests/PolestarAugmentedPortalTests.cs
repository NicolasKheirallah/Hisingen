using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PolestarAugmentedPortalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task AugmentedDiscoveryMintsAPortalTokenSeparateFromTheConsumerGrant()
    {
        var transport = new PortalFake();
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("consumer-token", "consumer-refresh", 3600), Now);
        var provider = new PolestarProvider(transport, new InMemoryCredentialStore(), tokens,
            () => Now, PolestarMode.Augmented);

        var discovery = await provider.DiscoverAsync("account-1");

        Assert.AreEqual(1, transport.Calls.Count(call => call.Path.EndsWith("v1/vehicles")));
        var portal = transport.Calls.Single(call => call.Path.EndsWith("v1/vehicles"));
        Assert.AreEqual("Bearer portal-token", portal.Authorization);
        var consumer = transport.Calls.Single(call => call.Path.EndsWith("/mystar-v2/"));
        Assert.AreEqual("Bearer consumer-token", consumer.Authorization);
        Assert.AreEqual(1, transport.PortalTokenRequests);
        Assert.IsTrue(discovery.Cars.Any(car => car.Vin.Value == "PORTALVIN"));
        Assert.IsTrue(discovery.Cars.Any(car => car.Vin.Value == "CONSUMERVIN"));
    }

    [TestMethod]
    public async Task AugmentedDiscoveryStillListsPortalCarsWithoutAConsumerSession()
    {
        var transport = new PortalFake();
        var provider = new PolestarProvider(transport, new InMemoryCredentialStore(),
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
            () => Now, PolestarMode.Augmented);

        var discovery = await provider.DiscoverAsync("account-1");

        Assert.IsTrue(discovery.Cars.Any(car => car.Vin.Value == "PORTALVIN"));
        Assert.IsTrue(discovery.Warnings.Contains("consumer-session-required"));
    }

    private sealed class PortalFake : IPolestarTransport
    {
        public bool SupportsPortalTokens => true;

        public int PortalTokenRequests { get; private set; }

        public List<(string Path, string? Authorization)> Calls { get; } = [];

        public Task<TokenLifecycle.Grant> RequestPortalTokenAsync(CancellationToken cancellationToken)
        {
            PortalTokenRequests++;
            return Task.FromResult(new TokenLifecycle.Grant("portal-token", "portal-refresh", 3600));
        }

        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            headers.TryGetValue("authorization", out var authorization);
            Calls.Add((uri.AbsolutePath, authorization));
            if (uri.AbsolutePath.EndsWith("v1/vehicles", StringComparison.Ordinal))
            {
                return Task.FromResult(PolestarHttpResponse.Json(200,
                    """{"data":["PORTALVIN"]}"""));
            }

            return Task.FromResult(PolestarHttpResponse.Json(200,
                """{"data":{"getConsumerCarsV2":[{"vin":"CONSUMERVIN","modelName":"Polestar 2"}]}}"""));
        }
    }
}
