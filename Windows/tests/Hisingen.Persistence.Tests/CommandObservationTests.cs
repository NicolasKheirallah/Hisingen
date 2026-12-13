using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandObservationTests
{
    private static readonly DateTimeOffset Issued = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("polestar", "account-1", "VIN-1");

    private static ReadingSnapshot Reading(DateTimeOffset fetched, params (string Key, double Value)[] values) =>
        new(fetched, values.ToDictionary(item => item.Key, item => (double?)item.Value), Array.Empty<string>());

    private static CommandReceiptRecord Receipt(CommandCase command, int? requested = null) =>
        new("r", command, Issued, RequestedValue: requested);

    [TestMethod]
    public void CommandsWithoutTelemetryProofAreAcknowledgedSuccesses()
    {
        var timer = Receipt(CommandCase.SetClimateTimer) with
        {
            ProviderStage = ProviderCommandStage.Accepted
        };
        var lockCommand = Receipt(CommandCase.Lock) with
        {
            ProviderStage = ProviderCommandStage.Accepted
        };

        Assert.AreEqual("Acknowledged", CommandObservation.AuditOutcome(timer));
        Assert.AreEqual("Accepted", CommandObservation.AuditOutcome(lockCommand));
        Assert.AreEqual("Confirmed", CommandObservation.AuditOutcome(
            lockCommand with { State = CommandReceiptStatus.Confirmed }));
        Assert.AreEqual("Uncertain", CommandObservation.AuditOutcome(
            timer with { OutcomeUncertain = true }));
    }

    [TestMethod]
    public void ALimitIsProvedOnlyByALaterFetchThatShowsTheRequestedValue()
    {
        var receipt = Receipt(CommandCase.SetChargeTarget, 90);
        var later = Issued.AddSeconds(30);

        Assert.AreEqual(later, CommandObservation.ProofTime(receipt,
            Reading(later, (VolvoProvider.TargetChargeLevelKey, 90))));
        Assert.IsNull(CommandObservation.ProofTime(receipt,
            Reading(later, (VolvoProvider.TargetChargeLevelKey, 100))));
        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(later)));
        Assert.IsNull(CommandObservation.ProofTime(receipt,
            Reading(Issued.AddSeconds(-1), (VolvoProvider.TargetChargeLevelKey, 90))));
        // A receipt filed before the value was stored can never be matched by guesswork.
        Assert.IsNull(CommandObservation.ProofTime(Receipt(CommandCase.SetChargeTarget),
            Reading(later, (VolvoProvider.TargetChargeLevelKey, 90))));
        Assert.AreEqual(later, CommandObservation.ProofTime(Receipt(CommandCase.SetAmpLimit, 16),
            Reading(later, (VolvoProvider.ChargingCurrentLimitKey, 16))));
    }

    [TestMethod]
    public void ClimateNeedsTheCarsOwnReportTimeAfterTheCommand()
    {
        var receipt = Receipt(CommandCase.StartClimate);
        var fetched = Issued.AddMinutes(2);
        double Seconds(DateTimeOffset at) => at.ToUnixTimeSeconds();

        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(fetched,
            (TraySignals.ClimateActiveKey, 1))));
        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(fetched,
            (TraySignals.ClimateActiveKey, 1),
            (NowTelemetry.ClimateReportedAt, Seconds(Issued.AddSeconds(-10))))));
        Assert.AreEqual(Issued.AddMinutes(1), CommandObservation.ProofTime(receipt, Reading(fetched,
            (TraySignals.ClimateActiveKey, 1),
            (NowTelemetry.ClimateReportedAt, Seconds(Issued.AddMinutes(1))))));
    }

    [TestMethod]
    public void AnUnrelatedOpeningCannotConfirmATailgateAction()
    {
        var receipt = Receipt(CommandCase.CloseTailgate);
        var fresh = Issued.AddSeconds(30);
        var tailgate = NowTelemetry.OpeningReportedAt("tailgate");
        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(fresh,
            ("tailgate", (int)DomainOpeningState.Closed),
            (tailgate, Issued.AddSeconds(-1).ToUnixTimeSeconds()),
            ("openingsReportedAtUnixSeconds", fresh.ToUnixTimeSeconds()))));
        Assert.AreEqual(fresh, CommandObservation.ProofTime(receipt, Reading(fresh,
            ("tailgate", (int)DomainOpeningState.Closed), (tailgate, fresh.ToUnixTimeSeconds()))));
    }

    [TestMethod]
    public void CommandsWithNoReadingAreNeverAwaitingProof()
    {
        // Honk & Flash, trunk unlock and stopping a charge override are observable receipts:
        // each has a proof rule below, so none is hidden any more.
        Assert.IsTrue(CommandObservation.CanObserve(CommandCase.HonkAndFlash));
        Assert.IsTrue(CommandObservation.CanObserve(CommandCase.UnlockTrunk));
        Assert.IsTrue(CommandObservation.CanObserve(CommandCase.StopChargingOverride));
        Assert.IsFalse(CommandObservation.CanObserve(CommandCase.SetClimateTimer));
        Assert.IsTrue(CommandObservation.CanObserve(CommandCase.SetChargeTarget));
        Assert.AreEqual(90, CommandObservation.RequestedValue(CommandCase.SetChargeTarget,
            new Dictionary<string, string> { ["percent"] = "90" }));
        Assert.IsNull(CommandObservation.RequestedValue(CommandCase.Lock,
            new Dictionary<string, string> { ["percent"] = "90" }));
    }

    [TestMethod]
    public void UnlockTrunkIsProvedByTheTailgateLockReportedAfterIssue()
    {
        var receipt = Receipt(CommandCase.UnlockTrunk);
        var fetched = Issued.AddMinutes(2);
        var reported = Issued.AddMinutes(1);
        double Seconds(DateTimeOffset at) => at.ToUnixTimeSeconds();

        Assert.AreEqual(reported, CommandObservation.ProofTime(receipt, Reading(fetched,
            ("tailgateLocked", 0), ("locksReportedAtUnixSeconds", Seconds(reported)))));
        // Central unlocking is not trunk unlocking: trunk-only unlock leaves it engaged.
        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(fetched,
            ("isLocked", 0), ("tailgateLocked", 1), ("locksReportedAtUnixSeconds", Seconds(reported)))));
        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(fetched,
            ("tailgateLocked", 0), ("locksReportedAtUnixSeconds", Seconds(Issued.AddSeconds(-1))))));
        // No tailgate lock flag: an open tailgate reported after the command proves it.
        Assert.AreEqual(reported, CommandObservation.ProofTime(receipt, Reading(fetched,
            ("tailgate", (int)DomainOpeningState.Open), ("locksReportedAtUnixSeconds", Seconds(reported)))));
    }

    [TestMethod]
    public void StopChargingOverrideIsProvedByAClearedOverrideOrAScheduledState()
    {
        var receipt = Receipt(CommandCase.StopChargingOverride);
        var later = Issued.AddSeconds(30);

        Assert.AreEqual(later, CommandObservation.ProofTime(receipt,
            Reading(later, (NowTelemetry.ChargingOverride, 0))));
        Assert.IsNull(CommandObservation.ProofTime(receipt,
            Reading(later, (NowTelemetry.ChargingOverride, 1))));
        // Providers without the override flag: scheduled is not override charging.
        Assert.AreEqual(later, CommandObservation.ProofTime(receipt,
            Reading(later, (VehicleReadouts.ChargingStateKey, (int)DomainChargingState.Scheduled))));
        Assert.IsNull(CommandObservation.ProofTime(receipt,
            Reading(later, (VehicleReadouts.ChargingStateKey, (int)DomainChargingState.Charging))));
        Assert.IsNull(CommandObservation.ProofTime(receipt, Reading(later)));
        Assert.IsNull(CommandObservation.ProofTime(receipt,
            Reading(Issued.AddSeconds(-1), (NowTelemetry.ChargingOverride, 0))));
    }

    [TestMethod]
    public void HonkAndFlashIsProvedOnlyByACompletedProviderStage()
    {
        var later = Issued.AddSeconds(30);
        var completed = Receipt(CommandCase.HonkAndFlash) with
        {
            ProviderStage = ProviderCommandStage.Completed
        };

        Assert.AreEqual(later, CommandObservation.ProofTime(completed, Reading(later)));
        Assert.IsNull(CommandObservation.ProofTime(completed,
            Reading(Issued.AddSeconds(-1))));
        Assert.IsNull(CommandObservation.ProofTime(
            Receipt(CommandCase.HonkAndFlash) with { ProviderStage = ProviderCommandStage.Accepted },
            Reading(later)));
        Assert.IsNull(CommandObservation.ProofTime(Receipt(CommandCase.HonkAndFlash), Reading(later)));
        Assert.AreEqual("Completed", CommandObservation.AuditOutcome(completed));
        Assert.AreEqual("Accepted", CommandObservation.AuditOutcome(
            completed with { ProviderStage = ProviderCommandStage.Accepted }));
    }

    [TestMethod]
    public void ConfirmationPollingRunsOnlyForPendingObservableReceiptsInsideTheWindow()
    {
        var pending = Receipt(CommandCase.Lock);
        var delay = CommandObservation.ConfirmationPollDelay(
            [pending, Receipt(CommandCase.HonkAndFlash)], Issued.AddSeconds(1));

        Assert.AreEqual(TimeSpan.FromSeconds(2), CommandObservation.ConfirmationInitialPollDelay);
        Assert.AreEqual(CommandObservation.ConfirmationPollInterval, delay);
        Assert.IsNull(CommandObservation.ConfirmationPollDelay(
            [pending], pending.ConfirmationDeadline));
        Assert.IsNull(CommandObservation.ConfirmationPollDelay(
            [pending with { State = CommandReceiptStatus.Confirmed, ObservedAt = Issued }], Issued));
        Assert.AreEqual(CommandObservation.ConfirmationPollInterval,
            CommandObservation.ConfirmationPollDelay(
                [Receipt(CommandCase.HonkAndFlash)], Issued.AddSeconds(1)));
    }

    [TestMethod]
    public void SettlementFollowsTheStoredStateAndTheWindow()
    {
        var pending = Receipt(CommandCase.Lock);
        Assert.AreEqual(CommandSettlement.Awaiting,
            CommandObservation.Settlement(pending, Issued.AddMinutes(4)));
        Assert.AreEqual(CommandSettlement.Unconfirmed,
            CommandObservation.Settlement(pending, pending.ConfirmationDeadline));
        Assert.AreEqual(CommandSettlement.Confirmed, CommandObservation.Settlement(
            pending with { State = CommandReceiptStatus.Confirmed, ObservedAt = Issued },
            Issued.AddHours(1)));
    }

    [TestMethod]
    public void AVersionTwoStoreKeepsItsReceiptsAndStoresTheRequestedValue()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-observation-{Guid.NewGuid():N}.sqlite3");
        try
        {
            new CommandReceiptStore(path, () => Issued)
                .Save(Vehicle, CommandReceiptRecord.Create("older", CommandCase.Lock, Issued));
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "ALTER TABLE command_receipts DROP COLUMN requested_value; PRAGMA user_version = 2;";
                command.ExecuteNonQuery();
            }

            var upgraded = new CommandReceiptStore(path, () => Issued);
            new CommandReceiptLifecycle(upgraded, () => Issued).File(Vehicle,
                new CommandResult(CommandStatus.Delivered, "limit", Issued), CommandCase.SetChargeTarget, 90);

            Assert.IsNull(upgraded.Read(Vehicle, "older")!.RequestedValue);
            Assert.AreEqual(90, new CommandReceiptStore(path, () => Issued).Read(Vehicle, "limit")!.RequestedValue);
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            {
                File.Delete(file);
            }
        }
    }
}
