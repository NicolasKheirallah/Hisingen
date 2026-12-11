using Hisingen.App.Platform;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Freeze observability: the deferred-projection drain reports how many offers it coalesced,
/// a Log recompute only earns a timing line over the threshold, and crash-dump naming and
/// retention are pure. The dump writer itself is exercised only through compilation and the
/// hooks, never by dumping the test host.
/// </summary>
[TestClass]
public sealed class FreezeObservabilityTests
{
    [TestMethod]
    public void LatestPendingReportsCoalescedOffersAndResetsOnTake()
    {
        var pending = new LatestPending<string>();

        Assert.IsTrue(pending.Offer("first"), "The first offer queues the drain.");
        Assert.IsFalse(pending.Offer("second"), "A queued offer only replaces the pending item.");
        Assert.IsFalse(pending.Offer("third"), "A queued offer only replaces the pending item.");

        var taken = pending.TakeWithCoalescedCount();
        Assert.AreEqual("third", taken.Item, "The drain applies the latest snapshot.");
        Assert.AreEqual(2, taken.CoalescedOffers,
            "Two offers were coalesced into the queued drain.");

        var drained = pending.TakeWithCoalescedCount();
        Assert.IsNull(drained.Item, "The slot is empty after the drain.");
        Assert.AreEqual(0, drained.CoalescedOffers, "The count resets with the take.");

        Assert.IsTrue(pending.Offer("fourth"), "After the drain, the next offer queues again.");
        var next = pending.TakeWithCoalescedCount();
        Assert.AreEqual("fourth", next.Item);
        Assert.AreEqual(0, next.CoalescedOffers, "A drain with no replacements reports zero.");
    }

    [TestMethod]
    public void LatestPendingTakeStillClearsTheCoalescedCount()
    {
        var pending = new LatestPending<string>();

        Assert.IsTrue(pending.Offer("first"));
        Assert.IsFalse(pending.Offer("second"));
        Assert.AreEqual("second", pending.Take(), "Take still returns only the latest item.");

        Assert.IsTrue(pending.Offer("third"));
        var taken = pending.TakeWithCoalescedCount();
        Assert.AreEqual("third", taken.Item);
        Assert.AreEqual(0, taken.CoalescedOffers,
            "Take discarded the earlier count instead of leaking it into the next drain.");
    }

    [TestMethod]
    public void LatestPendingClearRetainsItemAndCoalescedCount()
    {
        var pending = new LatestPending<string>();

        Assert.IsTrue(pending.Offer("first"));
        Assert.IsFalse(pending.Offer("second"));
        pending.Clear();

        var taken = pending.TakeWithCoalescedCount();
        Assert.AreEqual("second", taken.Item,
            "Clear re-arms the queue for the inline fallback without dropping the item.");
        Assert.AreEqual(1, taken.CoalescedOffers,
            "The inline fallback reports the offers coalesced into the item it drains.");
    }

    [TestMethod]
    public void LogRecomputeLoggingStartsStrictlyAboveFiftyMilliseconds()
    {
        Assert.AreEqual(50L, LogPage.RecomputeLogThresholdMs);
        Assert.IsFalse(LogPage.ShouldLogRecomputeDuration(0));
        Assert.IsFalse(LogPage.ShouldLogRecomputeDuration(49));
        Assert.IsFalse(LogPage.ShouldLogRecomputeDuration(50),
            "Exactly at the threshold a recompute does not freeze the panel and stays unlogged.");
        Assert.IsTrue(LogPage.ShouldLogRecomputeDuration(51));
        Assert.IsTrue(LogPage.ShouldLogRecomputeDuration(5_000));
    }

    [TestMethod]
    public void CrashDumpFileNameIsTimestampedWithTheProcessId()
    {
        var timestamp = new DateTimeOffset(2026, 12, 9, 13, 5, 2, 123, TimeSpan.Zero);

        Assert.AreEqual(
            "hisingen-20261209-130502123-4242.dmp",
            UnhandledExceptionHooks.CrashDumpFileName(timestamp, 4242));
    }

    [TestMethod]
    public void CrashDumpPathSitsInTheDumpsFolderUnderTheLogDirectory()
    {
        var timestamp = new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
        var logDirectory = Path.Combine("logs");

        Assert.AreEqual(
            Path.Combine(logDirectory, "dumps", "hisingen-20261210-080000000-7.dmp"),
            UnhandledExceptionHooks.CrashDumpPath(logDirectory, timestamp, 7));
        Assert.AreEqual(
            Path.Combine(logDirectory, "dumps"),
            UnhandledExceptionHooks.CrashDumpDirectory(logDirectory));
    }

    [TestMethod]
    public void CrashDumpRetentionKeepsOnlyTheThreeNewest()
    {
        var dumps = Path.Combine("logs", "dumps");
        string Dump(int day) => Path.Combine(dumps, $"hisingen-202612{day:00}-080000000-7.dmp");
        var paths = new[] { Dump(2), Dump(5), Dump(1), Dump(4), Dump(3) };

        var stale = UnhandledExceptionHooks.SelectCrashDumpsToDelete(paths);

        CollectionAssert.AreEqual(new[] { Dump(2), Dump(1) }, stale.ToArray(),
            "Only the three newest dumps survive; the rest are deleted newest-first.");
        Assert.AreEqual(3, UnhandledExceptionHooks.MaxCrashDumpsKept);
    }

    [TestMethod]
    public void CrashDumpRetentionDeletesNothingAtOrBelowTheLimit()
    {
        var dumps = Path.Combine("logs", "dumps");
        string Dump(int day) => Path.Combine(dumps, $"hisingen-202612{day:00}-080000000-7.dmp");

        Assert.AreEqual(0, UnhandledExceptionHooks.SelectCrashDumpsToDelete(
            new[] { Dump(1), Dump(2), Dump(3) }).Count);
        Assert.AreEqual(0, UnhandledExceptionHooks.SelectCrashDumpsToDelete(
            Array.Empty<string>()).Count);
        Assert.AreEqual(0, UnhandledExceptionHooks.SelectCrashDumpsToDelete(
            new[] { string.Empty, "  " }).Count, "Blank entries are not dumps to delete.");
    }
}
