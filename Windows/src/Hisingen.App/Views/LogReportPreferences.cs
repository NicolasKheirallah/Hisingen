using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App.Views;

/// <summary>
/// Stores the Period Report's ownership assumption under the one key the Domain ownership model
/// names. The editor and the report read the same JSON shape; a missing or malformed value stays
/// unknown instead of becoming a zero.
/// </summary>
internal static class LogReportPreferences
{
    public static readonly PreferenceDescriptor<string> Ownership = new(
        VehicleOwnership.PreferenceKey,
        string.Empty,
        Normalize,
        transferable: true);

    public static string Serialize(DepreciationAssumption assumption)
    {
        var clean = assumption.Sanitized;
        return JsonSerializer.Serialize(new StoredOwnership(
            clean.PurchasePrice,
            FormatDate(clean.PurchaseDate),
            clean.AnnualDeclinePercent));
    }

    public static DepreciationAssumption? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredOwnership>(value);
            return stored is not null
                && stored.PurchasePrice > 0
                && double.IsFinite(stored.PurchasePrice)
                && stored.AnnualDeclinePercent >= 0
                && stored.AnnualDeclinePercent <= DepreciationAssumption.MaximumAnnualDeclinePercent
                && ParseDate(stored.PurchaseDate) is { } purchaseDate
                    ? new DepreciationAssumption(
                        stored.PurchasePrice, purchaseDate, stored.AnnualDeclinePercent).Sanitized
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string FormatDate(DateTimeOffset date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTimeOffset? ParseDate(string? value) =>
        DateTime.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date)
            ? new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date))
            : null;

    private static string Normalize(string value) =>
        Parse(value) is { } parsed ? Serialize(parsed) : string.Empty;

    private sealed record StoredOwnership(
        double PurchasePrice,
        string PurchaseDate,
        double AnnualDeclinePercent);
}
