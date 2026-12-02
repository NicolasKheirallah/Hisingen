using System.Text.Json;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TokenPersistenceHardeningTests
{
    [TestMethod]
    public async Task AFailedProtectedRotationIsExposedAsUnstored()
    {
        var fail = true;
        var persisted = new List<string>();
        var lifecycle = new TokenLifecycle(
            new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero),
            token =>
            {
                if (fail)
                {
                    throw new IOException("store unavailable");
                }

                persisted.Add(token);
            });

        var outcome = await lifecycle.Refresh(
            TokenLifecycle.Reason.RenewalWindow,
            DateTimeOffset.UtcNow,
            () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("access-1", "refresh-1", 3600)));

        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, outcome);
        Assert.AreEqual(TokenLifecycle.PersistenceState.Unstored, lifecycle.RefreshPersistence);
        Assert.IsTrue(lifecycle.HasUnstoredRefreshToken);
        Assert.AreEqual("refresh-1", lifecycle.RefreshToken);

        fail = false;
        _ = await lifecycle.Refresh(
            TokenLifecycle.Reason.ServerRefused,
            DateTimeOffset.UtcNow.AddSeconds(1),
            () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("access-2", "refresh-2", 3600)),
            rejectedToken: "access-1");

        CollectionAssert.Contains(persisted, "refresh-2");
        Assert.IsFalse(lifecycle.HasUnstoredRefreshToken);
        Assert.AreEqual(TokenLifecycle.PersistenceState.Durable, lifecycle.RefreshPersistence);
    }

    [TestMethod]
    public async Task PolestarExposesARotationTheProtectedStoreRefused()
    {
        var store = new FailingStore(
            new CredentialScope("polestar", "account", CredentialGrant.Read), "old-refresh");
        var provider = new PolestarProvider(
            new FixedPolestarTransport(),
            store,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)),
            () => DateTimeOffset.UtcNow);

        _ = await provider.DiscoverAsync("account");
        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Read));
        Assert.AreEqual("old-refresh", store.Read(
            new CredentialScope("polestar", "account", CredentialGrant.Read)));
        Assert.AreEqual(1, store.WriteAttempts);
    }

    [TestMethod]
    public async Task VolvoExposesARotationTheProtectedStoreRefused()
    {
        var store = new FailingStore(
            new CredentialScope("volvo", "account", CredentialGrant.Read), "old-refresh");
        var provider = new VolvoProvider(
            new FixedVolvoTransport(),
            store,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)),
            () => DateTimeOffset.UtcNow);

        _ = await provider.DiscoverAsync(new VolvoRequestScope("account"));
        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Read));
        Assert.AreEqual("old-refresh", store.Read(
            new CredentialScope("volvo", "account", CredentialGrant.Read)));
        Assert.AreEqual(1, store.WriteAttempts);
    }

    [TestMethod]
    public async Task UnstoredPolestarGrantsCannotReachACommandSink()
    {
        var store = new FailingStore();
        store.Seed(new CredentialScope("polestar", "account", CredentialGrant.Read), "read-refresh");
        store.Seed(new CredentialScope("polestar", "account", CredentialGrant.Write), "write-refresh");
        var provider = new PolestarProvider(
            new FixedPolestarTransport(),
            store,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)),
            () => DateTimeOffset.UtcNow);

        await Assert.ThrowsExactlyAsync<PolestarProviderException>(() =>
            provider.CommandTokensAsync("account", needsCommandClient: true));
        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Read));
        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Write));
    }

    [TestMethod]
    public async Task FailedVolvoCommandGrantRotationIsDefiniteAndNeverUsesRetiredCredential()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var scope = new TripHistoryScope("volvo", "account", "YV1TEST0000000001");
        var store = new FailingStore();
        store.Seed(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Identity),
            "subject");
        store.Seed(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Write),
            JsonSerializer.Serialize(new
            {
                RefreshToken = "old-command-refresh",
                Subject = "subject",
                Scopes = new[] { "conve:lock" }
            }));
        var tokens = new TokenLifecycle(
            new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("read-access", "read-refresh", 3600), now);
        var transport = new RotatingVolvoCommandTransport();
        var provider = new VolvoProvider(transport, store, tokens, () => now);
        var sink = provider.CreateCommandSink();

        var first = await sink.SendAsync(
            CommandCase.Lock, scope, new Dictionary<string, string>(),
            CredentialGrant.Write, CancellationToken.None);
        var retry = await sink.SendAsync(
            CommandCase.Lock, scope, new Dictionary<string, string>(),
            CredentialGrant.Write, CancellationToken.None);

        Assert.IsFalse(first.Accepted);
        Assert.IsNull(first.RemoteReceipt);
        Assert.AreEqual("credential_preparation_failed", first.Error);
        Assert.IsFalse(retry.Accepted);
        Assert.IsNull(retry.RemoteReceipt);
        Assert.AreEqual("credential_preparation_failed", retry.Error);
        Assert.IsTrue(provider.HasUnstoredGrant("account", CredentialGrant.Write));
        Assert.IsEmpty(provider.StoredCommandScopes("account"));
        Assert.IsNull(store.Read(
            new CredentialScope("volvo", "account", CredentialGrant.Write)));
        Assert.AreEqual(1, transport.RefreshRequests);
        Assert.AreEqual(0, transport.CommandRequests);
    }

    [TestMethod]
    public async Task SignInDoesNotAdoptOrReportTokensWhenTheInitialStoreWriteFails()
    {
        const string redirect = "http://127.0.0.1:49152/callback";
        var authority = new OAuthCallbackAuthority();
        authority.RegisterRedirect("volvo", redirect);
        var store = new FailingStore();
        var coordinator = new SignInCoordinator(
            authority,
            store,
            () => DateTimeOffset.UtcNow,
            async (code, verifier, grant, cancellationToken) =>
            {
                await Task.Yield();
                return new TokenLifecycle.Grant("access", "refresh", 3600);
            });
        var started = coordinator.Begin("volvo", "account", redirect, CredentialGrant.Read);

        await Assert.ThrowsExactlyAsync<IOException>(() =>
            coordinator.CompleteAsync(
                started.Session,
                new Uri($"{redirect}?code=code&state={started.Session.State}"),
                started.Verifier));

        Assert.AreEqual(1, store.WriteAttempts);
        Assert.IsFalse(coordinator.CanRestoreSession("volvo", "account"));
    }

    private sealed class FailingStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> values = [];

        public FailingStore(CredentialScope? scope = null, string? value = null)
        {
            if (scope is { } initial)
            {
                values[initial] = value!;
            }
        }

        public int WriteAttempts { get; private set; }

        public void Seed(CredentialScope scope, string secret) => values[scope] = secret;

        public void Write(CredentialScope scope, string secret)
        {
            WriteAttempts++;
            throw new IOException("store unavailable");
        }

        public string? Read(CredentialScope scope) => values.GetValueOrDefault(scope);

        public bool Delete(CredentialScope scope) => values.Remove(scope);

        public int DeleteAccount(string provider, string accountId) =>
            0;
    }

    private sealed class FixedPolestarTransport : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri,
            IReadOnlyDictionary<string, string> headers,
            string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(PolestarHttpResponse.Json(
                200,
                uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)
                    ? """{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}"""
                    : """{"data":{"getConsumerCarsV2":[]}}"""));
    }

    private sealed class FixedVolvoTransport : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path,
            IReadOnlyDictionary<string, string> headers,
            string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(new VolvoHttpResponse(
                200,
                path == "/oauth/token"
                    ? """{"data":{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}}"""
                    : """{"data":[]}"""));
    }

    private sealed class RotatingVolvoCommandTransport : IVolvoTransport
    {
        public int RefreshRequests { get; private set; }

        public int CommandRequests { get; private set; }

        public Task<VolvoHttpResponse> SendAsync(
            string path,
            IReadOnlyDictionary<string, string> headers,
            string? body,
            CancellationToken cancellationToken)
        {
            string json;
            switch (path)
            {
                case "/command-list":
                    json = """{"data":[{"command":"lock"}]}""";
                    break;
                case "/oauth/token":
                    RefreshRequests++;
                    json = """{"access_token":"write-access","refresh_token":"new-command-refresh","expires_in":3600,"scope":"conve:lock"}""";
                    break;
                case "/oauth/userinfo":
                    json = """{"sub":"subject"}""";
                    break;
                case "/command/lock":
                    CommandRequests++;
                    json = """{"data":{"invokeStatus":"COMPLETED"}}""";
                    break;
                default:
                    throw new InvalidOperationException("Unexpected Volvo test request.");
            }

            return Task.FromResult(new VolvoHttpResponse(200, json));
        }
    }
}
