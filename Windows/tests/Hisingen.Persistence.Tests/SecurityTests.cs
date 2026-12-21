using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TokenLifecycle.Policy Policy = new(_ => TimeSpan.FromMinutes(5).TotalSeconds, TimeSpan.Zero);

    [TestMethod]
    public void CredentialsAreScopedByProviderAccountAndGrant()
    {
        var store = new InMemoryCredentialStore();
        var volvoRead = new CredentialScope("volvo", "account-1", CredentialGrant.Read);
        var volvoWrite = new CredentialScope("volvo", "account-1", CredentialGrant.Write);
        var polestarRead = new CredentialScope("polestar", "account-1", CredentialGrant.Read);
        var otherAccount = new CredentialScope("volvo", "account-2", CredentialGrant.Read);

        store.Write(volvoRead, "read-token");
        store.Write(volvoWrite, "write-token");
        store.Write(polestarRead, "polestar-token");
        store.Write(otherAccount, "other-token");

        Assert.AreEqual("read-token", store.Read(volvoRead));
        Assert.AreEqual("write-token", store.Read(volvoWrite));

        Assert.IsTrue(store.Delete(volvoWrite));
        Assert.IsNull(store.Read(volvoWrite));
        Assert.AreEqual("read-token", store.Read(volvoRead));

        Assert.AreEqual(1, store.DeleteAccount("volvo", "account-1"));
        Assert.IsNull(store.Read(volvoRead));
        Assert.AreEqual("polestar-token", store.Read(polestarRead));
        Assert.AreEqual("other-token", store.Read(otherAccount));
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void DpapiStoreRoundTripsAndPurgesAcrossScopes()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"hisingen-dpapi-{Guid.NewGuid():N}");
        try
        {
            var store = new DpapiCredentialStore(directory);
            var read = new CredentialScope("volvo", "account-1", CredentialGrant.Read);
            var write = new CredentialScope("volvo", "account-1", CredentialGrant.Write);
            store.Write(read, "read-secret");
            store.Write(write, "write-secret");

            Assert.AreEqual("read-secret", store.Read(read));
            Assert.AreEqual("write-secret", store.Read(write));
            Assert.IsTrue(store.Delete(write));
            Assert.IsNull(store.Read(write));
            Assert.AreEqual(1, store.DeleteAccount("volvo", "account-1"));
            Assert.IsNull(store.Read(read));
            Assert.IsEmpty(Directory.EnumerateFiles(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void DpapiScopesCannotCollideOnTheUnderscoreSeparator()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"hisingen-dpapi-{Guid.NewGuid():N}");
        try
        {
            var store = new DpapiCredentialStore(directory);
            var first = new CredentialScope("a", "b_c", CredentialGrant.Read);
            var second = new CredentialScope("a_b", "c", CredentialGrant.Read);
            store.Write(first, "first-secret");
            store.Write(second, "second-secret");

            Assert.AreEqual("first-secret", store.Read(first));
            Assert.AreEqual("second-secret", store.Read(second));
            Assert.AreEqual(1, store.DeleteAccount("a", "b_c"));
            Assert.IsNull(store.Read(first));
            Assert.AreEqual("second-secret", store.Read(second));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task ARestoreWithTheSameCredentialJoinsTheGrantAlreadyInFlight()
    {
        var lifecycle = new TokenLifecycle(Policy)
        {
            RefreshToken = "same-credential"
        };
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        Task<TokenLifecycle.Outcome> Refresh() =>
            lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true, async () =>
            {
                Interlocked.Increment(ref calls);
                return await release.Task;
            });

        var first = Refresh();
        await Task.Delay(30);
        lifecycle.PrepareForRestore("same-credential");
        var second = Refresh();
        release.SetResult(new TokenLifecycle.Grant("shared", "rotated", 3600));

        var outcomes = await Task.WhenAll(first, second);
        Assert.IsTrue(outcomes.All(outcome => outcome == TokenLifecycle.Outcome.Refreshed));
        Assert.AreEqual(1, calls);
        Assert.AreEqual("shared", lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task ARotatedRefreshTokenIsPersistedOnTheSuccessPath()
    {
        var persisted = new List<string>();
        var lifecycle = new TokenLifecycle(Policy, token => persisted.Add(token));
        _ = await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("a1", "r1", 3600)));
        _ = await lifecycle.Refresh(TokenLifecycle.Reason.ServerRefused, Now, () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("a2", "r2", 3600)), rejectedToken: "a1");

        CollectionAssert.Contains(persisted, "r1");
        CollectionAssert.Contains(persisted, "r2");
    }

    [TestMethod]
    public void CredentialScopeRejectsPathTraversal()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new CredentialScope("..", "account", CredentialGrant.Read));
        Assert.ThrowsExactly<ArgumentException>(() => new CredentialScope("volvo", "a/b", CredentialGrant.Read));
        Assert.ThrowsExactly<ArgumentException>(() => new CredentialScope("", "account", CredentialGrant.Read));
    }

    [TestMethod]
    public async Task ParallelCallersShareOneGrant()
    {
        var lifecycle = new TokenLifecycle(Policy);
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var tasks = Enumerable.Range(0, 3).Select(_ => lifecycle.Refresh(
            TokenLifecycle.Reason.RenewalWindow, Now, () => true, async () =>
            {
                Interlocked.Increment(ref calls);
                return await release.Task;
            })).ToArray();

        await Task.Delay(50);
        Assert.AreEqual(1, calls);
        release.SetResult(new TokenLifecycle.Grant("access-1", "refresh-1", 3600));
        var outcomes = await Task.WhenAll(tasks);
        Assert.IsTrue(outcomes.All(outcome => outcome == TokenLifecycle.Outcome.Refreshed));
        Assert.AreEqual("access-1", lifecycle.AccessToken);
        Assert.AreEqual("refresh-1", lifecycle.RefreshToken);
    }

    [TestMethod]
    public async Task ACancelledJoinerLeavesPromptlyWhileTheOwnersGrantStillCompletes()
    {
        var lifecycle = new TokenLifecycle(Policy);
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<TokenLifecycle.Grant> Grant()
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            return release.Task;
        }

        var owner = lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true, Grant);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var joinerCancellation = new CancellationTokenSource();
        var joiner = lifecycle.Refresh(
            TokenLifecycle.Reason.RenewalWindow, Now, () => true, Grant,
            cancellationToken: joinerCancellation.Token);

        joinerCancellation.Cancel();

        // The cancelled joiner observes prompt cancellation (bounded by the test
        // guard, so a regression cannot hang the suite until release) without
        // cancelling the shared flight or clearing its slot.
        OperationCanceledException? cancelled = null;
        try
        {
            await joiner.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException exception)
        {
            cancelled = exception;
        }

        Assert.IsNotNull(cancelled);
        Assert.IsFalse(owner.IsCompleted);

        // A caller arriving after the joiner left still joins the owner's flight.
        var lateJoiner = lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true, Grant);
        release.SetResult(new TokenLifecycle.Grant("access-1", "refresh-1", 3600));

        var outcomes = await Task.WhenAll(owner, lateJoiner).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(outcomes.All(outcome => outcome == TokenLifecycle.Outcome.Refreshed));
        Assert.AreEqual(1, calls);
        Assert.AreEqual("access-1", lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task ARejectedTokenAlreadyReplacedDoesNotSpendAnotherGrant()
    {
        var lifecycle = new TokenLifecycle(Policy);
        lifecycle.Adopt(new TokenLifecycle.Grant("new-access", "new-refresh", 3600), Now);
        var calls = 0;

        var outcome = await lifecycle.Refresh(TokenLifecycle.Reason.ServerRefused, Now, () => true, () =>
        {
            calls++;
            return Task.FromResult(new TokenLifecycle.Grant("bad", "bad", 1));
        }, rejectedToken: "old-access");

        Assert.AreEqual(TokenLifecycle.Outcome.NotNeeded, outcome);
        Assert.AreEqual(0, calls);
        Assert.AreEqual("new-access", lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task RotationIsAppliedInMemoryEvenWhenPersistenceFails()
    {
        var persisted = new List<string>();
        var lifecycle = new TokenLifecycle(Policy, _ => throw new IOException("store unavailable"));
        var first = await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("a1", "r1", 3600)));
        var second = await lifecycle.Refresh(TokenLifecycle.Reason.ServerRefused, Now.AddSeconds(1), () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("a2", "r2", 3600)), rejectedToken: "a1");

        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, first);
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, second);
        Assert.AreEqual("a2", lifecycle.AccessToken);
        Assert.AreEqual("r2", lifecycle.RefreshToken);
        Assert.IsEmpty(persisted);
    }

    [TestMethod]
    public async Task ADeadGrantIsTerminalAndNeverReplayed()
    {
        var lifecycle = new TokenLifecycle(Policy, isDeadGrant: exception => exception is TimeoutException);
        var outcome = await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            () => Task.FromException<TokenLifecycle.Grant>(new TimeoutException("dead")));

        Assert.AreEqual(TokenLifecycle.Outcome.DeadGrant, outcome);
        Assert.IsNull(lifecycle.AccessToken);
        Assert.IsNull(lifecycle.RefreshToken);
    }

    [TestMethod]
    public async Task AGrantFromAPreviousEpochIsNotApplied()
    {
        var lifecycle = new TokenLifecycle(Policy);
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = true;
        var task = lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => current,
            async () => await release.Task);
        await Task.Delay(50);
        current = false;
        lifecycle.Reset();
        release.SetResult(new TokenLifecycle.Grant("stale", "stale", 3600));

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await task);
        Assert.IsNull(lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task CancellingAnInFlightGrantDisposesItsSourceWithoutShieldingTheNextRefresh()
    {
        var lifecycle = new TokenLifecycle(Policy);
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var flight = lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            async () => await release.Task);
        await Task.Delay(50);

        lifecycle.CancelInFlightGrant();
        release.SetResult(new TokenLifecycle.Grant("stale", "stale-refresh", 3600));

        // The cancelled flight must fault as a plain cancellation, never as an
        // ObjectDisposedException from its source being disposed under a late Cancel.
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await flight);
        Assert.IsNull(lifecycle.AccessToken);

        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed,
            await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true,
                () => Task.FromResult(new TokenLifecycle.Grant("fresh", "fresh-refresh", 3600))));
        Assert.AreEqual("fresh", lifecycle.AccessToken);
        Assert.AreEqual("fresh-refresh", lifecycle.RefreshToken);

        // A reset racing a second flight behaves the same way.
        var secondRelease = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFlight = lifecycle.Refresh(TokenLifecycle.Reason.ServerRefused, Now.AddSeconds(1), () => true,
            async () => await secondRelease.Task, rejectedToken: "fresh");
        await Task.Delay(50);
        lifecycle.Reset();
        secondRelease.SetResult(new TokenLifecycle.Grant("stale-2", "stale-2-refresh", 3600));

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await secondFlight);
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed,
            await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now.AddSeconds(2), () => true,
                () => Task.FromResult(new TokenLifecycle.Grant("fresh-2", "fresh-2-refresh", 3600))));
        Assert.AreEqual("fresh-2", lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task AGrantInFlightDuringRestoreIsCarriedWhenTheCredentialMatches()
    {
        var lifecycle = new TokenLifecycle(Policy)
        {
            RefreshToken = "same-credential"
        };
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = true;
        var task = lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => current,
            async () => await release.Task);
        await Task.Delay(50);

        lifecycle.PrepareForRestore("same-credential");
        current = false;
        release.SetResult(new TokenLifecycle.Grant("carried", "rotated", 3600));

        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, await task);
        Assert.AreEqual("carried", lifecycle.AccessToken);
        Assert.AreEqual("rotated", lifecycle.RefreshToken);
    }

    [TestMethod]
    public async Task RenewalWindowAndMinimumRegrantIntervalAreHonoured()
    {
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(lifetime => 60, TimeSpan.FromMinutes(2)));
        lifecycle.Adopt(new TokenLifecycle.Grant("a1", "r1", 3600), Now);
        var calls = 0;
        Task<TokenLifecycle.Grant> Grant()
        {
            calls++;
            return Task.FromResult(new TokenLifecycle.Grant("a2", "r2", 3600));
        }

        // Still inside the renewal window.
        Assert.AreEqual(TokenLifecycle.Outcome.NotNeeded,
            await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now.AddMinutes(50), () => true, Grant));
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed,
            await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now.AddMinutes(60), () => true, Grant));
        Assert.AreEqual(1, calls);
        // A later burst is swallowed by the minimum regrant interval.
        Assert.AreEqual(TokenLifecycle.Outcome.NotNeeded,
            await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now.AddMinutes(61), () => true, Grant));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void ResetClearsTheSessionUnlessTokensAreExplicitlyKept()
    {
        var lifecycle = new TokenLifecycle(Policy);
        lifecycle.Adopt(new TokenLifecycle.Grant("a1", "r1", 3600), Now);
        lifecycle.Reset(keepRefreshToken: true, keepAccessToken: false);
        Assert.IsNull(lifecycle.AccessToken);
        Assert.AreEqual("r1", lifecycle.RefreshToken);

        lifecycle.Adopt(new TokenLifecycle.Grant("a2", "r2", 3600), Now);
        lifecycle.Reset();
        Assert.IsNull(lifecycle.AccessToken);
        Assert.IsNull(lifecycle.RefreshToken);
        Assert.IsNull(lifecycle.TokenExpiry);
        Assert.AreEqual(0d, lifecycle.TokenLifetime);
    }

    [TestMethod]
    public async Task AProtectedStoreLifecyclePersistsRotationsAndPurgesDeadGrants()
    {
        var store = new InMemoryCredentialStore();
        var scope = new CredentialScope("volvo", "account-1", CredentialGrant.Read);
        var lifecycle = TokenLifecycle.ForProtectedStore(
            Policy, store, scope, exception => exception is TimeoutException);

        _ = await lifecycle.Refresh(TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("a1", "r1", 3600)));
        Assert.AreEqual("r1", store.Read(scope));

        _ = await lifecycle.Refresh(TokenLifecycle.Reason.ServerRefused, Now.AddSeconds(1), () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("a2", "r2", 3600)), rejectedToken: "a1");
        Assert.AreEqual("r2", store.Read(scope));

        var outcome = await lifecycle.Refresh(TokenLifecycle.Reason.ServerRefused, Now.AddSeconds(2), () => true,
            () => Task.FromException<TokenLifecycle.Grant>(new TimeoutException("dead")), rejectedToken: "a2");
        Assert.AreEqual(TokenLifecycle.Outcome.DeadGrant, outcome);
        Assert.IsNull(store.Read(scope));
        Assert.IsNull(lifecycle.AccessToken);
        Assert.IsNull(lifecycle.RefreshToken);
    }
}
