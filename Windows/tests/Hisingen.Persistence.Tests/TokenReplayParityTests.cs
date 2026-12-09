using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// P2-59/P3-28 rotation safety: one cross-process owner per refresh token, a generation that
/// advances on every rotation, and a replay of an old token that fails closed.
/// </summary>
[TestClass]
public sealed class TokenReplayParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task AReplayedRefreshTokenReturnsDeadGrantWithoutSpendingIt()
    {
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        var first = await lifecycle.Refresh(
            TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("access-1", "refresh-1", 3600)));
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, first);

        var rotated = await lifecycle.Refresh(
            TokenLifecycle.Reason.ServerRefused, Now.AddSeconds(1), () => true,
            () => Task.FromResult(new TokenLifecycle.Grant("access-2", "refresh-2", 3600)),
            rejectedToken: "access-1");
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed, rotated);
        Assert.IsTrue(lifecycle.Generation > 0);
        Assert.IsTrue(lifecycle.IsRetired("refresh-1"));
        Assert.IsFalse(lifecycle.IsRetired("refresh-2"));

        lifecycle.RefreshToken = "refresh-1";
        var calls = 0;
        var replay = await lifecycle.Refresh(
            TokenLifecycle.Reason.ServerRefused, Now.AddSeconds(2), () => true,
            () =>
            {
                calls++;
                return Task.FromResult(new TokenLifecycle.Grant("access-3", "refresh-3", 3600));
            },
            rejectedToken: lifecycle.AccessToken);

        Assert.AreEqual(TokenLifecycle.Outcome.DeadGrant, replay);
        Assert.IsTrue(lifecycle.ReplayDetected);
        Assert.AreEqual(0, calls);
        Assert.IsNull(lifecycle.RefreshToken);
    }

    [TestMethod]
    public void PreparingAnAlreadyRotatedTokenFailsClosed()
    {
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        lifecycle.Adopt(new TokenLifecycle.Grant("access-1", "refresh-1", 3600), Now);
        lifecycle.Adopt(new TokenLifecycle.Grant("access-2", "refresh-2", 3600), Now.AddSeconds(1));

        lifecycle.PrepareForRestore("refresh-1");

        Assert.IsTrue(lifecycle.ReplayDetected);
        Assert.IsNull(lifecycle.RefreshToken);
        Assert.IsNull(lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task ASecondLifecycleCannotRotateTheSameTokenInsideTheFirstGrant()
    {
        var token = "shared-" + Guid.NewGuid().ToString("N");
        var firstStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var first = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero))
        {
            RefreshToken = token
        };
        var second = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero))
        {
            RefreshToken = token
        };

        var firstFlight = first.Refresh(
            TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            async () =>
            {
                Interlocked.Increment(ref calls);
                firstStarted.TrySetResult(true);
                await release.Task.ConfigureAwait(false);
                return new TokenLifecycle.Grant("access-1", "refresh-1", 3600);
            });
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var secondFlight = second.Refresh(
            TokenLifecycle.Reason.RenewalWindow, Now, () => true,
            () =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new TokenLifecycle.Grant("access-2", "refresh-2", 3600));
            });
        await Task.Delay(250);
        Assert.AreEqual(1, Volatile.Read(ref calls),
            "The second lifecycle entered the grant while the first held the token lock.");

        release.TrySetResult(true);
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed,
            await firstFlight.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(TokenLifecycle.Outcome.Refreshed,
            await secondFlight.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(2, Volatile.Read(ref calls));
    }
}
