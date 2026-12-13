using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Refresh;

/// <summary>One car as the registry sees it. The scope is the identity: the same VIN reported by
/// two providers or two accounts stays two cars with separate refreshes and cached readings.
/// The powertrain is what the provider reported; Unknown when it did not say.</summary>
public readonly record struct FleetVehicle(
    TripHistoryScope Scope,
    string? Label = null,
    VehiclePowertrain Powertrain = VehiclePowertrain.Unknown,
    FactoryBuild? Build = null,
    double? ReportedBatteryCapacityKwh = null)
{
    public IReadOnlyDictionary<string, VolvoCapabilityFlag>? VolvoCapabilities { get; init; }

    /// <summary>Provider-supplied HTTPS pictures, when the provider reported them.</summary>
    public Uri? ExteriorImageUri { get; init; }
    public Uri? InteriorImageUri { get; init; }

    /// <summary>A door count the provider reported separately from the factory build record.</summary>
    public int? NumberOfDoors { get; init; }

    /// <summary>Account holder's first name when the provider reported one. Only a provider with a
    /// name source sets it (Polestar today; Volvo reports none, so it stays null there). PII kept
    /// per scope; the hero greeting is the only display and it is redaction-gated.</summary>
    public string? OwnerFirstName { get; init; }

    public FleetVehicle(
        string provider, string accountId, string vin, string? label = null,
        VehiclePowertrain powertrain = VehiclePowertrain.Unknown, FactoryBuild? build = null,
        double? reportedBatteryCapacityKwh = null)
        : this(new TripHistoryScope(provider, accountId, vin), label, powertrain, build, reportedBatteryCapacityKwh)
    {
    }

    public string Provider => Scope.Provider;

    public string AccountId => Scope.AccountId;

    public string Vin => Scope.Vin;
}

/// <summary>The seam between the registry and a provider. Implementations wrap an adapter; the
/// registry builds no transport and reaches no provider endpoint on its own.</summary>
public interface IProviderAdapter
{
    string Name { get; }

    Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(string accountId, CancellationToken cancellationToken);

    Task<ReadingSnapshot> ReadTelemetryAsync(TripHistoryScope scope, CancellationToken cancellationToken);

    void SignOut(string accountId);
}

/// <summary>The discovered cars, one selected car and the generation that identifies a selection.
/// A switch or a sign-out advances the generation so work started for an earlier scope can be
/// dropped even when an adapter answers late.</summary>
public sealed class Fleet(Func<TripHistoryScope, bool>? isHidden = null)
{
    private readonly object gate = new();
    private readonly Dictionary<TripHistoryScope, FleetVehicle> entries = [];
    private TripHistoryScope? selected;

    public long Generation { get; private set; }

    public int Count
    {
        get { lock (gate) return entries.Count; }
    }

    /// <summary>The selected car, whether or not discovery has listed it yet.</summary>
    public FleetVehicle? Selected
    {
        get
        {
            lock (gate)
            {
                if (selected is not { } scope)
                {
                    return null;
                }

                return entries.TryGetValue(scope, out var known) ? known : new FleetVehicle(scope);
            }
        }
    }

    public IReadOnlyList<FleetVehicle> Vehicles
    {
        get { lock (gate) return [.. entries.Values]; }
    }

    public bool IsVisible(TripHistoryScope scope) => isHidden?.Invoke(scope) != true;

    public IReadOnlyList<FleetVehicle> VisibleVehicles => [.. Vehicles.Where(vehicle => IsVisible(vehicle.Scope))];

    internal void VisibilityChanged()
    {
        lock (gate) Generation++;
    }

    internal void ClearSelection()
    {
        lock (gate)
        {
            selected = null;
            Generation++;
        }
    }

    public IReadOnlyList<FleetVehicle> For(string provider, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        lock (gate)
        {
            return [.. entries.Values.Where(vehicle =>
                vehicle.Provider == provider && vehicle.AccountId == accountId)];
        }
    }

