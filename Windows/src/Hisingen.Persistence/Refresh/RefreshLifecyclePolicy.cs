namespace Hisingen.Persistence.Refresh;

/// <summary>System and connectivity transitions that can change the refresh schedule.</summary>
public enum LifecycleEvent
{
    Suspend,
    Resume,
    NetworkLost,
    NetworkRestored
}

/// <summary>The work a lifecycle transition asks the scheduler to do. Each flag is optional.</summary>
public readonly record struct RefreshLifecycleDecision(
    bool CancelAttempt,
    bool ClearTimer,
    bool RequestRefresh,
    bool MarkCacheStale);

/// <summary>
/// Pure form of the rules in <see cref="RefreshScheduler"/>: sleep and network loss stop work,
/// waking and network return start it again, and an open rate-limit window defers a start.
/// </summary>
/// <remarks>
/// The state arguments describe what is observed while the event is handled, after the transition
/// itself has taken effect: a handled <see cref="LifecycleEvent.Suspend"/> is asleep, a handled
/// <see cref="LifecycleEvent.Resume"/> is awake, and likewise for connectivity. No attempt is
/// requested while that state is asleep, offline or rate-limited; a rate-limit window keeps its
/// existing deferred timer. Sleep transitions mark cached readings stale, as in
/// <see cref="VehicleRefreshCoordinator"/>, because readings from before a sleep cannot be trusted
/// after it; the host applies that through <see cref="AppLifecycleCoordinator"/>. Network transitions
/// leave the cache alone.
/// </remarks>
public static class RefreshLifecyclePolicy
{
    public static RefreshLifecycleDecision Decide(
        LifecycleEvent evt,
        bool sleeping,
        bool networkAvailable,
        bool attemptInFlight,
        bool rateLimited) => evt switch
        {
            LifecycleEvent.Suspend => new RefreshLifecycleDecision(
                CancelAttempt: attemptInFlight,
                ClearTimer: true,
                RequestRefresh: false,
                MarkCacheStale: true),

            LifecycleEvent.Resume => new RefreshLifecycleDecision(
                CancelAttempt: false,
                ClearTimer: false,
                RequestRefresh: CanRefresh(sleeping, networkAvailable, rateLimited),
                MarkCacheStale: true),

            LifecycleEvent.NetworkLost => new RefreshLifecycleDecision(
                CancelAttempt: attemptInFlight,
                ClearTimer: true,
                RequestRefresh: false,
                MarkCacheStale: false),

            LifecycleEvent.NetworkRestored => new RefreshLifecycleDecision(
                CancelAttempt: false,
                ClearTimer: false,
                RequestRefresh: CanRefresh(sleeping, networkAvailable, rateLimited),
                MarkCacheStale: false),

            _ => throw new ArgumentOutOfRangeException(nameof(evt), evt, "Unknown refresh lifecycle event.")
        };

    private static bool CanRefresh(bool sleeping, bool networkAvailable, bool rateLimited) =>
        !sleeping && networkAvailable && !rateLimited;
}
