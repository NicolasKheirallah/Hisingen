using System.Globalization;
using System.Text;
using Hisingen.Domain;

namespace Hisingen.Persistence.Export;

/// <summary>
/// A coordinate pair offered for one share request. Anything outside the geographic range, or not
/// a finite number, is unknown and never reaches the share sheet.
/// </summary>
public readonly record struct ShareLocation(double? Latitude, double? Longitude)
{
    public bool IsPrecise =>
        Latitude is { } latitude && double.IsFinite(latitude) && latitude is >= -90 and <= 90
        && Longitude is { } longitude && double.IsFinite(longitude) && longitude is >= -180 and <= 180;
}

/// <summary>
/// The exact text and title handed to the OS share sheet. Only a report and, when separately
/// confirmed, one coordinate pair can appear here: no settings, credentials or tokens.
/// </summary>
public sealed record SharePayload(string Title, string Text, bool IncludesPreciseLocation);

/// <summary>
/// Pure builder over the existing period report writer. It does not open a share sheet, write a
/// file or read a preference; the caller decides whether precise location was confirmed.
/// </summary>
public static class SharePayloadBuilder
{
    public const string ReportTitle = "Hisingen period report";

    /// <summary>
    /// Builds one share request. <paramref name="includePreciseLocation"/> is positional on purpose:
    /// every caller must state whether coordinates were confirmed for this request.
    /// </summary>
    public static SharePayload BuildPeriodReport(
        PeriodReportInput report,
        bool includePreciseLocation,
        ShareLocation? location = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        // The report writer masks when asked; withholding the value entirely leaves no VIN-shaped
        // token in the shared text even when the caller supplied an unredacted input.
        var safeReport = report with { Vin = string.Empty, Redacted = true };
        var text = DiagnosticRedactor.RedactVins(VehiclePeriodReport.Text(safeReport));

        var confirmed = includePreciseLocation && location is { } offered && offered.IsPrecise
            ? offered
            : (ShareLocation?)null;
        if (confirmed is { } point)
        {
            text += new StringBuilder("\n\nPrecise location: ")
                .Append(point.Latitude!.Value.ToString("F5", CultureInfo.InvariantCulture))
                .Append(", ")
                .Append(point.Longitude!.Value.ToString("F5", CultureInfo.InvariantCulture))
                .ToString();
        }

        return new SharePayload(ReportTitle, text, confirmed.HasValue);
    }
}
