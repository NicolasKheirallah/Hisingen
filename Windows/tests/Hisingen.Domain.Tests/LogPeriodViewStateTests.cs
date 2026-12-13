using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class LogPeriodViewStateTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly HistoryRange Range = new(Start, Start.AddDays(1));

    [TestMethod]
    public void PeriodExcludesItsEndAndHiddenTrips()
    {
        var hidden = new DetectedTrip("hidden", "fixture", Start, Start.AddHours(1), 2,
            null, null, null, null, null, null);
        var state = LogPeriodViewState.Create(Range,
            [new(1, Start), new(2, Range.End), new(3, Start.AddMinutes(1))],
            [hidden], [new("at-end", Range.End)], new HashSet<string> { hidden.Id }, false);

        CollectionAssert.AreEqual(new long[] { 3, 1 }, state.Samples.Select(sample => sample.Id).ToArray());
        Assert.IsEmpty(state.Trips);
        Assert.IsEmpty(state.Sessions);
        Assert.AreEqual(LogPeriodStatus.HasData, state.Status);
    }

    [TestMethod]
    public void LargeRangeIsNotSilentlyTruncated()
    {
        var samples = Enumerable.Range(0, LogPeriodViewState.MaxRows + 500)
            .Select(index => new TelemetrySample(index, Start.AddSeconds(index)))
            .ToArray();
        var state = LogPeriodViewState.Create(Range, samples, [], [], new HashSet<string>(), false);
        Assert.AreEqual(samples.Length, state.Samples.Count);
        Assert.AreEqual(LogPeriodStatus.HasData, state.Status);
    }

    [TestMethod]
    public void DistinguishesEmptyPeriodFromNewAndUnreadableStores()
    {
        var hidden = new HashSet<string>();
        Assert.AreEqual(LogPeriodStatus.NeverRecorded,
            LogPeriodViewState.Create(Range, [], [], [], hidden, false).Status);
        Assert.AreEqual(LogPeriodStatus.NothingInRange,
            LogPeriodViewState.Create(Range, [new(1, Range.End)], [], [], hidden, false).Status);
        Assert.AreEqual(LogPeriodStatus.Unreadable,
            LogPeriodViewState.Create(Range, [new(1, Start)], [], [], hidden, true).Status);
    }
}
