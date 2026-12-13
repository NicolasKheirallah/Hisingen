using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// SHELL-10: notification copy takes the reader's 12/24-hour choice for any time it prints. The
/// caller supplies the formatter, so the persistence layer never assumes a clock convention.
/// </summary>
[TestClass]
public sealed class PlannerNotificationTimeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static PlannerNotificationRules.TomorrowPricesInput Input()
    {
        var start = new DateTimeOffset(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);
        return new PlannerNotificationRules.TomorrowPricesInput(
            [new PlannerPriceSlot(start, start.AddHours(1), 0.20)],
            new DateOnly(2026, 12, 10),
            TimeZoneInfo.Utc,
            "SEK",
            Now);
    }

    [TestMethod]
    public void TomorrowPricesUsesTheReaderClock()
    {
        var twelveHour = PlannerNotificationRules.TomorrowPricesPublished(
            Input(), masterEnabled: true, enabled: true, lastAttemptDay: null, "VIN-1",
            formatTime: _ => "2:05 PM");
        Assert.IsNotNull(twelveHour);
        StringAssert.Contains(twelveHour.Value.Body, "2:05 PM");
        Assert.IsFalse(twelveHour.Value.Body.Contains("14:05", StringComparison.Ordinal));

        var twentyFourHour = PlannerNotificationRules.TomorrowPricesPublished(
            Input(), masterEnabled: true, enabled: true, lastAttemptDay: null, "VIN-1",
            formatTime: _ => "14:05");
        Assert.IsNotNull(twentyFourHour);
        StringAssert.Contains(twentyFourHour.Value.Body, "14:05");
    }
}
