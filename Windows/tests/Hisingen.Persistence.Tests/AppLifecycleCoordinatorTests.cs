using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic coverage of the pure lifecycle authority. Both collaborators are in-memory
/// fakes, so no platform event loop, provider transport or database is involved.
/// </summary>
[TestClass]
public sealed class AppLifecycleCoordinatorTests
{
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private static readonly TripHistoryScope OtherVehicle = new("volvo", "account-2", "VIN-2");

    [TestMethod]
    public void StartupResumesPendingErasesAndMarksCacheStale()
    {
        var refresh = new FakeRefreshLifecycle();
        var erases = new FakeEraseResumer { Result = 3 };
        var coordinator = new AppLifecycleCoordinator(refresh, erases);

        var cleared = coordinator.Startup(Vehicle);

        Assert.AreEqual(3, cleared);
        Assert.AreEqual(3, coordinator.ResumedErases);
        Assert.AreEqual(1, erases.Calls);
        Assert.IsTrue(coordinator.CacheStale);
        Assert.IsFalse(coordinator.IsSuspended);
        Assert.AreEqual(Vehicle, coordinator.SelectedScope);
        Assert.AreEqual(1, refresh.SelectCalls);
        Assert.AreEqual("volvo", refresh.SelectedProvider);
        Assert.AreEqual("account-1", refresh.SelectedAccount);
        Assert.AreEqual("VIN-1", refresh.SelectedVin);
    }

    [TestMethod]
    public void SuspendCancelsInFlightRefreshAndMarksCacheStale()
    {
        var refresh = new FakeRefreshLifecycle();
        refresh.Seed(Vehicle, Coordinates(), inFlight: true);
        var coordinator = new AppLifecycleCoordinator(refresh, new FakeEraseResumer());
        coordinator.Startup(Vehicle);
        coordinator.NoteFreshReading();
        Assert.IsFalse(coordinator.CacheStale);
        Assert.IsTrue(refresh.InFlight);

        coordinator.Suspend();

        Assert.IsFalse(refresh.InFlight);
        Assert.AreEqual(1, refresh.SuspendCalls);
        Assert.IsTrue(refresh.IsSuspended);
        Assert.IsTrue(coordinator.IsSuspended);
        Assert.IsTrue(coordinator.CacheStale);
    }

    [TestMethod]
    public void ResumeClearsTheSuspendedFlag()
    {
        var refresh = new FakeRefreshLifecycle();
        var coordinator = new AppLifecycleCoordinator(refresh, new FakeEraseResumer());
        coordinator.Startup(Vehicle);
        coordinator.Suspend();
        Assert.IsTrue(coordinator.IsSuspended);

        coordinator.Resume();

        Assert.IsFalse(coordinator.IsSuspended);
        Assert.IsFalse(refresh.IsSuspended);
        Assert.AreEqual(1, refresh.ResumeCalls);
        Assert.IsTrue(coordinator.CacheStale);
    }

    [TestMethod]
    public void AccountSwitchInvalidatesThePreviousScopeBeforeSelectingTheNext()
    {
        var refresh = new FakeRefreshLifecycle();
        refresh.Seed(Vehicle, Coordinates());
        var coordinator = new AppLifecycleCoordinator(refresh, new FakeEraseResumer());
        coordinator.Startup(Vehicle);
        Assert.IsTrue(refresh.HasCoordinate(Vehicle, "latitude"));

        coordinator.SwitchScope(OtherVehicle);

        Assert.IsTrue(refresh.InvalidatedScopes.Contains(Vehicle));
        Assert.IsFalse(refresh.InvalidatedScopes.Contains(OtherVehicle));
        Assert.IsFalse(refresh.HasCoordinate(Vehicle, "latitude"));
        Assert.AreEqual(OtherVehicle, coordinator.SelectedScope);
        Assert.AreEqual("account-2", refresh.SelectedAccount);
        Assert.AreEqual("VIN-2", refresh.SelectedVin);
        Assert.AreEqual(2, refresh.SelectCalls);
        Assert.IsTrue(coordinator.CacheStale);
    }

