using Hisingen.App.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent-78 observability helpers: startup milestone formatting and its slow mark, the
/// UI-stall decision (queue delay plus the suspend-capped tick delay), and the refresh
/// enrich timing threshold. These are the pure seams; the timers and dispatcher probes
/// that feed them are exercised only through compilation here.
/// </summary>
[TestClass]
public sealed class ObservabilityLoggingTests
{
    [TestMethod]
    public void StartupMilestoneMarksOnlyDeltasStrictlyOverOneSecondSlow()
    {
        Assert.AreEqual(1_000L, StartupLog.SlowStartupPhaseMs);
        Assert.IsFalse(StartupLog.IsSlowStartupPhase(0));
        Assert.IsFalse(StartupLog.IsSlowStartupPhase(1_000),
            "Exactly one second is not slow; the mark starts above the threshold.");
        Assert.IsTrue(StartupLog.IsSlowStartupPhase(1_001));
        Assert.IsTrue(StartupLog.IsSlowStartupPhase(30_000));
    }

    [TestMethod]
    public void StartupMilestoneFormatCarriesDeltaCumulativeAndSlowMark()
    {
        Assert.AreEqual(
            "deltaMs=42 cumulativeMs=100 slow=false",
            StartupLog.FormatStartupMilestone(42, 100));
        Assert.AreEqual(
            "deltaMs=1500 cumulativeMs=2000 slow=true",
            StartupLog.FormatStartupMilestone(1_500, 2_000));
    }

    [TestMethod]
    public void UiStallQueueDelayLogsStrictlyAboveTwoSeconds()
    {
        Assert.AreEqual(2_000L, StartupLog.UiStallThresholdMs);
        Assert.IsFalse(StartupLog.ShouldLogUiStallQueueDelay(0));
        Assert.IsFalse(StartupLog.ShouldLogUiStallQueueDelay(2_000));
        Assert.IsTrue(StartupLog.ShouldLogUiStallQueueDelay(2_001));
        Assert.IsFalse(StartupLog.ShouldLogUiStallQueueDelay(-1));
    }

    [TestMethod]
    public void UiStallTickDelayStopsAtTheSuspendGapCap()
    {
        Assert.AreEqual(300_000L, StartupLog.UiStallSuspendGapMs);
        Assert.IsFalse(StartupLog.ShouldLogUiStallTickDelay(2_000));
        Assert.IsTrue(StartupLog.ShouldLogUiStallTickDelay(2_001));
        Assert.IsTrue(StartupLog.ShouldLogUiStallTickDelay(300_000),
            "A five-minute tick gap is still a diagnosable stall.");
        Assert.IsFalse(StartupLog.ShouldLogUiStallTickDelay(300_001),
            "Beyond the cap the gap is a suspend or clock change, not a stall.");
    }

    [TestMethod]
    public void UiStallDecisionIsEitherMeasurement()
    {
        Assert.IsFalse(StartupLog.ShouldLogUiStall(0, 0));
        Assert.IsFalse(StartupLog.ShouldLogUiStall(2_000, 2_000));
        Assert.IsTrue(StartupLog.ShouldLogUiStall(2_001, 0), "A late tick alone earns the line.");
        Assert.IsTrue(StartupLog.ShouldLogUiStall(0, 2_001), "A starved probe alone earns the line.");
        Assert.IsFalse(StartupLog.ShouldLogUiStall(600_000, 0),
            "An over-cap tick gap alone does not earn the line.");
        Assert.IsTrue(StartupLog.ShouldLogUiStall(600_000, 2_001),
            "The queue delay still earns it when the tick gap is over the cap.");
    }

    [TestMethod]
    public void UiStallFormatCarriesBothDelaysAndTimestamps()
    {
        var enqueuedAt = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        var ranAt = enqueuedAt.AddMilliseconds(2_500);

        Assert.AreEqual(
            "tickDelayMs=2500 queueDelayMs=2500 enqueuedAt=2026-12-11T08:00:00.0000000+00:00 ranAt=2026-12-11T08:00:02.5000000+00:00",
            StartupLog.FormatUiStall(2_500, 2_500, enqueuedAt, ranAt));
    }

    [TestMethod]
    public void EnrichTimingLogsStrictlyOverThresholdOrWhenFaulted()
    {
        Assert.AreEqual(250L, StartupLog.EnrichLogThresholdMs);
        Assert.IsFalse(StartupLog.ShouldLogEnrichDuration(0, faulted: false));
        Assert.IsFalse(StartupLog.ShouldLogEnrichDuration(250, faulted: false),
            "Exactly at the threshold a stage stays unlogged.");
        Assert.IsTrue(StartupLog.ShouldLogEnrichDuration(251, faulted: false));
        Assert.IsTrue(StartupLog.ShouldLogEnrichDuration(0, faulted: true),
            "A faulted stage always earns its timing line.");
    }

    [TestMethod]
    public void EnrichStageFormatNamesTheOperationWithoutValues()
    {
        Assert.AreEqual(
            "operation=charger-read durationMs=251 faulted=false",
            StartupLog.FormatEnrichStage("charger-read", 251, faulted: false));
        Assert.AreEqual(
            "operation=automation-tail durationMs=3 faulted=true",
            StartupLog.FormatEnrichStage("automation-tail", 3, faulted: true));
    }

    [TestMethod]
    public void MilestoneInfoLineKeepsStageAndTimingAndRedactsTokenLikeValues()
    {
        var lines = new List<string>();
        var previousSink = StartupLog.Sink;
        var previousInfoSink = StartupLog.InfoSink;
        StartupLog.Sink = lines.Add;
        StartupLog.InfoSink = lines.Add;
        try
        {
            StartupLog.Info(
                "startup-xaml",
                StartupLog.FormatStartupMilestone(42, 100) + " token=ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd");
        }
        finally
        {
            StartupLog.Sink = previousSink;
            StartupLog.InfoSink = previousInfoSink;
        }

        Assert.AreEqual(1, lines.Count);
        StringAssert.Contains(lines[0], "startup-xaml");
        StringAssert.Contains(lines[0], "INFO");
        StringAssert.Contains(lines[0], "deltaMs=42");
        Assert.IsFalse(
            lines[0].Contains("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd", StringComparison.Ordinal),
            "The milestone line must not carry the token-like value verbatim: " + lines[0]);
    }
}
