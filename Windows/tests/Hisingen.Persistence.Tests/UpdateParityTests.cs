using Hisingen.Persistence.Release;
using Hisingen.Persistence.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// P2-56/P1-97 update wiring: the state machine is the single authority, a failure is retryable,
/// and the automatic checker respects availability, consent, interval and the no-duplicate rule.
/// </summary>
[TestClass]
public sealed class UpdateParityTests
{
    [TestMethod]
    public void AFailedInstallCanRetryFromTheSameChannel()
    {
        var failed = WindowsUpdateChannel.Transition(
            WindowsUpdateState.Installing, WindowsUpdateEvent.InstallFailed);
        Assert.IsTrue(failed.Accepted);
        Assert.AreEqual(WindowsUpdateState.Failed, failed.State);

        var retry = WindowsUpdateChannel.Transition(
            WindowsUpdateState.Failed, WindowsUpdateEvent.InstallStarted);
        Assert.IsTrue(retry.Accepted);
        Assert.AreEqual(WindowsUpdateState.Installing, retry.State);

        var recheck = WindowsUpdateChannel.Transition(
            WindowsUpdateState.Failed, WindowsUpdateEvent.CheckStarted);
        Assert.IsTrue(recheck.Accepted);
        Assert.AreEqual(WindowsUpdateState.Checking, recheck.State);
    }

    [TestMethod]
    public void TheStateMachineKeepsProgressAndARedactedFailureSentence()
    {
        var machine = new WindowsUpdateStateMachine();
        Assert.IsTrue(machine.Apply(WindowsUpdateEvent.CheckStarted).Accepted);
        machine.ReportProgress(35, WindowsUpdatePhase.Downloading, "staging");
        Assert.AreEqual(35, machine.ProgressPercent);

        machine.Fail("access_token=supersecretvalue could not be read");
        Assert.AreEqual(WindowsUpdateState.Failed, machine.State);
        Assert.AreEqual(WindowsUpdatePhase.Failed, machine.Phase);
        Assert.IsTrue(machine.CanRetry);
        Assert.IsNotNull(machine.LastError);
        Assert.IsFalse(machine.LastError!.Contains("supersecretvalue", StringComparison.Ordinal),
            machine.LastError);

        Assert.IsTrue(machine.ResetAfterFailure().Accepted);
        Assert.AreEqual(WindowsUpdateState.Ready, machine.State);
    }

    [TestMethod]
    public void ProgressIsClampedToTheVisibleRange()
    {
        var machine = new WindowsUpdateStateMachine();
        machine.ReportProgress(-10, WindowsUpdatePhase.Downloading);
        Assert.AreEqual(0, machine.ProgressPercent);
        machine.ReportProgress(140, WindowsUpdatePhase.Installing);
        Assert.AreEqual(100, machine.ProgressPercent);
    }

    [TestMethod]
    public void AutomaticChecksRespectAvailabilityConsentIntervalAndNoDuplicateDownloads()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.IsFalse(AutomaticUpdatePolicy.Decide(
            updaterAvailable: false, featureEnabled: true, automaticallyCheck: true,
            automaticallyDownload: true, environmentAllows: true, suspended: false,
            checkInFlight: false, installInFlight: false, state: WindowsUpdateState.Ready,
            lastCompletedCheck: null, now: now, intervalKey: "daily").Check);

        var due = AutomaticUpdatePolicy.Decide(
            true, true, true, false, true, false, false, false, WindowsUpdateState.Ready,
            lastCompletedCheck: now.AddDays(-2), now, "daily");
        Assert.IsTrue(due.Check);

        var notDue = AutomaticUpdatePolicy.Decide(
            true, true, true, false, true, false, false, false, WindowsUpdateState.Ready,
            lastCompletedCheck: now.AddHours(-1), now, "daily");
        Assert.IsFalse(notDue.Check);
        Assert.AreEqual(now.AddHours(23), notDue.NextCheckAt);

        var install = AutomaticUpdatePolicy.Decide(
            true, true, true, true, true, false, false, false,
            WindowsUpdateState.UpdateAvailable, lastCompletedCheck: null, now, "daily");
        Assert.IsTrue(install.Install);
        Assert.IsFalse(install.Check);

        var installing = AutomaticUpdatePolicy.Decide(
            true, true, true, true, true, false, false, false,
            WindowsUpdateState.Installing, lastCompletedCheck: null, now, "daily");
        Assert.IsTrue(installing.IsNoOp);

        var submitted = AutomaticUpdatePolicy.Decide(
            true, true, true, true, true, false, false, true,
            WindowsUpdateState.Submitted, lastCompletedCheck: null, now, "daily");
        Assert.IsTrue(submitted.IsNoOp);

        var manual = AutomaticUpdatePolicy.Decide(
            true, true, true, true, true, false, false, false,
            WindowsUpdateState.Ready, lastCompletedCheck: null, now, "manual");
        Assert.IsTrue(manual.IsNoOp);

        var fixture = AutomaticUpdatePolicy.Decide(
            true, true, true, true, environmentAllows: false, suspended: false,
            checkInFlight: false, installInFlight: false, state: WindowsUpdateState.Ready,
            lastCompletedCheck: null, now: now, intervalKey: "daily");
        Assert.IsTrue(fixture.IsNoOp);
    }

    [TestMethod]
    [DataRow("hour", 1)]
    [DataRow("six_hours", 6)]
    [DataRow("daily", 24)]
    [DataRow("weekly", 168)]
    [DataRow("monthly", 720)]
    public void IntervalKeysKeepTheirStoredDuration(string key, int hours)
    {
        Assert.AreEqual(TimeSpan.FromHours(hours), UpdateCheckIntervals.Duration(key));
        Assert.AreEqual(key, UpdateCheckIntervals.Normalize(key));
    }

    [TestMethod]
    public void AnUnknownIntervalFallsBackToDailyAndManualNeverSchedules()
    {
        Assert.AreEqual("daily", UpdateCheckIntervals.Normalize("sometimes"));
        Assert.AreEqual(TimeSpan.FromDays(1), UpdateCheckIntervals.Duration("sometimes"));
        Assert.IsTrue(UpdateCheckIntervals.IsManual("manual"));
    }

    [TestMethod]
    public void TheChannelLabelNamesTheArchitectureAndIsRemembered()
    {
        var x64 = new Uri("https://updates.example.invalid/x64/Hisingen.appinstaller");
        Assert.AreEqual("x64 App Installer", WindowsUpdateChannel.LabelFor(x64));
        Assert.AreEqual(
            WindowsUpdateChannel.NoChannelLabel,
            WindowsUpdateChannel.LabelFor(new Uri("https://updates.example.invalid/Hisingen.appinstaller")));

        WindowsUpdateChannel.RememberInstalledChannel(x64);
        Assert.AreEqual("x64 App Installer", WindowsUpdateChannel.InstalledChannelLabel);
    }
}