    [TestMethod]
    public void PrivacyChangeStripsCachedCoordinatesInOneScopeOnly()
    {
        var refresh = new FakeRefreshLifecycle();
        refresh.Seed(Vehicle, Coordinates());
        refresh.Seed(OtherVehicle, Coordinates());
        var coordinator = new AppLifecycleCoordinator(refresh, new FakeEraseResumer());
        coordinator.Startup(Vehicle);
        coordinator.NoteFreshReading();

        coordinator.PrivacyChanged(Vehicle);

        Assert.IsTrue(refresh.InvalidatedScopes.Contains(Vehicle));
        Assert.IsFalse(refresh.HasCoordinate(Vehicle, "latitude"));
        Assert.IsFalse(refresh.HasCoordinate(Vehicle, "longitude"));
        Assert.AreEqual(70d, refresh.Value(Vehicle, "battery").GetValueOrDefault());
        Assert.IsTrue(refresh.HasCoordinate(OtherVehicle, "latitude"));
        Assert.IsTrue(coordinator.CacheStale);
    }

    [TestMethod]
    public void ErasesCanBeRetriedOutsideStartup()
    {
        var erases = new FakeEraseResumer { Result = 2 };
        var coordinator = new AppLifecycleCoordinator(new FakeRefreshLifecycle(), erases);

        Assert.AreEqual(2, coordinator.RetryPendingErases());
        Assert.AreEqual(2, coordinator.ResumedErases);
        Assert.AreEqual(1, erases.Calls);
    }

    private static IReadOnlyDictionary<string, double?> Coordinates() => new Dictionary<string, double?>
    {
        ["battery"] = 70,
        ["latitude"] = 57.7,
        ["longitude"] = 11.9
    };

    private sealed class FakeEraseResumer : IPendingEraseResumer
    {
        public int Result { get; init; }
        public int Calls { get; private set; }

        public int ResumePendingErases()
        {
            Calls++;
            return Result;
        }
    }

    private sealed class FakeRefreshLifecycle : IRefreshLifecycle
    {
        private readonly Dictionary<TripHistoryScope, Dictionary<string, double?>> cache = [];

        public int SuspendCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        public int SelectCalls { get; private set; }
        public bool IsSuspended { get; private set; }
        public bool InFlight { get; private set; }
        public List<TripHistoryScope> InvalidatedScopes { get; } = [];
        public string? SelectedProvider { get; private set; }
        public string? SelectedAccount { get; private set; }
        public string? SelectedVin { get; private set; }

        public void Seed(TripHistoryScope scope, IReadOnlyDictionary<string, double?> values, bool inFlight = false)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(values);
            cache[scope] = new Dictionary<string, double?>(values);
            InFlight = InFlight || inFlight;
        }

        public bool HasCoordinate(TripHistoryScope scope, string key) =>
            cache.TryGetValue(scope, out var values) && values.ContainsKey(key);

        public double? Value(TripHistoryScope scope, string key) =>
            cache.TryGetValue(scope, out var values) && values.TryGetValue(key, out var value)
                ? value
                : null;

        public void Suspend()
        {
            SuspendCalls++;
            IsSuspended = true;
            InFlight = false;
        }

        public void Resume()
        {
            ResumeCalls++;
            IsSuspended = false;
        }

        public void Select(string provider, string account, string vin)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(provider);
            ArgumentException.ThrowIfNullOrWhiteSpace(account);
            ArgumentException.ThrowIfNullOrWhiteSpace(vin);
            SelectCalls++;
            SelectedProvider = provider;
            SelectedAccount = account;
            SelectedVin = vin.Trim().ToUpperInvariant();
            IsSuspended = false;
        }

        public void InvalidatePrivacy(TripHistoryScope scope)
        {
            ArgumentNullException.ThrowIfNull(scope);
            InvalidatedScopes.Add(scope);
            if (!cache.TryGetValue(scope, out var values))
            {
                return;
            }

            foreach (var key in values.Keys.Where(IsCoordinate).ToArray())
            {
                values.Remove(key);
            }
        }

        private static bool IsCoordinate(string key) =>
            key.Contains("latitude", StringComparison.OrdinalIgnoreCase)
            || key.Contains("longitude", StringComparison.OrdinalIgnoreCase);
    }
}
