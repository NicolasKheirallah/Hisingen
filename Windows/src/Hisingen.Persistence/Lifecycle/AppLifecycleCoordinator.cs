using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Lifecycle;

/// <summary>
/// The refresh operations an application lifecycle needs. The authority itself stays the owner of
/// scope isolation and cancellation; this interface only lets a lifecycle suspend, resume and
/// rebind it without depending on a platform event loop.
/// </summary>
public interface IRefreshLifecycle
{
    void Suspend();
    void Resume();
    void Select(string provider, string account, string vin);
    void InvalidatePrivacy(TripHistoryScope scope);
}

/// <summary>Durable erase recovery supplied by the history store.</summary>
public interface IPendingEraseResumer
{
    int ResumePendingErases();
}

/// <summary>
/// Thin adapter over the existing refresh authority. It performs no platform work; the App layer
/// supplies the lifecycle triggers and keeps this adapter alive for the process lifetime.
/// </summary>
public sealed class VehicleRefreshLifecycleAdapter : IRefreshLifecycle
{
    private readonly VehicleRefreshCoordinator refresh;

    public VehicleRefreshLifecycleAdapter(VehicleRefreshCoordinator refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        this.refresh = refresh;
    }

    public void Suspend() => refresh.Suspend();

    public void Resume() => refresh.Resume();

    public void Select(string provider, string account, string vin) =>
        refresh.Select(provider, account, vin);

    public void InvalidatePrivacy(TripHistoryScope scope) => refresh.InvalidatePrivacy(scope);
}

/// <summary>Thin adapter that retries the erases persisted by the history store.</summary>
public sealed class VehicleHistoryEraseResumer : IPendingEraseResumer
{
    private readonly VehicleHistoryStore history;

    public VehicleHistoryEraseResumer(VehicleHistoryStore history)
    {
        ArgumentNullException.ThrowIfNull(history);
        this.history = history;
    }

    public int ResumePendingErases() => history.ResumePendingErases();
}

/// <summary>
/// Pure application lifecycle authority. Startup, sleep/wake, account or vehicle switches and
/// privacy changes all funnel through here so refresh work is cancelled, cached readings are
/// treated as stale until a fresh one arrives, and unfinished local erases are retried. No OS API
/// is used: the App layer only forwards its own events to these methods.
/// </summary>
public sealed class AppLifecycleCoordinator
{
    private readonly object gate = new();
    private readonly IRefreshLifecycle refresh;
    private readonly IPendingEraseResumer erases;
    private bool cacheStale;
    private bool suspended;
    private TripHistoryScope? selectedScope;
    private int resumedErases;

    public AppLifecycleCoordinator(IRefreshLifecycle refresh, IPendingEraseResumer erases)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(erases);
        this.refresh = refresh;
        this.erases = erases;
    }

    /// <summary>Cached readings must not be shown as current.</summary>
    public bool CacheStale
    {
        get { lock (gate) return cacheStale; }
    }

    /// <summary>True between a system suspend and the matching resume.</summary>
    public bool IsSuspended
    {
        get { lock (gate) return suspended; }
    }

    /// <summary>The scope the process currently treats as its own, if one has been selected.</summary>
    public TripHistoryScope? SelectedScope
    {
        get { lock (gate) return selectedScope; }
    }

    /// <summary>Total rows cleared by erase retries issued through this coordinator.</summary>
    public int ResumedErases
    {
        get { lock (gate) return resumedErases; }
    }

    /// <summary>
    /// Restarts the application lifecycle: retries unfinished erases before any new scope is
    /// admitted, and marks the cached state stale. A scope passed here is selected explicitly.
    /// </summary>
    public int Startup(TripHistoryScope? scope = null)
    {
        lock (gate)
        {
            suspended = false;
            cacheStale = true;
            selectedScope = null;
            var cleared = RetryPendingErasesLocked();
            if (scope is not null)
            {
                SelectLocked(scope);
            }

            return cleared;
        }
    }

    /// <summary>Sleep: cancel outstanding refresh work before the machine suspends.</summary>
    public void Suspend()
    {
        lock (gate)
        {
            if (suspended)
            {
                return;
            }

            suspended = true;
            cacheStale = true;
            refresh.Suspend();
        }
    }

    /// <summary>Wake: release the suspended flag and let the authority accept work again.</summary>
    public void Resume()
    {
        lock (gate)
        {
            if (!suspended)
            {
                return;
            }

            suspended = false;
            refresh.Resume();
        }
    }

    /// <summary>
    /// Account or vehicle switch: strip coordinates from the scope being left before rebinding
    /// refresh to the new one, so a queued callback cannot land in the wrong scope.
    /// </summary>
    public void SwitchScope(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            if (selectedScope is { } previous && !previous.Equals(scope))
            {
                refresh.InvalidatePrivacy(previous);
            }

            SelectLocked(scope);
        }
    }

    /// <summary>A consent change hides coordinates in one scope without dropping other readings.</summary>
    public void PrivacyChanged(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            refresh.InvalidatePrivacy(scope);
            cacheStale = true;
        }
    }

    /// <summary>A fresh, consented reading arrived, so the cached state is current again.</summary>
    public void NoteFreshReading()
    {
        lock (gate)
        {
            cacheStale = false;
        }
    }

    /// <summary>Explicit retry for callers that need erases recovered outside startup.</summary>
    public int RetryPendingErases()
    {
        lock (gate)
        {
            return RetryPendingErasesLocked();
        }
    }

    private int RetryPendingErasesLocked()
    {
        var cleared = erases.ResumePendingErases();
        resumedErases += cleared;
        return cleared;
    }

    private void SelectLocked(TripHistoryScope scope)
    {
        refresh.Select(scope.Provider, scope.AccountId, scope.Vin);
        selectedScope = scope;
        cacheStale = true;
    }
}
