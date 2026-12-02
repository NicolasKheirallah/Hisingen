using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class AsyncSignInCoordinatorHardeningTests
{
    private const string Redirect = "http://127.0.0.1:49152/callback";

    [TestMethod]
    public async Task CancellationStopsTheExchangeAndCannotReplayTheConsumedCallback()
    {
        var authority = Authority();
        var store = new MemoryStore();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchanges = 0;
        var coordinator = new SignInCoordinator(
            authority,
            store,
            () => DateTimeOffset.UtcNow,
            async (code, verifier, grant, cancellationToken) =>
            {
                Interlocked.Increment(ref exchanges);
                entered.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                throw new AssertFailedException("The cancellation test should not continue.");
            });
        var started = coordinator.Begin("volvo", "account", Redirect, CredentialGrant.Read);
        using var cancellation = new CancellationTokenSource();
        var callback = Callback(started.Session.State);

        var pending = coordinator.CompleteAsync(
            started.Session, callback, started.Verifier, cancellationToken: cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => pending);
        Assert.AreEqual(0, store.Writes);
        Assert.AreEqual(0, authority.PendingCount);
        Assert.AreEqual(1, exchanges);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            coordinator.CompleteAsync(started.Session, callback, started.Verifier));
    }

    [TestMethod]
    public async Task SignOutDuringAnAsyncExchangeRejectsTheLateGrant()
    {
        var authority = Authority();
        var store = new MemoryStore();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SignInCoordinator(
            authority,
            store,
            () => DateTimeOffset.UtcNow,
            async (code, verifier, grant, cancellationToken) =>
            {
                entered.SetResult();
                return await release.Task.WaitAsync(cancellationToken);
            });
        var started = coordinator.Begin("volvo", "account", Redirect, CredentialGrant.Read);
        var pending = coordinator.CompleteAsync(
            started.Session, Callback(started.Session.State), started.Verifier);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        coordinator.SignOut("volvo", "account");
        release.SetResult(new TokenLifecycle.Grant("late-access", "late-refresh", 3600));

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => pending);
        Assert.AreEqual(0, store.Writes);
        Assert.IsFalse(coordinator.CanRestoreSession("volvo", "account"));
    }

    [TestMethod]
    public async Task ANewFlowForTheSameGrantInvalidatesTheOlderEpoch()
    {
        var exchanges = 0;
        var coordinator = new SignInCoordinator(
            Authority(),
            new MemoryStore(),
            () => DateTimeOffset.UtcNow,
            (code, verifier, grant, cancellationToken) =>
            {
                Interlocked.Increment(ref exchanges);
                return Task.FromResult(new TokenLifecycle.Grant("access", "refresh", 3600));
            });
        var first = coordinator.Begin("volvo", "account", Redirect, CredentialGrant.Read);
        var second = coordinator.Begin("volvo", "account", Redirect, CredentialGrant.Read);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            coordinator.CompleteAsync(first.Session, Callback(first.Session.State), first.Verifier));
        Assert.AreEqual(0, exchanges);

        var account = await coordinator.CompleteAsync(
            second.Session, Callback(second.Session.State), second.Verifier);
        Assert.AreEqual("account", account.AccountId);
        Assert.AreEqual(1, exchanges);
    }

    [TestMethod]
    public async Task AsyncExchangeReceivesTheBoundVerifierAndRejectsReplay()
    {
        var verifierSeen = string.Empty;
        var store = new MemoryStore();
        var coordinator = new SignInCoordinator(
            Authority(),
            store,
            () => DateTimeOffset.UtcNow,
            async (code, verifier, grant, cancellationToken) =>
            {
                await Task.Yield();
                verifierSeen = verifier;
                return new TokenLifecycle.Grant("access", "refresh", 3600);
            });
        var started = coordinator.Begin("volvo", "account", Redirect, CredentialGrant.Read);
        var callback = Callback(started.Session.State);

        await coordinator.CompleteAsync(started.Session, callback, started.Verifier);
        Assert.AreEqual(started.Verifier, verifierSeen);
        Assert.AreEqual("refresh", store.Read(
            new CredentialScope("volvo", "account", CredentialGrant.Read)));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            coordinator.CompleteAsync(started.Session, callback, started.Verifier));
        Assert.AreEqual(1, store.Writes);
    }

    [TestMethod]
    public void ARejectedAuthorizationUrlCannotLeaveABackgroundCallbackAlive()
    {
        var authority = Authority();
        var coordinator = new SignInCoordinator(
            authority,
            new MemoryStore(),
            () => DateTimeOffset.UtcNow,
            (code, verifier, grant, cancellationToken) =>
                Task.FromResult(new TokenLifecycle.Grant("access", "refresh", 3600)));

        Assert.ThrowsExactly<ArgumentException>(() => coordinator.Begin(
            "volvo",
            "account",
            Redirect,
            CredentialGrant.Read,
            extraParameters: new Dictionary<string, string> { ["code_verifier"] = "override" }));
        Assert.AreEqual(0, authority.PendingCount);
    }

    private static OAuthCallbackAuthority Authority()
    {
        var authority = new OAuthCallbackAuthority();
        authority.RegisterRedirect("volvo", Redirect);
        return authority;
    }

    private static Uri Callback(string state) =>
        new($"{Redirect}?code=code&state={state}");

    private sealed class MemoryStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> values = [];

        public int Writes { get; private set; }

        public void Write(CredentialScope scope, string secret)
        {
            values[scope] = secret;
            Writes++;
        }

        public string? Read(CredentialScope scope) => values.GetValueOrDefault(scope);

        public bool Delete(CredentialScope scope) => values.Remove(scope);

        public int DeleteAccount(string provider, string accountId)
        {
            var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
            var matches = values.Keys.Where(scope =>
                scope.Provider == identity.Provider && scope.AccountId == identity.AccountId).ToArray();
            foreach (var scope in matches)
            {
                values.Remove(scope);
            }

            return matches.Length;
        }
    }
}
