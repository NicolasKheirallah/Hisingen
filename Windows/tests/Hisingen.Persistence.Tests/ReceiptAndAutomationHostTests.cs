using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ReceiptAndAutomationHostTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private static readonly TripHistoryScope OtherAccount = new("volvo", "account-2", "VIN-1");
    private static readonly TripHistoryScope OtherProvider = new("polestar", "account-1", "VIN-1");
    private static readonly TripHistoryScope OtherVin = new("volvo", "account-1", "VIN-2");

    private string receiptPath = null!;
    private string occurrencePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hisingen-receipt-test-{Guid.NewGuid():N}");
        receiptPath = root + "-receipts.sqlite3";
        occurrencePath = root + "-occurrences.sqlite3";
    }

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var path in new[]
        {
            receiptPath, receiptPath + "-wal", receiptPath + "-shm",
            occurrencePath, occurrencePath + "-wal", occurrencePath + "-shm"
        })
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ReceiptsSurviveReopenAndAreScopedToProviderAccountAndVin()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        var receipt = CommandReceiptRecord.Create("receipt-1", CommandCase.Lock, Epoch);
        Assert.IsTrue(store.Save(Vehicle, receipt));
        Assert.IsFalse(store.Save(Vehicle, receipt));

        var reopened = new CommandReceiptStore(receiptPath, () => clock);
        var pending = reopened.ReadPending(Vehicle);
        Assert.HasCount(1, pending);
        Assert.AreEqual(receipt, pending[0]);
        Assert.HasCount(1, reopened.ReadPending(new TripHistoryScope("volvo", "account-1", " vin-1 ")));
        Assert.IsEmpty(reopened.ReadPending(OtherAccount));
        Assert.IsEmpty(reopened.ReadPending(OtherProvider));
        Assert.IsEmpty(reopened.ReadPending(OtherVin));

        using var connection = OpenForTest(receiptPath);
        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode";
        Assert.AreEqual("wal", journal.ExecuteScalar() as string);
        journal.CommandText = "PRAGMA integrity_check";
        Assert.AreEqual("ok", journal.ExecuteScalar() as string);
    }

    [TestMethod]
    public void AnUncertainReceiptSurvivesUpgradeAndCanBeDismissedWithoutLosingObservation()
    {
        var store = new CommandReceiptStore(receiptPath, () => Epoch);
        store.Save(Vehicle, CommandReceiptRecord.Create("older", CommandCase.Lock, Epoch.AddMinutes(-1)));
        using (var connection = OpenForTest(receiptPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                ALTER TABLE command_receipts DROP COLUMN outcome_uncertain;
                ALTER TABLE command_receipts DROP COLUMN dismissed;
                ALTER TABLE command_receipts DROP COLUMN requested_value;
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        var upgraded = new CommandReceiptStore(receiptPath, () => Epoch.AddSeconds(5));
        Assert.IsFalse(upgraded.Read(Vehicle, "older")!.OutcomeUncertain);
        var lifecycle = new CommandReceiptLifecycle(upgraded, () => Epoch.AddSeconds(5));
        lifecycle.File(Vehicle, new CommandResult(CommandStatus.UnknownOutcome, "uncertain", Epoch), CommandCase.Lock);

        Assert.IsTrue(upgraded.ReadForNow(Vehicle).First().OutcomeUncertain);
        Assert.IsFalse(lifecycle.CanUndo(Vehicle, "uncertain"));
        Assert.IsFalse(upgraded.Dismiss(OtherVin, "uncertain"));
        Assert.IsTrue(upgraded.Dismiss(Vehicle, "uncertain"));
        Assert.AreEqual("older", upgraded.ReadForNow(Vehicle).Single().ReceiptId);
        Assert.IsTrue(lifecycle.Observe(Vehicle, "uncertain", Epoch.AddSeconds(2)).Changed);
        Assert.AreEqual(CommandReceiptStatus.Confirmed, upgraded.Read(Vehicle, "uncertain")!.State);
    }

    [TestMethod]
    public void ConfirmObservedNeedsAnExplicitTimestampAndNeverComesFromSave()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        Assert.IsTrue(store.Save(Vehicle, CommandReceiptRecord.Create("r", CommandCase.Lock, Epoch)));
        Assert.AreEqual(CommandReceiptStatus.Pending, store.Read("r")!.State);

        Assert.IsFalse(store.ConfirmObserved("r", Epoch.AddSeconds(-1)));
        Assert.IsFalse(store.ConfirmObserved(OtherAccount, "r", Epoch.AddSeconds(1)));
        Assert.IsTrue(store.ConfirmObserved("r", Epoch.AddSeconds(10)));
        var confirmed = store.Read("r")!;
        Assert.AreEqual(CommandReceiptStatus.Confirmed, confirmed.State);
        Assert.AreEqual<DateTimeOffset?>(Epoch.AddSeconds(10), confirmed.ObservedAt);
        Assert.IsEmpty(store.ReadPending(Vehicle));
        Assert.IsFalse(store.ConfirmObserved("r", Epoch.AddSeconds(20)));

        // Re-filing cannot downgrade a confirmed receipt or confirm one without an observation.
        Assert.IsFalse(store.Save(Vehicle, CommandReceiptRecord.Create("r", CommandCase.Lock, Epoch)));
        Assert.AreEqual(CommandReceiptStatus.Confirmed, store.Read("r")!.State);
        Assert.ThrowsExactly<ArgumentException>(() =>
            store.Save(Vehicle, confirmed with { ReceiptId = "fabricated", ObservedAt = null }));

        Assert.IsTrue(store.Save(OtherAccount, CommandReceiptRecord.Create("scoped", CommandCase.Lock, Epoch)));
        Assert.IsFalse(store.ConfirmObserved(Vehicle, "scoped", Epoch.AddSeconds(1)));
        Assert.IsTrue(store.ConfirmObserved(OtherAccount, "scoped", Epoch.AddSeconds(1)));
    }

    [TestMethod]
    public void ExpireStaleOnlyExpiresPendingReceiptsPastTheConfirmationWindow()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        store.Save(Vehicle, CommandReceiptRecord.Create("r1", CommandCase.Lock, Epoch));
        store.Save(Vehicle, CommandReceiptRecord.Create("r2", CommandCase.CloseWindows, Epoch));

        clock = Epoch.AddMinutes(5).AddTicks(-1);
        Assert.AreEqual(0, store.ExpireStale(clock));
        Assert.HasCount(2, store.ReadPending(Vehicle));
        Assert.IsTrue(store.ConfirmObserved("r1", clock));

        clock = Epoch.AddMinutes(5);
        Assert.AreEqual(1, store.ExpireStale(clock));
        var expired = store.Read("r2")!;
        Assert.AreEqual(CommandReceiptStatus.Expired, expired.State);
        Assert.AreEqual<DateTimeOffset?>(clock, expired.ExpiredAt);
        Assert.IsEmpty(store.ReadPending(Vehicle));
        Assert.IsFalse(store.ConfirmObserved("r2", clock));

        store.Save(Vehicle, CommandReceiptRecord.Create("r3", CommandCase.Lock, Epoch));
        Assert.IsFalse(store.ConfirmObserved("r3", clock));
        Assert.AreEqual(1, store.ExpireStale(clock));
    }

    [TestMethod]
    public void EraseAllLocalDataRemovesEveryReceiptAndTruncatesTheJournal()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        Assert.IsTrue(store.Save(Vehicle, CommandReceiptRecord.Create("private-receipt-a", CommandCase.Lock, Epoch)));
        Assert.IsTrue(store.Save(OtherVin, CommandReceiptRecord.Create("private-receipt-b", CommandCase.Lock, Epoch)));

        Assert.AreEqual(2, store.EraseAllLocalData());

        Assert.IsNull(store.Read("private-receipt-a"));
        Assert.IsNull(store.Read("private-receipt-b"));
        Assert.IsEmpty(store.ReadForNow(Vehicle));
        Assert.IsEmpty(store.ReadForNow(OtherVin));
        Assert.IsFalse(ContainsBytes(receiptPath, "private-receipt-a"));
        Assert.IsFalse(ContainsBytes(receiptPath, "private-receipt-b"));

        // A full erase leaves a usable ledger for the next delivered command.
        Assert.IsTrue(store.Save(Vehicle, CommandReceiptRecord.Create("after-erase", CommandCase.Lock, Epoch)));
        Assert.AreEqual("after-erase", store.ReadPending(Vehicle).Single().ReceiptId);
    }

    [TestMethod]
    public void ScopedAndAccountReceiptEraseKeepUnrelatedRows()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        store.Save(Vehicle, CommandReceiptRecord.Create("vehicle", CommandCase.Lock, Epoch));
        store.Save(OtherVin, CommandReceiptRecord.Create("other-vin", CommandCase.Lock, Epoch));
        store.Save(OtherAccount, CommandReceiptRecord.Create("other-account", CommandCase.Lock, Epoch));
        store.Save(OtherProvider, CommandReceiptRecord.Create("other-provider", CommandCase.Lock, Epoch));

        Assert.AreEqual(1, store.Erase(Vehicle));
        Assert.IsNull(store.Read("vehicle"));
        Assert.IsNotNull(store.Read("other-vin"));
        Assert.IsNotNull(store.Read("other-account"));
        Assert.IsNotNull(store.Read("other-provider"));

        Assert.AreEqual(1, store.EraseAccount("volvo", "account-1"));
        Assert.IsNull(store.Read("other-vin"));
        Assert.IsNotNull(store.Read("other-account"));
        Assert.IsNotNull(store.Read("other-provider"));
    }

    [TestMethod]
    public void EveryOpenReceiptStaysVisibleUntilItIsHandled()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        store.Save(Vehicle, CommandReceiptRecord.Create("first", CommandCase.Lock, Epoch));
        store.Save(Vehicle, CommandReceiptRecord.Create("second", CommandCase.StartClimate, Epoch.AddSeconds(5)));
        store.Save(Vehicle, CommandReceiptRecord.Create("third", CommandCase.SetChargeTarget, Epoch.AddSeconds(10))
            with
        { RequestedValue = 80 });

        var open = store.ReadForNow(Vehicle);
        CollectionAssert.AreEqual(new[] { "third", "second", "first" },
            open.Select(record => record.ReceiptId).ToArray());
        Assert.AreEqual(80, open[0].RequestedValue);
        Assert.AreEqual(CommandCase.StartClimate, open[1].Command);

        Assert.IsTrue(store.Dismiss(Vehicle, "second"));
        CollectionAssert.AreEqual(new[] { "third", "first" },
            store.ReadForNow(Vehicle).Select(record => record.ReceiptId).ToArray());

        clock = Epoch.AddMinutes(6);
        // The dismissed receipt still holds a pending row; dismissal only hides it from Now.
        Assert.AreEqual(3, store.ExpireStale(clock));
        Assert.IsEmpty(store.ReadForNow(Vehicle));
        Assert.AreEqual(CommandReceiptStatus.Expired, store.Read("first")!.State);
    }

    [TestMethod]
    public void UndoWindowClosesAtThirtySeconds()
    {
        var store = new CommandReceiptStore(receiptPath);
        var receipt = CommandReceiptRecord.Create("undo", CommandCase.Lock, Epoch);
        Assert.AreEqual(Epoch.AddSeconds(30), receipt.UndoExpiresAt);
        Assert.AreEqual(Epoch.AddMinutes(5), receipt.ConfirmationDeadline);
        Assert.IsTrue(store.Save(Vehicle, receipt));

        Assert.IsTrue(store.CanUndo("undo", Epoch));
        Assert.IsTrue(store.CanUndo("undo", Epoch.AddSeconds(30).AddTicks(-1)));
        Assert.IsFalse(store.CanUndo("undo", Epoch.AddSeconds(30)));
        Assert.IsFalse(store.CanUndo("unknown", Epoch));

        var expired = CommandReceiptRecord.Create("old", CommandCase.Lock, Epoch.AddMinutes(-10)) with
        {
            State = CommandReceiptStatus.Expired,
            ExpiredAt = Epoch.AddMinutes(-5)
        };
        Assert.IsTrue(store.Save(Vehicle, expired));
        Assert.IsFalse(store.CanUndo("old", Epoch));

        Assert.IsFalse(CommandReceiptStore.IsUndoable(CommandCase.SetChargeTarget));
        Assert.IsTrue(store.Save(Vehicle,
            CommandReceiptRecord.Create("not-reversible", CommandCase.SetChargeTarget, Epoch)));
        Assert.IsFalse(store.CanUndo("not-reversible", Epoch));
    }

    [TestMethod]
    public void OccurrenceIsClaimedBeforeTheDispatcherRuns()
    {
        var ledger = new InMemoryAutomationOccurrenceLedger();
        var dispatch = new AutomationDispatch("morning", CommandCase.Lock, Epoch, "schedule 12:00");
        var key = AutomationHost.OccurrenceKey(dispatch);
        var claimedAtDispatch = false;
        var host = new AutomationHost((command, scope) =>
        {
            claimedAtDispatch = ledger.Contains(key);
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, "r1", Epoch));
        }, Vehicle, ledger);

        host.Dispatch(dispatch);

        Assert.IsTrue(claimedAtDispatch);
        Assert.IsTrue(ledger.Contains(key));
        Assert.IsTrue(host.Outcomes.Single().Sent);
        Assert.AreEqual(key, host.Outcomes.Single().OccurrenceKey);
    }

    [TestMethod]
    public void ADuplicateOccurrenceIsSuppressed()
    {
        var ledger = new InMemoryAutomationOccurrenceLedger();
        var calls = 0;
        var host = new AutomationHost((command, scope) =>
        {
            calls++;
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, $"r{calls}", Epoch));
        }, Vehicle, ledger);
        var dispatch = new AutomationDispatch("morning", CommandCase.Lock, Epoch, "schedule 12:00");

        host.Dispatch(dispatch);
        host.Dispatch(dispatch);

        Assert.AreEqual(1, calls);
        Assert.HasCount(2, host.Outcomes);
        Assert.IsFalse(host.Outcomes[0].Suppressed);
        Assert.IsTrue(host.Outcomes[1].Suppressed);
        Assert.IsFalse(host.IsStopped);
    }

    [TestMethod]
    public void ARefusalStopsTheRemainingRoutineSteps()
    {
        var calls = new List<CommandCase>();
        var host = new AutomationHost((command, scope) =>
        {
            calls.Add(command);
            var refused = calls.Count == 2;
            return Task.FromResult(new CommandResult(
                refused ? CommandStatus.DeniedCapability : CommandStatus.Delivered,
                refused ? string.Empty : $"r{calls.Count}", Epoch));
        }, Vehicle);
        var routine = new Routine
        {
            Name = "leave",
            Steps =
            [
                new RoutineStep(CommandCase.StartClimate, true),
                new RoutineStep(CommandCase.SetChargeTarget, true),
                new RoutineStep(CommandCase.CloseWindows, true),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };

        routine.Run(host, Epoch);

        CollectionAssert.AreEqual(
            new[] { CommandCase.StartClimate, CommandCase.SetChargeTarget }, calls.ToArray());
        Assert.IsTrue(host.IsStopped);
        Assert.HasCount(4, host.Outcomes);
        Assert.IsTrue(host.Outcomes[2].Suppressed);
        Assert.IsTrue(host.Outcomes[3].Suppressed);
    }

    [TestMethod]
    public void SafeRepeatFailuresReleaseTheOccurrenceButOthersStayClaimed()
    {
        var safeLedger = new InMemoryAutomationOccurrenceLedger();
        var safeCalls = 0;
        var safeHost = new AutomationHost((command, scope) =>
        {
            safeCalls++;
            return Task.FromResult(new CommandResult(CommandStatus.TransportFailed, string.Empty, Epoch));
        }, Vehicle, safeLedger);
        var safe = new AutomationDispatch("lock", CommandCase.Lock, Epoch, "routine step 1");
        var safeKey = AutomationHost.OccurrenceKey(safe);

        safeHost.Dispatch(safe);
        Assert.IsFalse(safeLedger.Contains(safeKey));
        safeHost.Reset();
        safeHost.Dispatch(safe);
        Assert.AreEqual(2, safeCalls);

        var otherLedger = new InMemoryAutomationOccurrenceLedger();
        var otherCalls = 0;
        var otherHost = new AutomationHost((command, scope) =>
        {
            otherCalls++;
            return Task.FromResult(new CommandResult(CommandStatus.TransportFailed, string.Empty, Epoch));
        }, Vehicle, otherLedger);
        var other = new AutomationDispatch("target", CommandCase.SetChargeTarget, Epoch, "routine step 1");
        var otherKey = AutomationHost.OccurrenceKey(other);

        otherHost.Dispatch(other);
        Assert.IsTrue(otherLedger.Contains(otherKey));
        otherHost.Reset();
        otherHost.Dispatch(other);
        Assert.AreEqual(1, otherCalls);
    }

    [TestMethod]
    public void EvaluateDispatchesDueTriggersThroughTheInjectedCommandPath()
    {
        var requests = new List<CommandRequest>();
        var host = new AutomationHost(
            (request, verifier, sink, variantSupported, cancellationToken) =>
            {
                requests.Add(request);
                return Task.FromResult(new CommandResult(CommandStatus.Delivered, $"r{requests.Count}", Epoch));
            },
            Vehicle, new Verifier(), new Sink());
        var rule = new AutomationRule
        {
            Id = "morning",
            Trigger = ScheduleTrigger.Create(12, 0),
            Command = CommandCase.Lock
        };
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = new HashSet<string>(new[] { "Lock" }, StringComparer.Ordinal),
            GrantedCommands = new HashSet<CommandCase>(new[] { CommandCase.Lock })
        };

        var report = host.Evaluate(new AutomationHostEvaluation([rule], context, Epoch));

        Assert.HasCount(1, report.Due);
        Assert.HasCount(1, requests);
        Assert.AreEqual(CommandCase.Lock, requests[0].Case);
        Assert.AreEqual(Vehicle, requests[0].Scope);
        Assert.AreEqual("Lock", requests[0].Capability);
        Assert.IsTrue(report.DeliveredAll);
        Assert.AreEqual<DateOnly?>(new DateOnly(2026, 8, 1), rule.LastFiredDay);

        Assert.IsEmpty(host.Evaluate(new AutomationHostEvaluation([rule], context, Epoch)).Due);
    }

    [TestMethod]
    public void DurableOccurrenceLedgerSuppressesAReplayAcrossReopen()
    {
        var dispatch = new AutomationDispatch("morning", CommandCase.Lock, Epoch, "schedule 12:00");
        var key = AutomationHost.OccurrenceKey(dispatch);
        var first = new SqliteAutomationOccurrenceLedger(occurrencePath);
        Assert.IsTrue(first.TryClaim(key, Epoch, safeToRepeat: false));

        var reopened = new SqliteAutomationOccurrenceLedger(occurrencePath);
        Assert.IsTrue(reopened.Contains(key));
        Assert.IsFalse(reopened.TryClaim(key, Epoch, safeToRepeat: false));
        Assert.IsFalse(reopened.Release(key));

        var repeatable = key + "|retry";
        Assert.IsTrue(reopened.TryClaim(repeatable, Epoch, safeToRepeat: true));
        Assert.IsTrue(reopened.Release(repeatable));
        Assert.IsFalse(reopened.Contains(repeatable));
    }

    private static bool ContainsBytes(string path, string value)
    {
        var needle = System.Text.Encoding.UTF8.GetBytes(value);
        foreach (var candidate in new[] { path, path + "-wal" })
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            if (File.ReadAllBytes(candidate).AsSpan().IndexOf(needle) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static SqliteConnection OpenForTest(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private sealed class Verifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class Sink : IProviderCommandSink
    {
        public Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope, IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant, CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderDelivery(true, "remote-receipt", null));
    }
}
