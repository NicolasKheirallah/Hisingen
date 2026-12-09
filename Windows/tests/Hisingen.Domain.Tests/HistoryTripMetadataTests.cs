using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HistoryTripMetadataTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void TheNewestHideEventDecidesAndARestoreIsANewerEvent()
    {
        var hidden = TripMetadataRules.ResolveHidden(
        [
            new("trip-a", true, Origin, 1),
            new("trip-b", true, Origin, 2),
            new("trip-a", false, Origin.AddMinutes(1), 3)
        ]);

        Assert.HasCount(1, hidden);
        Assert.IsTrue(hidden.Contains("trip-b"));
        Assert.IsFalse(hidden.Contains("trip-a"));
    }

    [TestMethod]
    public void SequenceBreaksTiesWhenTheStoreClockHasNotMoved()
    {
        var hidden = TripMetadataRules.ResolveHidden(
        [
            new("trip", false, Origin, 2),
            new("trip", true, Origin, 1)
        ]);

        Assert.IsFalse(hidden.Contains("trip"), "The higher sequence is the later edit.");
    }

    [TestMethod]
    public void PurposesKeepTheNewestNonEmptyChoiceAndCanBeCleared()
    {
        var purposes = TripMetadataRules.ResolvePurposes(
        [
            new("trip-a", "Commute", Origin, 1),
            new("trip-b", "Errand", Origin, 2),
            new("trip-a", "Business", Origin.AddMinutes(1), 3),
            new("trip-b", null, Origin.AddMinutes(2), 4)
        ]);

        Assert.AreEqual("Business", purposes["trip-a"]);
        Assert.IsFalse(purposes.ContainsKey("trip-b"));
    }

    [TestMethod]
    public void MalformedOrBlankIdentifiersAreIgnored()
    {
        var hidden = TripMetadataRules.ResolveHidden(
        [
            new(" ", true, Origin, 1),
            new("trip", true, Origin, 2)
        ]);
        var purposes = TripMetadataRules.ResolvePurposes(
        [
            new("", "Commute", Origin, 1),
            new("trip", "   ", Origin, 2)
        ]);

        Assert.HasCount(1, hidden);
        Assert.IsEmpty(purposes);
    }
}
