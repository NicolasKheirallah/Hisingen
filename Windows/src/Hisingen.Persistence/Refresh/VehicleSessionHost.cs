using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Refresh;

/// <summary>
/// The four tray flags the host can prove from a reading. Every flag comes from a reported
/// numeric flag value equal to one; an absent, null or non-finite value stays false. Charging
/// power, a battery level or a missing-key name never imply a state.
/// </summary>
public readonly record struct TraySignals(
    bool IsCharging = false,
    bool PluggedIn = false,
    bool ClimateActive = false,
    bool AlarmTriggered = false)
{
    public const string ChargingKey = "isCharging";
    public const string PluggedInKey = "pluggedIn";
    public const string ClimateActiveKey = "climateActive";
    public const string AlarmTriggeredKey = "alarmTriggered";

    private static readonly string[] ChargingKeys = [ChargingKey, "chargingActive"];
    private static readonly string[] PluggedInKeys = [PluggedInKey, "isPluggedIn"];
    private static readonly string[] ClimateKeys = [ClimateActiveKey, "isClimateActive"];
    private static readonly string[] AlarmKeys = [AlarmTriggeredKey, "isAlarmTriggered"];

    /// <summary>Projects only reported flag values; a null snapshot yields all false.</summary>
    public static TraySignals From(ReadingSnapshot? snapshot)
    {
        if (snapshot is not { } reading)
        {
            return default;
        }

        return new TraySignals(
            Reported(reading.Values, ChargingKeys),
            Reported(reading.Values, PluggedInKeys),
            Reported(reading.Values, ClimateKeys),
            Reported(reading.Values, AlarmKeys));
    }

    /// <summary>The domain inputs for the tray resolver. Offline travels on the result, not here.</summary>
    public TrayStatusInputs ToTrayStatusInputs() =>
        new(IsCharging, PluggedIn, ClimateActive, false, AlarmTriggered);

    private static bool Reported(IReadOnlyDictionary<string, double?> values, string[] keys)
    {
        foreach (var key in keys)
        {
            if (values.TryGetValue(key, out var value) && value is { } number && number == 1d)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>What one refresh through the session host ended as.</summary>
public sealed record SessionRefreshResult(
    TripHistoryScope? Scope,
    RefreshStatus Status,
    CachedReading? Reading,
    IReadOnlyList<string> Missing,
    TraySignals Tray,
    bool Recorded,
    bool IsCached,
    bool IsOffline,
    VehiclePowertrain Powertrain = VehiclePowertrain.Unknown)
{
    /// <summary>No car is selected. Nothing was fetched, recorded or projected.</summary>
    public static SessionRefreshResult NotSelected { get; } = new(
        null, RefreshStatus.Cancelled, null, Array.Empty<string>(), default, false, false, true,
        VehiclePowertrain.Unknown);

    public bool Selected => Scope is not null;
}

/// <summary>
/// Composes the already-implemented persistence authorities into one runtime seam: discovery and
/// selection through the registry, a guarded refresh whose snapshot is admitted by the recorder,
/// retention across both history stores, and the receipt and restore gates. The host holds no
/// transport, no credential value and no additional cache; the authorities remain the source of
/// truth for scope, consent and staleness.
/// </summary>
public sealed class VehicleSessionHost
{
    private readonly ProviderRegistry providers;
    private readonly TelemetryRecorder recorder;
    private readonly VehicleHistoryStore history;
    private readonly TripHistoryStore trips;
    private readonly PreferencesStore preferences;
    private readonly HistoryRetentionPolicy retention;
    private readonly CommandReceiptStore receipts;
    private readonly Func<DateTimeOffset> now;
    private readonly IProtectedCredentialStore? credentials;
    private readonly Func<string, string, bool>? restoreGate;
    private readonly Func<TripHistoryScope, IReadOnlyList<PlannerPriceSlot>>? priceSlots;
    private readonly HistoricalSpotBackfill? historicalBackfill;
    private readonly object retentionGate = new();
    // UTC ticks of the last completed retention pass (0 = never). Volatile so the
    // ApplyRetention fast path can read it outside retentionGate; the locked recheck
    // below stays authoritative when two refreshes race past the fast path together.
    private long lastRetentionAtTicks;

    public VehicleSessionHost(
        ProviderRegistry providers,
        TelemetryRecorder recorder,
        VehicleHistoryStore history,
        TripHistoryStore trips,
        PreferencesStore preferences,
        HistoryRetentionPolicy retention,
        CommandReceiptStore receipts,
        Func<DateTimeOffset>? now = null,
        IProtectedCredentialStore? credentials = null,
        Func<string, string, bool>? restoreGate = null,
        Func<TripHistoryScope, IReadOnlyList<PlannerPriceSlot>>? priceSlots = null,
        Func<DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<PlannerPriceSlot>>>?
            historicalPriceSlots = null)
    {
        this.providers = providers ?? throw new ArgumentNullException(nameof(providers));
        this.recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        this.history = history ?? throw new ArgumentNullException(nameof(history));
        this.trips = trips ?? throw new ArgumentNullException(nameof(trips));
        this.preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        this.retention = retention ?? throw new ArgumentNullException(nameof(retention));
        this.receipts = receipts ?? throw new ArgumentNullException(nameof(receipts));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.credentials = credentials;
        this.restoreGate = restoreGate;
        this.priceSlots = priceSlots;
        historicalBackfill = historicalPriceSlots is null
            ? null : new HistoricalSpotBackfill(history, historicalPriceSlots, now);
        ResumeInterruptedErases(history.ResumePendingErases);
        ResumeInterruptedErases(trips.ResumePendingErases);
    }

    /// <summary>
    /// Finishes erases that an earlier run left pending, so a car's recording is not stopped
    /// for good. A failure leaves the pending state in place: admission stays closed for that car
    /// and the next startup retries.
    /// </summary>
    private static void ResumeInterruptedErases(Func<int> resume)
    {
        try
        {
            resume();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or SqliteException)
        {
            // Intentionally kept pending; the store's barrier still blocks admission for that car.
        }
    }

    /// <summary>Lists a provider's cars through the registry's scoped discovery authority.</summary>
    public Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
        string provider, string accountId, CancellationToken cancellationToken = default) =>
        providers.DiscoverAsync(provider, accountId, cancellationToken);

    /// <summary>Switches the selected car and invalidates work started for the previous one.</summary>
    public bool Select(string provider, string accountId, string vin) =>
        providers.Select(provider, accountId, vin);

    /// <summary>
    /// Refreshes the selected car and admits a Fresh or Partial snapshot to the recorder. The
    /// scope is captured before the await and checked again afterwards, so a switch or sign-out
    /// during the fetch drops the answer instead of writing it under the new selection.
    /// </summary>
    public async Task<SessionRefreshResult> RefreshSelectedAsync(CancellationToken cancellationToken = default)
    {
        var scope = providers.SelectedScope;
        if (scope is null)
        {
            return SessionRefreshResult.NotSelected;
        }

        // Taken before the fetch so an opt-out or erase during it rejects the write. It must not
        // depend on an earlier reading: the first and any stale-cache refresh are recorded too.
        var refresh = recorder.BeginRefresh(scope);
        var reading = await providers.RefreshAsync(scope, cancellationToken).ConfigureAwait(false);
        var snapshot = reading.Snapshot;
        var stillSelected = Equals(providers.SelectedScope, scope);
        var usable = stillSelected
            && reading.Status is RefreshStatus.Fresh or RefreshStatus.Partial
            && snapshot is not null
            && providers.CanRecord(scope);

        var recorded = false;
        if (usable && refresh is not null)
        {
            recorded = recorder.Record(refresh, snapshot!.Value);
            if (recorded && preferences.Get(PreferenceKeys.StoreChargingHistory))
            {
                if (priceSlots?.Invoke(scope) is { Count: > 0 } prices)
                {
                    history.BackfillSpotCosts(scope, prices);
                }

                // The current series only covers today and tomorrow. Old sessions are filled
                // from a provider-supplied historical range at most every six hours.
                if (historicalBackfill is not null)
                {
                    await historicalBackfill.RunAsync(scope, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        return new SessionRefreshResult(
            scope,
            reading.Status,
            reading,
            snapshot?.Missing.ToArray() ?? Array.Empty<string>(),
            TraySignals.From(stillSelected ? snapshot : null),
            recorded,
            reading.Status is RefreshStatus.Stale && snapshot is not null,
            !stillSelected || reading.Status is not (RefreshStatus.Fresh or RefreshStatus.Partial),
            stillSelected ? providers.Fleet.Selected?.Powertrain ?? VehiclePowertrain.Unknown : VehiclePowertrain.Unknown);
    }

    /// <summary>
    /// Prunes every known scope. Each history kind is pruned by its own horizon through the per-kind
    /// overload; kinds that never expire (fuel, maintenance, hidden trips) and the cache (capped by
    /// rank, not age) are skipped. Trip samples carry coordinates, so they use the location horizon.
    /// </summary>
    public void ApplyRetention()
    {
        // Retention horizons are measured in days, but this runs after every refresh on the
        // caller's thread: ~16 kinds x scopes of DELETEs apiece. Once an hour is ample; a
        // failed pass leaves the timestamp unset so the next refresh retries instead.
        // Double-checked gate: the volatile fast path keeps the hourly no-op off the lock,
        // and the recheck under retentionGate stops two refreshes that both passed the
        // fast path from pruning twice.
        if (RetentionIsFresh(now()))
        {
            return;
        }

        lock (retentionGate)
        {
            var at = now();
            if (RetentionIsFresh(at))
            {
                return;
            }

            var prunedKinds = Enum.GetValues<HistoryKind>()
                .Where(kind => kind is not (HistoryKind.Fuel or HistoryKind.Maintenance
                    or HistoryKind.HiddenTrip or HistoryKind.Cache))
                .ToArray();
            var tripCutoff = at - TimeSpan.FromDays(retention.LocationHorizonDays);

            var scopes = new HashSet<TripHistoryScope>(providers.Fleet.Vehicles.Select(vehicle => vehicle.Scope));
            if (providers.SelectedScope is { } selected)
            {
                scopes.Add(selected);
            }

            foreach (var scope in scopes)
            {
                foreach (var kind in prunedKinds)
                {
                    history.Prune(scope, kind, at - TimeSpan.FromDays(retention.PruneHorizonDays(kind)));
                }

                trips.Prune(scope, tripCutoff);
            }

            Volatile.Write(ref lastRetentionAtTicks, at.UtcTicks);
        }
    }

    private bool RetentionIsFresh(DateTimeOffset at)
    {
        var ticks = Volatile.Read(ref lastRetentionAtTicks);
        if (ticks == 0)
        {
            return false;
        }

        var last = new DateTimeOffset(ticks, TimeSpan.Zero);
        return at >= last && at - last < TimeSpan.FromHours(1);
    }

    /// <summary>
    /// Erases a car's location data from both stores through one coordinated barrier operation.
    /// Returns the exact number of history payloads scrubbed plus trip rows cleared.
    /// </summary>
    public int ClearLocations(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new HistoryEraseCoordinator(history, trips, preferences).ClearLocations(scope);
    }

    /// <summary>The selected car's scope, or null before a selection exists. Entry points that
    /// address one car (commands, automation, notifications) start here.</summary>
    public TripHistoryScope? SelectedScope() => providers.SelectedScope;

    /// <summary>Pending receipts for the selected car, or none before a selection exists.</summary>
    public IReadOnlyList<CommandReceiptRecord> PendingReceipts() =>
        providers.SelectedScope is { } scope
            ? receipts.ReadPending(scope)
            : Array.Empty<CommandReceiptRecord>();

    /// <summary>Closes the confirmation window of receipts whose deadline has passed.</summary>
    public int ExpireStaleReceipts() => receipts.ExpireStale(now());

    /// <summary>
    /// The startup restore gate. An injected gate wins; otherwise this mirrors
    /// SignInCoordinator.CanRestoreSession (Auth/SignInCoordinator.cs:283): an explicit sign-out
    /// suppresses restore, and a grant must be on file. IProtectedCredentialStore has no Has
    /// member (Security/ProtectedCredentialStore.cs:46), so the check reads every grant slot.
    /// Without a credential store or gate the host fails closed rather than adopting a grant it
    /// cannot see.
    /// </summary>
    public bool CanRestore(string provider, string accountId)
    {
        if (restoreGate is not null)
        {
            return restoreGate(provider, accountId);
        }

        if (preferences.Get(SignInCoordinator.ExplicitSignOut, PreferenceScope.Account(provider, accountId)))
        {
            return false;
        }

        return credentials is not null && Enum.GetValues<CredentialGrant>()
            .Any(grant => credentials.Read(new CredentialScope(provider, accountId, grant)) is not null);
    }
}
