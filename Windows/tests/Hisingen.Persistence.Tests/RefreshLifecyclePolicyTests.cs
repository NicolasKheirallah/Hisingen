using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Exhaustive decision matrix for sleep and network transitions. Each row states the observed
/// state and every flag the policy must return; no timer, token or operating system call is involved.
/// </summary>
[TestClass]
public sealed class RefreshLifecyclePolicyTests
{
    [TestMethod]
    [DataRow(false, false, false, false, false, true, false, true)]
    [DataRow(false, false, false, true, false, true, false, true)]
    [DataRow(false, false, true, false, true, true, false, true)]
    [DataRow(false, false, true, true, true, true, false, true)]
    [DataRow(false, true, false, false, false, true, false, true)]
    [DataRow(false, true, false, true, false, true, false, true)]
    [DataRow(false, true, true, false, true, true, false, true)]
    [DataRow(false, true, true, true, true, true, false, true)]
    [DataRow(true, false, false, false, false, true, false, true)]
    [DataRow(true, false, false, true, false, true, false, true)]
    [DataRow(true, false, true, false, true, true, false, true)]
    [DataRow(true, false, true, true, true, true, false, true)]
    [DataRow(true, true, false, false, false, true, false, true)]
    [DataRow(true, true, false, true, false, true, false, true)]
    [DataRow(true, true, true, false, true, true, false, true)]
    [DataRow(true, true, true, true, true, true, false, true)]
    public void SuspendCancelsWorkClearsTheTimerAndMarksTheCacheStale(
        bool sleeping, bool networkAvailable, bool attemptInFlight, bool rateLimited,
        bool cancelAttempt, bool clearTimer, bool requestRefresh, bool markCacheStale) =>
        AssertDecision(
            RefreshLifecyclePolicy.Decide(
                LifecycleEvent.Suspend, sleeping, networkAvailable, attemptInFlight, rateLimited),
            cancelAttempt, clearTimer, requestRefresh, markCacheStale);

    [TestMethod]
    [DataRow(false, false, false, false, false, false, false, true)]
    [DataRow(false, false, false, true, false, false, false, true)]
    [DataRow(false, false, true, false, false, false, false, true)]
    [DataRow(false, false, true, true, false, false, false, true)]
    [DataRow(false, true, false, false, false, false, true, true)]
    [DataRow(false, true, false, true, false, false, false, true)]
    [DataRow(false, true, true, false, false, false, true, true)]
    [DataRow(false, true, true, true, false, false, false, true)]
    [DataRow(true, false, false, false, false, false, false, true)]
    [DataRow(true, false, false, true, false, false, false, true)]
    [DataRow(true, false, true, false, false, false, false, true)]
    [DataRow(true, false, true, true, false, false, false, true)]
    [DataRow(true, true, false, false, false, false, false, true)]
    [DataRow(true, true, false, true, false, false, false, true)]
    [DataRow(true, true, true, false, false, false, false, true)]
    [DataRow(true, true, true, true, false, false, false, true)]
    public void ResumeRefreshesOnlyWhenAwakeOnlineAndNotRateLimited(
        bool sleeping, bool networkAvailable, bool attemptInFlight, bool rateLimited,
        bool cancelAttempt, bool clearTimer, bool requestRefresh, bool markCacheStale) =>
        AssertDecision(
            RefreshLifecyclePolicy.Decide(
                LifecycleEvent.Resume, sleeping, networkAvailable, attemptInFlight, rateLimited),
            cancelAttempt, clearTimer, requestRefresh, markCacheStale);

    [TestMethod]
    [DataRow(false, false, false, false, false, true, false, false)]
    [DataRow(false, false, false, true, false, true, false, false)]
    [DataRow(false, false, true, false, true, true, false, false)]
    [DataRow(false, false, true, true, true, true, false, false)]
    [DataRow(false, true, false, false, false, true, false, false)]
    [DataRow(false, true, false, true, false, true, false, false)]
    [DataRow(false, true, true, false, true, true, false, false)]
    [DataRow(false, true, true, true, true, true, false, false)]
    [DataRow(true, false, false, false, false, true, false, false)]
    [DataRow(true, false, false, true, false, true, false, false)]
    [DataRow(true, false, true, false, true, true, false, false)]
    [DataRow(true, false, true, true, true, true, false, false)]
    [DataRow(true, true, false, false, false, true, false, false)]
    [DataRow(true, true, false, true, false, true, false, false)]
    [DataRow(true, true, true, false, true, true, false, false)]
    [DataRow(true, true, true, true, true, true, false, false)]
    public void NetworkLossCancelsWorkAndClearsTheTimerWithoutTouchingTheCache(
        bool sleeping, bool networkAvailable, bool attemptInFlight, bool rateLimited,
        bool cancelAttempt, bool clearTimer, bool requestRefresh, bool markCacheStale) =>
        AssertDecision(
            RefreshLifecyclePolicy.Decide(
                LifecycleEvent.NetworkLost, sleeping, networkAvailable, attemptInFlight, rateLimited),
            cancelAttempt, clearTimer, requestRefresh, markCacheStale);

    [TestMethod]
    [DataRow(false, false, false, false, false, false, false, false)]
    [DataRow(false, false, false, true, false, false, false, false)]
    [DataRow(false, false, true, false, false, false, false, false)]
    [DataRow(false, false, true, true, false, false, false, false)]
    [DataRow(false, true, false, false, false, false, true, false)]
    [DataRow(false, true, false, true, false, false, false, false)]
    [DataRow(false, true, true, false, false, false, true, false)]
    [DataRow(false, true, true, true, false, false, false, false)]
    [DataRow(true, false, false, false, false, false, false, false)]
    [DataRow(true, false, false, true, false, false, false, false)]
    [DataRow(true, false, true, false, false, false, false, false)]
    [DataRow(true, false, true, true, false, false, false, false)]
    [DataRow(true, true, false, false, false, false, false, false)]
    [DataRow(true, true, false, true, false, false, false, false)]
    [DataRow(true, true, true, false, false, false, false, false)]
    [DataRow(true, true, true, true, false, false, false, false)]
    public void NetworkReturnRefreshesOnlyWhenAwakeOnlineAndNotRateLimited(
        bool sleeping, bool networkAvailable, bool attemptInFlight, bool rateLimited,
        bool cancelAttempt, bool clearTimer, bool requestRefresh, bool markCacheStale) =>
        AssertDecision(
            RefreshLifecyclePolicy.Decide(
                LifecycleEvent.NetworkRestored, sleeping, networkAvailable, attemptInFlight, rateLimited),
            cancelAttempt, clearTimer, requestRefresh, markCacheStale);

    private static void AssertDecision(
        RefreshLifecycleDecision actual,
        bool cancelAttempt, bool clearTimer, bool requestRefresh, bool markCacheStale)
    {
        Assert.AreEqual(cancelAttempt, actual.CancelAttempt, nameof(actual.CancelAttempt));
        Assert.AreEqual(clearTimer, actual.ClearTimer, nameof(actual.ClearTimer));
        Assert.AreEqual(requestRefresh, actual.RequestRefresh, nameof(actual.RequestRefresh));
        Assert.AreEqual(markCacheStale, actual.MarkCacheStale, nameof(actual.MarkCacheStale));
    }
}
