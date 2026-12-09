using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;

namespace Hisingen.Persistence.Automation;

/// <summary>
/// Turns a due recurring-report occurrence into banner copy from the same completed-window
/// figures the History report uses. Windows has no separate report notification family, so the
/// draft rides the existing summary family: the authored rule is the opt-in, and the publish
/// policy still applies the master switch, the mute probe, quiet hours and the durable
/// once-per-day claim exactly as it does for every banner.
/// </summary>
public static class RecurringReportNotice
{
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

        var distance = report.DistanceUnit == DistanceUnit.Miles
            ? (report.DistanceKm / 1.609344).ToString("0.#", CultureInfo.CurrentCulture) + " mi"
            : report.DistanceKm.ToString("0.#", CultureInfo.CurrentCulture) + " km";
        var energy = report.ChargingEnergyKwh.ToString("0.#", CultureInfo.CurrentCulture) + " kWh";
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
                report.ChargingCost.ToString("0.##", CultureInfo.CurrentCulture)
                    + " " + report.CurrencySymbol));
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
            report.Period.TitleText,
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