    public bool Contains(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            return entries.ContainsKey(scope);
        }
    }

    /// <summary>Adds cars by scope. A repeated scope refreshes its label instead of creating a
    /// second entry; other scopes are untouched, including ones that share the VIN.</summary>
    public int Add(IEnumerable<FleetVehicle> vehicles)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        var added = 0;
        lock (gate)
        {
            foreach (var vehicle in vehicles)
            {
                if (string.IsNullOrWhiteSpace(vehicle.Vin))
                {
                    continue;
                }

                if (!entries.ContainsKey(vehicle.Scope))
                {
                    added++;
                }

                entries[vehicle.Scope] = vehicle with
                {
                    Label = Normalize(vehicle.Label),
                    OwnerFirstName = Normalize(vehicle.OwnerFirstName)
                };
            }
        }

        return added;
    }

    /// <summary>
    /// Replaces one account's discovered cars with the provider's current answer. A sold or
    /// removed car disappears, while a hidden/detached preference stays independent of this set.
    /// If the selected car is gone, the first remaining visible car of that account is selected;
    /// when none remains the selection clears. A selection change advances the generation so work
    /// started for the missing car is dropped.
    /// </summary>
    public int Reconcile(string provider, string accountId, IEnumerable<FleetVehicle> vehicles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(vehicles);
        lock (gate)
        {
            var next = new Dictionary<TripHistoryScope, FleetVehicle>();
            foreach (var vehicle in vehicles)
            {
                if (string.IsNullOrWhiteSpace(vehicle.Vin)
                    || !string.Equals(vehicle.Provider, provider, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(vehicle.AccountId, accountId, StringComparison.Ordinal))
                {
                    continue;
                }

                next[vehicle.Scope] = vehicle with
                {
                    Label = Normalize(vehicle.Label),
                    OwnerFirstName = Normalize(vehicle.OwnerFirstName)
                };
            }

            var removed = entries
                .Where(entry => string.Equals(entry.Key.Provider, provider, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(entry.Key.AccountId, accountId, StringComparison.Ordinal)
                    && !next.ContainsKey(entry.Key))
                .Select(entry => entry.Key)
                .ToArray();
            foreach (var scope in removed)
            {
                entries.Remove(scope);
            }

            foreach (var (scope, vehicle) in next)
            {
                entries[scope] = vehicle;
            }

            if (selected is { } current
                && string.Equals(current.Provider, provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.AccountId, accountId, StringComparison.Ordinal)
                && !entries.ContainsKey(current))
            {
                selected = entries
                    .Where(entry => string.Equals(entry.Key.Provider, provider, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(entry.Key.AccountId, accountId, StringComparison.Ordinal)
                        && IsVisible(entry.Key))
                    .OrderBy(entry => entry.Value.Label, StringComparer.Ordinal)
                    .ThenBy(entry => entry.Key.Vin, StringComparer.Ordinal)
                    .Select(entry => (TripHistoryScope?)entry.Key)
                    .FirstOrDefault();
                Generation++;
            }

            return removed.Length;
        }
    }

    /// <summary>Switches the selected car. Selecting the same car again is not a switch and leaves
    /// the generation alone, so in-flight work for it is not discarded.</summary>
    public bool Select(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            if (Equals(selected, scope))
            {
                return false;
            }

            selected = scope;
            Generation++;
            return true;
        }
    }

    public bool Matches(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            return Equals(selected, scope);
        }
    }

    /// <summary>Drops every entry for one provider and account. A selection inside that scope is
    /// cleared; selections in other scopes survive.</summary>
    public int SignOut(string provider, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        lock (gate)
        {
            var removed = 0;
            foreach (var scope in entries.Keys
                         .Where(scope => scope.Provider == provider && scope.AccountId == accountId)
                         .ToArray())
            {
                entries.Remove(scope);
                removed++;
            }

            var changed = removed > 0;
            if (selected is { } current && current.Provider == provider && current.AccountId == accountId)
            {
                selected = null;
                changed = true;
            }

            if (changed)
            {
                Generation++;
            }

            return removed;
        }
    }

    private static string? Normalize(string? label) =>
        string.IsNullOrWhiteSpace(label) ? null : label.Trim();
}

