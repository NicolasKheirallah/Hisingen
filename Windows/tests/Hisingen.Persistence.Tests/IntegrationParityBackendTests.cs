using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Release;
using Hisingen.Persistence.Trips;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class IntegrationParityBackendTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    [TestMethod]
    public async Task AProviderCancellationWithoutCoordinatorCancellationKeepsCachedDataStale()
    {
        var coordinator = new VehicleRefreshCoordinator(() => Now, TimeSpan.FromMinutes(15));
        coordinator.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));

        var result = await coordinator.RefreshAsync(
            Vehicle, _ => Task.FromException<ReadingSnapshot>(new OperationCanceledException("provider cancelled")));

        Assert.AreEqual(RefreshStatus.Stale, result.Status);
        Assert.AreEqual(70d, result.Snapshot?.Values["battery"]);
        Assert.AreEqual(Now, result.FetchedAt);
    }

    [TestMethod]
    public async Task AProviderWithoutASessionIsUnavailableInsteadOfReplacingTheCache()
    {
        var volvo = new VolvoProviderAdapter(null);
        var polestar = new PolestarProviderAdapter(null);

        Assert.AreEqual(ReadingAcquisition.Unavailable,
            (await volvo.ReadTelemetryAsync(Vehicle, CancellationToken.None)).Acquisition);
        Assert.AreEqual(ReadingAcquisition.Unavailable,
            (await polestar.ReadTelemetryAsync(Vehicle, CancellationToken.None)).Acquisition);
    }

    [TestMethod]
    public void SelectingTheSameVehicleDoesNotInvalidateItsGeneration()
    {
        var coordinator = new VehicleRefreshCoordinator(() => Now);
        var registry = new ProviderRegistry(coordinator, [new Adapter()]);

        Assert.IsTrue(registry.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin));
        var generation = coordinator.Generation;
        Assert.IsFalse(registry.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin));
        Assert.AreEqual(generation, coordinator.Generation);
    }

    [TestMethod]
    public async Task ARateLimitSurvivesSuspendResumeAndFiresWithoutADuplicateSchedule()
    {
        var clock = Now;
        var delay = new Delay();
        var runs = new List<TaskCompletionSource<RefreshOutcome>>();
        using var scheduler = new RefreshScheduler(
            () => clock,
            token =>
            {
                token.ThrowIfCancellationRequested();
                var run = new TaskCompletionSource<RefreshOutcome>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                lock (runs) runs.Add(run);
                return run.Task;
            },
            delay.Wait,
            () => 0);

        scheduler.RequestRefresh();
        await WaitUntilAsync(() => Count(runs) == 1);
        lock (runs) runs[0].SetResult(RefreshOutcome.RateLimited(TimeSpan.FromMinutes(5)));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null);

        scheduler.Suspend();
        scheduler.Resume();
        Assert.IsFalse(scheduler.IsSleeping);
        clock += TimeSpan.FromMinutes(5);
        delay.Fire();
        await WaitUntilAsync(() => Count(runs) == 2);

        Assert.AreEqual(2, Count(runs));
        Assert.AreEqual(1, scheduler.FailureCount);
    }

    [TestMethod]
    public void RepeatedLifecycleSuspendsAndResumesAreIdempotent()
    {
        var refresh = new RefreshLifecycle();
        var lifecycle = new AppLifecycleCoordinator(refresh, new EraseResumer());
        lifecycle.Startup(Vehicle);

        lifecycle.Suspend();
        lifecycle.Suspend();
        lifecycle.Resume();
        lifecycle.Resume();

        Assert.AreEqual(1, refresh.SuspendCalls);
        Assert.AreEqual(1, refresh.ResumeCalls);
    }

    [TestMethod]
    public void TargetedAutomationCannotBorrowAnotherVehiclesCapabilities()
    {
        var active = AutomationTarget.Create(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        var other = AutomationTarget.Create(Vehicle.Provider, Vehicle.AccountId, "VIN-2");
        var session = new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = active,
            Capabilities = new HashSet<string> { "Lock" },
            GrantedCommands = new HashSet<CommandCase> { CommandCase.Lock },
            ObservedAt = Now
        };

        Assert.IsTrue(session.Allows(active, CommandCase.Lock));
        Assert.IsFalse(session.Allows(other, CommandCase.Lock));
    }

    [TestMethod]
    public void AutomationSchedulesResolveTheMissingSpringHourInTheHomeZone()
    {
        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var rule = new AutomationRule
        {
            Id = "dst",
            Trigger = ScheduleTrigger.Create(2, 30),
            Command = CommandCase.Lock
        };
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = new HashSet<string> { "Lock" },
            GrantedCommands = new HashSet<CommandCase> { CommandCase.Lock },
            HomeTimeZone = zone,
            ScheduleCatchUp = TimeSpan.FromMinutes(15)
        };
        var now = new DateTimeOffset(2026, 3, 29, 1, 5, 0, TimeSpan.Zero);

        var dispatches = AutomationEngine.Evaluate([rule], context, now);

        Assert.AreEqual(1, dispatches.Count);
        Assert.AreEqual(new DateOnly(2026, 3, 29), rule.LastFiredDay);
    }

    [TestMethod]
    public void ProductionAutomationSnapshotCarriesTheResolvedHomeZoneIntoDispatch()
    {
        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var resolved = ResolvedHomeTimeZone.From(zone);
        var snapshot = SelectedAutomationSession.Create(
            Vehicle, Vehicle, new HashSet<CommandCase> { CommandCase.Lock },
            Now, Now, automationEnabled: true, remoteConsent: true, hasGrant: true,
            ownerRequired: false, homeTimeZone: resolved);
        var host = new AutomationHost(
            (_, _) => Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now)),
            Vehicle);
        var rule = new AutomationRule
        {
            Id = "home-zone",
            Trigger = ScheduleTrigger.Create(1, 30),
            Command = CommandCase.Lock
        };
        var utcAt = new DateTimeOffset(2026, 5, 1, 23, 30, 0, TimeSpan.Zero);

        var report = host.Evaluate([rule], snapshot, utcAt);

        Assert.AreEqual(1, report.Due.Count);
        Assert.AreEqual(new DateOnly(2026, 5, 2), report.Outcomes[0].Dispatch.OccurrenceDay);
        Assert.AreEqual(zone.Id, snapshot.HomeTimeZone!.Zone.Id);
    }

    [TestMethod]
    public void FailedSafeAutomationCanRecoverItsOccurrenceButUnsafeClaimsCannotBeReleased()
    {
        var attempts = 0;
        var ledger = new InMemoryAutomationOccurrenceLedger();
        var host = new AutomationHost((_, _) =>
        {
            attempts++;
            return Task.FromResult(new CommandResult(CommandStatus.TransportFailed, string.Empty, Now));
        }, Vehicle, ledger);
        var rule = new AutomationRule
        {
            Id = "retryable",
            Trigger = ScheduleTrigger.Create(9, 0),
            Command = CommandCase.Lock
        };
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = new HashSet<string> { "Lock" },
            GrantedCommands = new HashSet<CommandCase> { CommandCase.Lock }
        };

        host.Evaluate([rule], context, Now);
        host.Evaluate([rule], context, Now);

        Assert.AreEqual(2, attempts);
        Assert.IsNull(rule.LastFiredDay);
        Assert.IsFalse(new InMemoryAutomationOccurrenceLedger().Release("never-claimed"));
        Assert.IsTrue(ledger.TryClaim("unsafe", Now, safeToRepeat: false));
        Assert.IsFalse(ledger.Release("unsafe"));
    }

    [TestMethod]
    public void NotificationPolicyUsesHomeLocalTimeAndAllowsOnlyNavigationDeepLinks()
    {
        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var settings = new NotificationPolicy
        {
            QuietHours = true,
            QuietHoursStartHour = 22,
            QuietHoursEndHour = 7
        }.UseHomeTimeZone(ResolvedHomeTimeZone.From(zone));
        var authority = new ActivationAuthority();
        var now = new DateTimeOffset(2026, 7, 15, 20, 30, 0, TimeSpan.Zero);

        Assert.AreEqual(ActivationStatus.Deferred, authority.Handle(
            new ActivationRequest(NotificationKind.ChargingStarted, "VIN-1", string.Empty), settings, now));
        Assert.IsTrue(NotificationDeepLink.IsAllowed("hisingen://car/powertrain"));
        Assert.IsTrue(NotificationDeepLink.IsAllowed("hisingen://vehicle/VIN-1/charge"));
        Assert.IsFalse(NotificationDeepLink.IsAllowed("hisingen://lock"));
        Assert.IsFalse(NotificationDeepLink.IsAllowed("https://example.invalid/now"));
    }

    [TestMethod]
    public void ProductionNotificationPolicyPathUsesTheResolvedHomeZone()
    {
        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var policy = new NotificationPolicy { QuietHours = true, QuietHoursStartHour = 22 }
            .UseHomeTimeZone(ResolvedHomeTimeZone.From(zone));
        var publisher = new NotificationPublishPolicy();
        var now = new DateTimeOffset(2026, 7, 15, 20, 30, 0, TimeSpan.Zero);
        var draft = new NotificationDraft(
            NotificationKind.ChargingStarted, "Charging started", "Started.", false, "VIN-1");

        var decision = publisher.Evaluate(
            new PublishIntent(draft, string.Empty, false), policy, now);

        Assert.AreEqual(ActivationStatus.Deferred, decision.Status);
        Assert.AreEqual(zone.Id, policy.HomeTimeZone!.Id);
    }

    [TestMethod]
    public void UpdateChannelPinsIdentityArchitectureAndExactTransitions()
    {
        const string pin = "https://updates.example.invalid/x64/Hisingen.appinstaller";
        var expected = new WindowsPackageIdentity(
            WindowsUpdateChannel.PackageName, "CN=Hisingen Release", WindowsPackageArchitecture.X64);
        var installed = expected with { };

        Assert.IsTrue(installed.Matches(expected));
        Assert.IsFalse((expected with { Architecture = WindowsPackageArchitecture.Arm64 }).Matches(expected));
        Assert.IsTrue(WindowsUpdateChannel.Matches(new Uri(pin), pin, WindowsPackageArchitecture.X64));
        Assert.IsFalse(WindowsUpdateChannel.Matches(new Uri(pin), pin, WindowsPackageArchitecture.Arm64));
        Assert.IsFalse(WindowsUpdateChannel.Matches(new Uri(pin + ":bad"), pin));
        Assert.AreEqual(WindowsUpdateState.Checking,
            WindowsUpdateChannel.Transition(WindowsUpdateState.Ready, WindowsUpdateEvent.CheckStarted).State);
        var refused = WindowsUpdateChannel.Transition(
            WindowsUpdateState.UpdateAvailable, WindowsUpdateEvent.InstallAccepted);
        Assert.IsFalse(refused.Accepted);
        Assert.AreEqual(WindowsUpdateState.UpdateAvailable, refused.State);
    }

    [TestMethod]
    public void ProductionUpdaterBindingEnforcesIdentityArchitectureAndChannelTogether()
    {
        const string source = "https://updates.example.invalid/x64/Hisingen.appinstaller";
        var uri = new Uri(source);

        var binding = WindowsUpdateChannel.BindInstalledPackage(
            WindowsUpdateChannel.PackageName,
            "CN=Hisingen Release",
            "X64",
            "x64",
            uri,
            source);

        Assert.IsNotNull(binding);
        Assert.AreEqual(uri, binding!.Source);
        Assert.AreEqual(WindowsPackageArchitecture.X64, binding.Identity.Architecture);
        Assert.IsNull(WindowsUpdateChannel.BindInstalledPackage(
            "Other.Package", "CN=Hisingen Release", "X64", "X64", uri, source));
        Assert.IsNull(WindowsUpdateChannel.BindInstalledPackage(
            WindowsUpdateChannel.PackageName, "Hisingen Release", "X64", "X64", uri, source));
        Assert.IsNull(WindowsUpdateChannel.BindInstalledPackage(
            WindowsUpdateChannel.PackageName, "CN=Hisingen Release", "Arm64", "X64", uri, source));
        Assert.IsNull(WindowsUpdateChannel.BindInstalledPackage(
            WindowsUpdateChannel.PackageName, "CN=Hisingen Release", "Arm64", "Arm64", uri, source));
        Assert.IsNull(WindowsUpdateChannel.BindInstalledPackage(
            WindowsUpdateChannel.PackageName, "CN=Hisingen Release", "X64", "X64", uri,
            source.Replace("/x64/", "/arm64/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ProductionSessionHostClearsLocationsThroughOneCoordinatedOperation()
    {
        var root = Path.Combine(
            AppContext.BaseDirectory, "mai2-location-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var history = new VehicleHistoryStore(Path.Combine(root, "history.sqlite3"));
            var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
            var preferences = new PreferencesStore(Path.Combine(root, "preferences.sqlite3"));
            var coordinator = new VehicleRefreshCoordinator(() => Now);
            var registry = new ProviderRegistry(coordinator, [new Adapter()]);
            var recorder = new TelemetryRecorder(trips, history, preferences);
            var host = new VehicleSessionHost(
                registry,
                recorder,
                history,
                trips,
                preferences,
                new HistoryRetentionPolicy(),
                new CommandReceiptStore(Path.Combine(root, "receipts.sqlite3"), () => Now),
                () => Now);

            history.Append(Vehicle, HistoryKind.Diagnostic, Now,
                """{"latitude":57.7,"longitude":11.9,"status":"fixture"}""");
            trips.SetLocationHistory(Vehicle, enabled: true);
            var refresh = trips.BeginRefresh(Vehicle);
            Assert.IsTrue(trips.Record(refresh!, new TripSample(Now, OdometerKm: 100, Latitude: 57.7, Longitude: 11.9)));

            var removed = host.ClearLocations(Vehicle);

            Assert.AreEqual(2, removed);
            Assert.AreEqual(0, host.ClearLocations(Vehicle));
            Assert.IsFalse(history.Read(Vehicle, HistoryKind.Diagnostic)[0].Payload.Contains(
                "\"latitude\"", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ReadingSnapshot Snapshot(DateTimeOffset at) =>
        new(at, new Dictionary<string, double?> { ["battery"] = 70d }, []);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 5_000 && !condition(); attempt++)
        {
            await Task.Delay(1);
        }

        Assert.IsTrue(condition());
    }

    private static int Count(List<TaskCompletionSource<RefreshOutcome>> runs)
    {
        lock (runs) return runs.Count;
    }

    private sealed class Adapter : IProviderAdapter
    {
        public string Name => Vehicle.Provider;
        public Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
            string accountId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FleetVehicle>>([]);
        public Task<ReadingSnapshot> ReadTelemetryAsync(
            TripHistoryScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(Snapshot(Now));
        public void SignOut(string accountId) { }
    }

    private sealed class Delay
    {
        private readonly object gate = new();
        private readonly List<(TimeSpan Wait, TaskCompletionSource Source)> armed = [];

        public Task Wait(TimeSpan wait, CancellationToken token)
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = token.Register(() => source.TrySetCanceled(token));
            lock (gate) armed.Add((wait, source));
            return source.Task;
        }

        public void Fire()
        {
            lock (gate)
            {
                armed.Last(entry => !entry.Source.Task.IsCompleted).Source.TrySetResult();
            }
        }
    }

    private sealed class RefreshLifecycle : IRefreshLifecycle
    {
        public int SuspendCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        public void Suspend() => SuspendCalls++;
        public void Resume() => ResumeCalls++;
        public void Select(string provider, string account, string vin) { }
        public void InvalidatePrivacy(TripHistoryScope scope) { }
    }

    private sealed class EraseResumer : IPendingEraseResumer
    {
        public int ResumePendingErases() => 0;
    }
}
