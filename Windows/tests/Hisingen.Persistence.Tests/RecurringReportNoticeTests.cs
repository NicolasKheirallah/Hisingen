using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersistenceReportCadence = Hisingen.Persistence.Automation.ReportCadence;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class RecurringReportNoticeTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ACompletedWindowWithReadingsBuildsARealBanner()
    {
        var occurrence = new RecurringReportOccurrence(
            "weekly", AutomationTarget.Empty, PersistenceReportCadence.Weekly,
            new DateOnly(2026, 5, 25), new DateOnly(2026, 6, 1), "weekly|2026-05-25");
        var report = new PeriodReportInput(
            "Family car",
            "VIN-1",
            new ReportPeriod(
                Hisingen.Domain.ReportCadence.Weekly,
                new DateTimeOffset(2026, 5, 25, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)),
            [new PeriodReportTrip(Now.AddDays(-1), 42.5, 8.1)],
            [new PeriodReportCharge(Now.AddDays(-2), 12.5, 25)],
            [],
            null,
            null,
            null,
            null,
            "SEK",
            DistanceUnit.Kilometers,
            Now,
            Redacted: true);

        var draft = RecurringReportNotice.Evaluate(occurrence, report);

        Assert.IsTrue(draft.HasValue);
        var notice = draft.Value;
        Assert.AreEqual(NotificationKind.DailySummary, notice.Kind);
        StringAssert.Contains(notice.Title, "Weekly");
        StringAssert.Contains(notice.Body, "Family car");
        StringAssert.Contains(notice.Body,
            (42.5).ToString("0.#", CultureInfo.CurrentCulture) + " km driven");
        StringAssert.Contains(notice.Body,
            (12.5).ToString("0.#", CultureInfo.CurrentCulture) + " kWh charged");
        StringAssert.Contains(notice.Body,
            (25).ToString("F2", CultureInfo.CurrentCulture) + " SEK estimated cost");
        Assert.AreEqual("VIN-1", notice.VehicleId);
        Assert.IsFalse(notice.Body.Contains("VIN-1", StringComparison.Ordinal),
            "The banner names the car, not its VIN.");

        var policy = new NotificationPolicy { DailySummary = true };
        var decision = new NotificationPublishPolicy().Evaluate(
            new PublishIntent(notice, string.Empty, Confirmed: false), policy, Now);
        Assert.AreEqual(ActivationStatus.Allowed, decision.Status,
            "A report draft passes the same notification gate as every other banner.");
    }

    [TestMethod]
    public void TheBannerUsesTheReaderUnitsAndCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            CultureInfo.CurrentUICulture = new CultureInfo("sv-SE");
            var occurrence = new RecurringReportOccurrence(
                "weekly", AutomationTarget.Empty, PersistenceReportCadence.Weekly,
                new DateOnly(2026, 5, 25), new DateOnly(2026, 6, 1), "weekly|2026-05-25");
            var report = new PeriodReportInput(
                "Family car",
                "VIN-1",
                new ReportPeriod(
                    Hisingen.Domain.ReportCadence.Weekly,
                    new DateTimeOffset(2026, 5, 25, 0, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)),
                [new PeriodReportTrip(Now.AddDays(-1), 16.09344, 8.1)],
                [new PeriodReportCharge(Now.AddDays(-2), 1000, 12.5, "EUR")],
                [],
                null,
                null,
                null,
                null,
                "€",
                DistanceUnit.Miles,
                Now,
                Redacted: true,
                EnergyUnit: EnergyUnitKind.MegawattHours);

            var draft = RecurringReportNotice.Evaluate(occurrence, report);
            Assert.IsNotNull(draft);
            StringAssert.Contains(draft.Value.Body, "2026-05-25 – 2026-05-31");
            StringAssert.Contains(draft.Value.Body, "10,0 mi driven");
            StringAssert.Contains(draft.Value.Body, "1,0 MWh charged");
            StringAssert.Contains(draft.Value.Body, "12,50 € estimated cost");
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [TestMethod]
    public void OnlyAnAllowedPublishClosesTheReportPeriod()
    {
        Assert.AreEqual(
            RecurringReportDisposition.Sent,
            RecurringReportNotice.DispositionOf(ActivationStatus.Allowed));
        Assert.AreEqual(
            RecurringReportDisposition.Queued,
            RecurringReportNotice.DispositionOf(ActivationStatus.Deferred));
        Assert.AreEqual(
            RecurringReportDisposition.Suppressed,
            RecurringReportNotice.DispositionOf(ActivationStatus.Suppressed));

        Assert.IsTrue(RecurringReportNotice.ClaimsPeriod(ActivationStatus.Allowed));
        Assert.IsFalse(RecurringReportNotice.ClaimsPeriod(ActivationStatus.Deferred),
            "Quiet hours queue the banner for retry; they do not fire the period.");
        Assert.IsFalse(RecurringReportNotice.ClaimsPeriod(ActivationStatus.Suppressed));
    }

    [TestMethod]
    public void AnEmptyCompletedWindowProducesNoBanner()
    {
        var occurrence = new RecurringReportOccurrence(
            "monthly", AutomationTarget.Empty, PersistenceReportCadence.Monthly,
            new DateOnly(2026, 5, 1), new DateOnly(2026, 6, 1), "monthly|2026-05-01");
        var report = new PeriodReportInput(
            "Family car",
            "VIN-1",
            new ReportPeriod(
                Hisingen.Domain.ReportCadence.Monthly,
                new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)),
            [],
            [],
            [],
            null,
            null,
            null,
            null,
            "SEK",
            DistanceUnit.Kilometers,
            Now,
            Redacted: true);

        Assert.IsNull(RecurringReportNotice.Evaluate(occurrence, report));
    }
}
