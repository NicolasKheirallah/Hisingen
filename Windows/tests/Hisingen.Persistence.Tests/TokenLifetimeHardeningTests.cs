using System.Net;
using System.Text.Json;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TokenLifetimeHardeningTests
{
    private static readonly string[] InvalidLifetimeResponses =
    [
        """{"access_token":"access"}""",
        """{"access_token":"access","expires_in":null}""",
        """{"access_token":"access","expires_in":"3600"}""",
        """{"access_token":"access","expires_in":0}""",
        """{"access_token":"access","expires_in":-1}""",
        """{"access_token":"access","expires_in":31536001}""",
        """{"access_token":"access","expires_in":1e309}""",
        """{"access_token":"access","expires_in":NaN}"""
    ];

    [TestMethod]
    public async Task PolestarHttpTokenResponsesRejectEveryInvalidLifetime()
    {
        foreach (var response in InvalidLifetimeResponses)
        {
            using var transport = new PolestarHttpTransport(
                new FixedHandler(() => Json(response)), TimeSpan.FromSeconds(5), Options());

            var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
                () => transport.RequestPortalTokenAsync());
            StringAssert.Contains(failure.Message, "malformed");
            Assert.IsFalse(failure.Message.Contains("access", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task PolestarProviderTokenResponsesRejectEveryInvalidLifetime()
    {
        foreach (var response in InvalidLifetimeResponses)
        {
            var credentials = new InMemoryCredentialStore();
            var provider = new PolestarProvider(
                new FixedPolestarTransport(response),
                credentials,
                Lifecycle(),
                () => DateTimeOffset.UtcNow);
            var request = provider.BeginSignIn(
                PolestarMode.Consumer, "account", PolestarFlows.WebRedirectUri, CredentialGrant.Read);

            await Assert.ThrowsExactlyAsync<PolestarProviderException>(
                () => provider.CompleteSignIn(request, new Uri(
                    $"{request.Request.RedirectUri}?code=code&state={request.Request.State}")));
            Assert.IsNull(credentials.Read(
                new CredentialScope("polestar", "account", CredentialGrant.Read)));
        }
    }

    [TestMethod]
    [DataRow(1d)]
    [DataRow(31_536_000d)]
    public async Task PolestarHttpTokenResponsesAcceptOnlyPlausibleBounds(double lifetime)
    {
        var response = JsonSerializer.Serialize(new
        {
            access_token = "access",
            refresh_token = "refresh",
            expires_in = lifetime
        });
        using var transport = new PolestarHttpTransport(
            new FixedHandler(() => Json(response)),
            TimeSpan.FromSeconds(5), Options());

        var grant = await transport.RequestPortalTokenAsync();

        Assert.AreEqual(lifetime, grant.ExpiresIn);
    }

    [TestMethod]
    public async Task TokenLifecycleRejectsMalformedProgrammaticGrantsBeforeAdoption()
    {
        foreach (var lifetime in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, 31_536_001d })
        {
            var lifecycle = Lifecycle();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => lifecycle.Refresh(
                    TokenLifecycle.Reason.RenewalWindow,
                    DateTimeOffset.UtcNow,
                    () => true,
                    () => Task.FromResult(
                        new TokenLifecycle.Grant("access", "refresh", lifetime))));
            Assert.IsNull(lifecycle.AccessToken);
            Assert.IsNull(lifecycle.RefreshToken);
        }
    }

    private static TokenLifecycle Lifecycle() =>
        new(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));

    private static PolestarLiveOptions Options() =>
        new(
            new Uri("https://polestarid.eu.polestar.com"),
            null,
            null,
            new Uri("https://pc-api.polestar.com/m2m/"),
            new Uri("https://pc-api.polestar.com/m2m/token"),
            "mobile-client",
            "portal-client",
            "portal-secret",
            null,
            PolestarFlows.WebRedirectUri);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class FixedHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response());
    }

    private sealed class FixedPolestarTransport(string tokenResponse) : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri,
            IReadOnlyDictionary<string, string> headers,
            string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(PolestarHttpResponse.Json(200, tokenResponse));
    }
}