/// <summary>
/// The application-level binding between registered providers, the discovered fleet and the
/// refresh authority. Discovery is always stored under the requested provider and account, a
/// selection cancels work started for an earlier car, and sign-out strips coordinates before
/// failing the refresh cache closed. All state is local; adapters carry any outbound work.
/// </summary>
public sealed class ProviderRegistry
{
    public const string VolvoProviderName = VolvoProviderOptions.DefaultProviderName;
    public const string PolestarProviderName = PolestarProvider.ProviderName;

    private readonly object gate = new();
    private readonly Dictionary<string, IProviderAdapter> adapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly VehicleRefreshCoordinator coordinator;
    private CancellationTokenSource selection = new();

    public ProviderRegistry(VehicleRefreshCoordinator coordinator, IEnumerable<IProviderAdapter>? adapters = null,
        Func<TripHistoryScope, bool>? isHidden = null)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        Fleet = new Fleet(isHidden);
        if (adapters is not null)
        {
            foreach (var adapter in adapters)
            {
                Register(adapter);
            }
        }
    }

    /// <summary>Registers the two shipped providers. Later registrations of the same name replace
    /// earlier ones, so a caller can rebind an adapter without leaving a second authority behind.</summary>
    public ProviderRegistry(
        VehicleRefreshCoordinator coordinator, IProviderAdapter volvo, IProviderAdapter polestar)
        : this(coordinator, [volvo, polestar])
    {
    }

    public Fleet Fleet { get; }

    public TripHistoryScope? SelectedScope => Fleet.Selected?.Scope;

    public IReadOnlyList<string> Providers
    {
        get { lock (gate) return [.. adapters.Keys.Order(StringComparer.Ordinal)]; }
    }

    public void Register(IProviderAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentException.ThrowIfNullOrWhiteSpace(adapter.Name);
        lock (gate)
        {
            adapters[adapter.Name] = adapter;
        }
    }

    public bool IsRegistered(string provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        lock (gate)
        {
            return adapters.ContainsKey(provider);
        }
    }

    /// <summary>Lists a provider's cars into the fleet under the requested account. A selection
    /// change during discovery invalidates the answer, so a late reply cannot add a car to the
    /// scope the reader just left.</summary>
    public async Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
        string provider, string accountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var adapter = AdapterFor(provider);
        long generation;
        CancellationTokenSource current;
        CancellationTokenSource? linked = null;
        IReadOnlyList<FleetVehicle> discovered;
        try
        {
            lock (gate)
            {
                generation = Fleet.Generation;
                current = selection;
                // Create the linked source while holding the gate. CancelSelection
                // swaps the selection source and cancels+disposes the previous one
                // only under this same gate, so no thread can dispose the captured
                // token between capture and registration of the linked callback on
                // it. Creating after releasing the gate raced that disposal and
                // threw ObjectDisposedException outside any try.
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, current.Token);
            }

            discovered = await adapter.DiscoverAsync(accountId, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // The reader left this scope while discovery was in flight; no car is admitted.
            return [];
        }
        catch (ObjectDisposedException) when (linked is null)
        {
            // Defense in depth (unreachable under the gate invariant above): a
            // disposed token during linked creation means the selection changed
            // before discovery started, so no car is admitted, matching the
            // cancellation case. An ObjectDisposedException from the adapter
            // itself (linked already created) still propagates.
            return [];
        }
        finally
        {
            linked?.Dispose();
        }

        var scoped = discovered
            .Where(vehicle => !string.IsNullOrWhiteSpace(vehicle.Vin))
            .Select(vehicle => vehicle with { Scope = new TripHistoryScope(adapter.Name, accountId, vehicle.Vin) })
            .ToArray();
        lock (gate)
        {
            if (generation != Fleet.Generation || !ReferenceEquals(current, selection))
            {
                return [];
            }

            Fleet.Reconcile(adapter.Name, accountId, scoped);
            return Fleet.For(adapter.Name, accountId);
        }
    }

    /// <summary>Selects an account and car, cancels discovery started for the previous selection
    /// and asks the refresh authority to cancel its in-flight reads and mark cached values stale.</summary>
    public bool Select(string provider, string accountId, string vin)
    {
        var adapter = AdapterFor(provider);
        var scope = new TripHistoryScope(adapter.Name, accountId, vin);
        if (!Fleet.IsVisible(scope))
        {
            return false;
        }

        var switched = Fleet.Select(scope);
        if (switched)
        {
            CancelSelection();
            coordinator.Select(scope.Provider, scope.AccountId, scope.Vin);
        }

        return switched;
    }

    public bool ApplyVisibilityChange()
    {
        Fleet.VisibilityChanged();
        var current = SelectedScope;
        if (current is not null && Fleet.IsVisible(current))
        {
            return false;
        }

        if (Fleet.VisibleVehicles.FirstOrDefault().Scope is { } next)
        {
            return Select(next.Provider, next.AccountId, next.Vin);
        }

        if (current is null)
        {
            return false;
        }

        CancelSelection();
        Fleet.ClearSelection();
        coordinator.ClearSelection();
        return true;
    }

    /// <summary>Refreshes a car through its registered adapter. Only the selected car can reach
    /// the fetch; an earlier scope returns Cancelled from the coordinator without a provider call.</summary>
    public Task<CachedReading> RefreshAsync(TripHistoryScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var adapter = AdapterFor(scope.Provider);
        var canonical = Canonical(adapter, scope);
        return coordinator.RefreshAsync(canonical, async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
            return await adapter.ReadTelemetryAsync(canonical, linked.Token).ConfigureAwait(false);
        });
    }

    public CachedReading? Read(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var adapter = AdapterFor(scope.Provider);
        return coordinator.Read(Canonical(adapter, scope));
    }

    /// <summary>True only while the car is selected and its cached reading is still usable. This is
    /// the guard a caller uses before handing a scope to the recorder barrier.</summary>
    public bool CanRecord(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var adapter = AdapterFor(scope.Provider);
        var canonical = Canonical(adapter, scope);
        return Fleet.IsVisible(canonical) && Fleet.Matches(canonical)
            && coordinator.Read(canonical) is { Status: RefreshStatus.Fresh or RefreshStatus.Partial };
    }

    /// <summary>Calls the provider's sign-out, removes the account's cars from the fleet, strips
    /// their cached coordinates and fails the refresh cache closed. A selection in another scope is
    /// rebound afterwards; otherwise the coordinator stays suspended until the next Select.</summary>
    public int SignOut(string provider, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var adapter = AdapterFor(provider);
        CancelSelection();

        var scopes = Fleet.For(adapter.Name, accountId).Select(vehicle => vehicle.Scope).ToArray();
        var removed = Fleet.SignOut(adapter.Name, accountId);
        adapter.SignOut(accountId);
        foreach (var scope in scopes)
        {
            coordinator.InvalidatePrivacy(scope);
        }

        coordinator.Suspend();
        if (Fleet.Selected is { } fallback)
        {
            coordinator.Select(fallback.Provider, fallback.AccountId, fallback.Vin);
        }

        return removed;
    }

    private void CancelSelection()
    {
        lock (gate)
        {
            var previous = selection;
            selection = new CancellationTokenSource();
            // Cancel and dispose under the gate, after the field swap. DiscoverAsync
            // creates its linked source under this gate, so by the time disposal
            // here can run, every linked source registered on the previous token
            // has already completed registration (it holds the gate to create),
            // and no future discoverer can capture the previous token because the
            // field already points at the new source. Cancelling first fires the
            // linked callbacks while the source is still alive.
            previous.Cancel();
            previous.Dispose();
        }
    }

    private IProviderAdapter AdapterFor(string provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        lock (gate)
        {
            return adapters.TryGetValue(provider, out var adapter)
                ? adapter
                : throw new InvalidOperationException($"provider-not-registered: {provider}");
        }
    }

    private static TripHistoryScope Canonical(IProviderAdapter adapter, TripHistoryScope scope) =>
        new(adapter.Name, scope.AccountId, scope.Vin);
}
