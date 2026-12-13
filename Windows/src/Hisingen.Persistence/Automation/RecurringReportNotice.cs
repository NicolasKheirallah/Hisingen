using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;

namespace Hisingen.Persistence.Automation;

/// <summary>What a publish attempt did to the reporting window.</summary>
public enum RecurringReportDisposition
{
    /// <summary>The banner was posted; the period can be marked fired.</summary>
    Sent,

    /// <summary>Quiet hours queued the banner; the publisher retries it and the period stays due.</summary>
    Queued,

    /// <summary>The policy dropped the banner; nothing is claimed and nothing is retried.</summary>
    Suppressed
}

/// <summary>
/// Turns a due recurring-report occurrence into banner copy from the same completed-window
/// figures the History report uses. Windows has no separate report notification family, so the
/// draft rides the existing summary family: the authored rule is the opt-in, and the publish
/// policy still applies the master switch, the mute probe, quiet hours and the durable
/// once-per-day claim exactly as it does for every banner.
/// </summary>
public static class RecurringReportNotice
{
    /// <summary>
    /// Only an allowed publish proves the banner left the app and spent the day's claim. A
    /// quiet-hours deferral is queued by the notification publisher, which retries it on its own
    /// timer; the reporting period stays unfired until that retry is allowed.
    /// </summary>
    public static RecurringReportDisposition DispositionOf(ActivationStatus status) => status switch
    {
        ActivationStatus.Allowed => RecurringReportDisposition.Sent,
        ActivationStatus.Deferred => RecurringReportDisposition.Queued,
        _ => RecurringReportDisposition.Suppressed
    };

    public static bool ClaimsPeriod(ActivationStatus status) =>
        DispositionOf(status) == RecurringReportDisposition.Sent;

    public static NotificationDraft? Evaluate(
        RecurringReportOccurrence occurrence,
        PeriodReportInput report,
        NotificationLocalizer? localize = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.IsEmpty)
        {
            return null;
        }

        var copy = NotificationCopy.OrEnglish(localize);
        var cadence = occurrence.Cadence == ReportCadence.Monthly
            ? copy("Settings.Automation.Monthly", "Monthly")
            : copy("Settings.Automation.Weekly", "Weekly");
        var title = string.Format(
            CultureInfo.CurrentCulture,
            copy("Notification.RecurringReportTitle", "{0} report"),
            cadence);

        var format = new FormatPolicy(
            LocaleCatalog.Resolve(report.Culture?.Name ?? CultureInfo.CurrentUICulture.Name),
            DistanceUnit: report.DistanceUnit,
            EnergyUnit: report.EnergyUnit,
            CurrencySymbol: report.CurrencySymbol);
        var distance = format.FormatDistance(report.DistanceKm, 1);
        var energy = format.FormatEnergy(report.ChargingEnergyKwh);
        var parts = new List<string>
        {
            string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.RecurringReportDistance", "{0} driven"),
                distance),
            string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.RecurringReportEnergy", "{0} charged"),
                energy)
        };
        if (report.ChargingCostCoverage > 0)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.RecurringReportCost", "{0} estimated cost"),
                format.FormatCurrency(report.ChargingCost)));
        }

        if (report.Trips.Count > 0)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy(
                    report.Trips.Count == 1 ? "Notification.RecurringReportOneTrip" : "Notification.RecurringReportTrips",
                    report.Trips.Count == 1 ? "{0} trip" : "{0} trips"),
                report.Trips.Count.ToString(CultureInfo.CurrentCulture)));
        }

        if (report.Charges.Count > 0)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy(
                    report.Charges.Count == 1 ? "Notification.RecurringReportOneCharge" : "Notification.RecurringReportCharges",
                    report.Charges.Count == 1 ? "{0} charge" : "{0} charges"),
                report.Charges.Count.ToString(CultureInfo.CurrentCulture)));
        }

        var body = string.Format(
            CultureInfo.CurrentCulture,
            copy("Notification.RecurringReportBody", "{0} · {1}: {2}."),
            report.Period.TitleTextFor(report.Culture ?? CultureInfo.CurrentCulture),
            report.VehicleName,
            string.Join(" · ", parts));
        return new NotificationDraft(
            NotificationKind.DailySummary,
            title,
            body,
            IsUrgent: false,
            report.Vin);
    }
}
