using System.Reflection;
using Hisingen.Persistence.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Fix C regression tests: the quiet-hours-deferred recurring-report occurrence keys
/// held by the App must be bounded (oldest-first trim), not an add-only HashSet that
/// grows for the process lifetime. The App field is the Persistence BoundedFiredSet
/// already used for fired calendar occurrences, so its semantics are pinned here
/// along with the App wiring.
/// </summary>
[TestClass]
public sealed class DeferredRecurringReportBoundTests
{
    // BoundedFiredSet's documented limit (AutomationEngine.cs).
    private const int Limit = 4096;

    [TestMethod]
    public void BoundedSetEvictsOldestBeyondItsLimitAndRejectsDuplicates()
    {
        var occurrences = new BoundedFiredSet();
        for (var index = 0; index <= Limit; index++)
        {
            Assert.IsTrue(occurrences.Add($"report|{index}"));
        }

        Assert.AreEqual(Limit, occurrences.Count);
        Assert.IsFalse(occurrences.Contains("report|0"),
            "The oldest occurrence key must be evicted once the bound is exceeded.");
        Assert.IsTrue(occurrences.Contains($"report|{Limit}"));
        Assert.IsFalse(occurrences.Add($"report|{Limit}"),
            "Re-adding a present key stays a no-op, matching the HashSet it replaces.");
        Assert.AreEqual(Limit, occurrences.Count);
    }

    [TestMethod]
    public void AppHoldsDeferredReportOccurrencesInTheBoundedSet()
    {
        var field = typeof(global::Hisingen.App.App).GetField(
            "deferredRecurringReportOccurrences",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.IsNotNull(field, "The deferred-report occurrence set must stay on App.");
        Assert.AreEqual(typeof(BoundedFiredSet), field!.FieldType,
            "Deferred report occurrences must use the bounded set, not an unbounded HashSet.");
    }
}
