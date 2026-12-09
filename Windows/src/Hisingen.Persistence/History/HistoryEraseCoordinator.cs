using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>
/// Coordinates privacy erasures across the two local history databases. Each store owns its own
/// SQLite transaction, pending-erase barrier and WAL checkpoint; this authority only serializes the
/// cross-store operations and reports the rows each store actually changed. An operation that cannot
/// complete throws, so no caller is told an erase succeeded while one ledger was left behind.
/// </summary>
public sealed class HistoryEraseCoordinator
{
    // One process-wide gate: a location clear or a full erase must not interleave with another
    // coordinated erase on the same stores. TelemetryRecorder exposes no shared gate; it relies on
    // the stores' own barriers, so this gate only orders coordinator entry points.
    private static readonly object EraseGate = new();

    private readonly VehicleHistoryStore history;
    private readonly TripHistoryStore trips;
    private readonly PreferencesStore? preferences;

    public HistoryEraseCoordinator(VehicleHistoryStore history, TripHistoryStore trips)
        : this(history, trips, FindPreferences(history))
    {
    }

    public HistoryEraseCoordinator(
        VehicleHistoryStore history, TripHistoryStore trips, PreferencesStore? preferences)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(trips);
        this.history = history;
        this.trips = trips;
        this.preferences = preferences;
        CoordinatedEraseRegistry.Register(history, trips);
    }

    /// <summary>
    /// Removes location data from both ledgers. A history barrier is committed first, then persisted
    /// consent is revoked before either store erases data. Returns history payloads scrubbed plus
    /// trip rows cleared. Each store compacts and checkpoints its own WAL; a failure propagates
    /// instead of reporting a partial clear as success.
    /// </summary>
    public int ClearLocations(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (EraseGate)
        {
            var erase = history.BeginCoordinatedErase(scope, HistoryEraseKind.Locations);
            preferences?.Set(PreferenceKeys.PersistLocationHistory, false);
            BeginTripErase(erase);
            return Complete(erase);
        }
    }

    /// <summary>
    /// Erases the scope from both ledgers. Both stores commit a pending barrier before compacting,
    /// so an interrupted erase is resumed on the next run. Returns history rows deleted plus trip
    /// rows deleted. A failure in either store propagates; the committed barrier keeps admission
    /// closed until a retry succeeds.
    /// </summary>
    public int Erase(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (EraseGate)
        {
            var erase = history.BeginCoordinatedErase(scope, HistoryEraseKind.Everything);
            trips.BeginFullErase(scope);
            return Complete(erase);
        }
    }

    /// <summary>
    /// Resumes the durable coordinated journal first, then each store's older local barriers.
    /// Returns the rows removed across both stores.
    /// </summary>
    public int ResumePendingErases()
    {
        lock (EraseGate)
        {
            var completed = history.CoordinatedErases().Sum(Resume);
            return completed + history.ResumePendingErases() + trips.ResumePendingErases();
        }
    }

    /// <summary>
    /// Empties both ledgers, including pending and coordinated erase journals, in one serialized
    /// operation. Each store compacts its own file and truncates its WAL; a failure propagates so
    /// a caller cannot report a clean erase while one ledger still holds rows.
    /// </summary>
    public int EraseAllLocalData()
    {
        lock (EraseGate)
        {
            return history.EraseAllLocalData() + trips.EraseAllLocalData();
        }
    }

    public int EraseAccount(string provider, string accountId, IEnumerable<TripHistoryScope> activeScopes,
        Action<TripHistoryScope> invalidate)
    {
        lock (EraseGate)
        {
            var scopes = StoredScopes().Union(activeScopes)
                .Where(scope => scope.Provider == provider && scope.AccountId == accountId)
                .Distinct()
                .ToArray();
            var erases = scopes.Select(scope =>
            {
                invalidate(scope);
                return history.BeginCoordinatedErase(scope, HistoryEraseKind.Everything);
            }).ToArray();
            return erases.Sum(erase =>
            {
                trips.BeginFullErase(erase.Scope);
                return Complete(erase);
            });
        }
    }

    public int ClearAllLocations(IEnumerable<TripHistoryScope> activeScopes, Action<TripHistoryScope> invalidate)
    {
        lock (EraseGate)
        {
            var scopes = StoredScopes().Union(activeScopes).Distinct().ToArray();
            var erases = scopes.Select(scope =>
            {
                invalidate(scope);
                return history.BeginCoordinatedErase(scope, HistoryEraseKind.Locations);
            }).ToArray();
            preferences?.Set(PreferenceKeys.PersistLocationHistory, false);
            return erases.Sum(erase =>
            {
                BeginTripErase(erase);
                return Complete(erase);
            });
        }
    }

    public long PruneDerived(DateTimeOffset cutoff)
    {
        lock (EraseGate)
        {
            return history.StoredScopes().Sum(scope =>
                history.Prune(scope, HistoryKind.ChargingSample, cutoff)
                + history.Prune(scope, HistoryKind.ConsumptionUnit, cutoff)
                + history.Prune(scope, HistoryKind.BatteryLevel, cutoff)
                + history.Prune(scope, HistoryKind.EnergyBreakdown, cutoff));
        }
    }

    private IEnumerable<TripHistoryScope> StoredScopes() => history.StoredScopes().Union(trips.StoredScopes());

    private static PreferencesStore? FindPreferences(VehicleHistoryStore history)
    {
        var path = Path.Combine(Path.GetDirectoryName(history.DatabasePath)!, "preferences.sqlite3");
        return File.Exists(path) ? new PreferencesStore(path) : null;
    }

    private int Complete(CoordinatedErase erase)
    {
        var historyChanged = history.RetryCoordinatedErase(erase);
        var tripChanged = trips.RetryPendingErase(erase.Scope);
        history.CompleteCoordinatedErase(erase);
        return historyChanged + tripChanged;
    }

    private int Resume(CoordinatedErase erase)
    {
        if (erase.Kind == HistoryEraseKind.Locations)
        {
            preferences?.Set(PreferenceKeys.PersistLocationHistory, false);
            history.RevokePersistedLocationConsent();
        }

        BeginTripErase(erase);
        return Complete(erase);
    }

    private void BeginTripErase(CoordinatedErase erase)
    {
        if (erase.Kind == HistoryEraseKind.Everything)
        {
            trips.BeginFullErase(erase.Scope);
        }
        else
        {
            trips.BeginLocationErase(erase.Scope);
        }
    }
}
