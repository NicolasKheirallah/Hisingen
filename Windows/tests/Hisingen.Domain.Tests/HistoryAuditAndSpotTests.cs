using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HistoryAuditAndSpotTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AverageSpotIsTimeWeightedAndLeavesMissingSlotsUnpriced()
    {
        var prices = new[]
        {
            new PlannerPriceSlot(Start, Start.AddHours(1), 1.0),
            new PlannerPriceSlot(Start.AddHours(2), Start.AddHours(3), 3.0)
        };

        Assert.AreEqual(1.0, HistoryInsights.AverageSpotPrice(
            prices, Start, Start.AddHours(1))!.Value, 1e-9);
        Assert.AreEqual(2.0, HistoryInsights.AverageSpotPrice(
            prices, Start, Start.AddHours(3))!.Value, 1e-9,
            "Only covered time is averaged; the missing hour is not a zero.");
        Assert.IsNull(HistoryInsights.AverageSpotPrice(
            prices, Start.AddHours(4), Start.AddHours(5)));
    }

    [TestMethod]
    public void AcknowledgedCommandsCountAsSuccesses()
    {
        var summary = HistoryInsights.SummarizeCommandAudit(
        [
            ("Timer", "Acknowledged", null),
            ("Timer", "acknowledged", null),
            ("Lock", "Accepted", null)
        ]);

        Assert.AreEqual(2, summary.Succeeded);
        Assert.AreEqual(1, summary.Failed);
    }

    [TestMethod]
    public void CommandAuditCountsConfirmedCompletedAndSuccessAsSuccesses()
    {
        var summary = HistoryInsights.SummarizeCommandAudit(
        [
            ("Lock", "Confirmed", 120d),
            ("Lock", "Completed", 80d),
            ("Climate", "success", null),
            ("Climate", "DeniedScope", 40d),
            ("Charge", "TransportFailed", double.NaN)
        ]);

        Assert.AreEqual(5, summary.Total);
        Assert.AreEqual(3, summary.Succeeded);
        Assert.AreEqual(2, summary.Failed);
        Assert.AreEqual(0.6, summary.SuccessRate!.Value, 1e-9);
        Assert.AreEqual(80.0, summary.AverageLatencyMs!.Value, 1e-9,
            "Only finite, non-negative latencies feed the average.");
        Assert.AreEqual("Climate", summary.MostUsed, "Ties break by command name.");
        Assert.AreEqual(2, summary.MostUsedCount);
        CollectionAssert.AreEqual(new[] { "Climate", "Lock", "Charge" },
            summary.Commands.Select(command => command.Name).ToArray());
        Assert.AreEqual(2, summary.Commands[1].Succeeded);
    }

    [TestMethod]
    public void ReportTripPriceRetailsRawMarketSeriesOnceAndLeavesAllInAlone()
    {
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic, 50, 0, true);

        Assert.AreEqual(3.125, HistoryInsights.ReportTripPrice(2.0, false, policy, 1.9)!.Value, 1e-9);
        Assert.AreEqual(2.0, HistoryInsights.ReportTripPrice(2.0, true, policy, 1.9)!.Value, 1e-9,
            "A Tibber or non-SEK series is already the final price.");
        Assert.AreEqual(1.9, HistoryInsights.ReportTripPrice(null, false, policy, 1.9)!.Value, 1e-9);
        Assert.IsNull(HistoryInsights.ReportTripPrice(null, false, policy, 0));
    }

    [TestMethod]
    public void AnEmptyAuditHasNoRateInsteadOfZeroPercent()
    {
        var summary = HistoryInsights.SummarizeCommandAudit([]);
        Assert.AreEqual(0, summary.Total);
        Assert.IsNull(summary.SuccessRate);
        Assert.IsNull(summary.MostUsed);
        Assert.IsNull(summary.AverageLatencyMs);
    }
}
