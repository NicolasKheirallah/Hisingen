using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Preferences;

/// <summary>
/// Testable rules between Settings controls and stored preferences: the hour range, price parsing,
/// the language list and the retention choices. The Settings page writes through PreferencesStore
/// with these descriptors, so the rules are checked here rather than in code-behind.
/// </summary>
public static class SettingsBindings
{
    public const int DefaultQuietHoursStart = 22;
    public const int DefaultQuietHoursEnd = 7;
    public const double MaximumPricePerKwh = 100;
    public const int MaximumCurrencySymbolLength = 8;

    // Quiet-hours keys share the macOS names so a settings archive keeps its meaning across platforms.
    public static readonly PreferenceDescriptor<bool> QuietHoursEnabled =
        new("notify_quiet_hours_enabled", false, value => value, transferable: true);

    public static readonly PreferenceDescriptor<int> QuietHoursStart =
        new("notify_quiet_hours_start", DefaultQuietHoursStart,
            value => ValidHour(value, DefaultQuietHoursStart), transferable: true);

    public static readonly PreferenceDescriptor<int> QuietHoursEnd =
        new("notify_quiet_hours_end", DefaultQuietHoursEnd,
            value => ValidHour(value, DefaultQuietHoursEnd), transferable: true);

    public static readonly IReadOnlyList<int> RetentionChoices = [30, 90, 180, 365];

    public static readonly IReadOnlyList<string> AppearanceModes = ["system", "light", "dark"];

    public static readonly IReadOnlyList<string> DistanceUnits = ["kilometers", "miles"];

    public static readonly IReadOnlyList<string> InterfaceLanguages =
        ["system", "en-US", "sv", "da", "de", "es", "fi", "fr", "it", "ko", "nb", "nl", "nn", "pl", "pt", "zh-Hans"];

    public static int ValidHour(int hour, int fallback) => hour is >= 0 and <= 23 ? hour : fallback;

    public static string HourLabel(int hour) => $"{ValidHour(hour, 0):00}:00";

    public static string NormalizeLanguage(string? tag) =>
        tag switch
        {
            // The macOS settings archive stores language names, not BCP-47 tags.
            "swedish" => "sv",
            "english" => "en-US",
            "danish" => "da",
            "german" => "de",
            "spanish" => "es",
            "finnish" => "fi",
            "french" => "fr",
            "italian" => "it",
            "korean" => "ko",
            "norwegian" => "nb",
            "dutch" => "nl",
            "polish" => "pl",
            "portuguese" => "pt",
            "chinese" => "zh-Hans",
            _ => tag is not null && InterfaceLanguages.Contains(tag, StringComparer.Ordinal)
                ? tag : "system"
        };

    public static string NormalizeAppearanceMode(string? mode) =>
        mode is not null && AppearanceModes.Contains(mode, StringComparer.Ordinal) ? mode : "system";

    public static int NormalizeRetentionDays(int days) => RetentionChoices.Contains(days) ? days : 90;

    /// <summary>The distance picker cascades the tyre unit as on macOS: miles shows psi unless
    /// the reader changes the pressure unit afterwards.</summary>
    public static string TyrePressureUnitForDistance(string? distanceUnit) =>
        string.Equals(distanceUnit, "miles", StringComparison.Ordinal) ? "psi" : "kpa";

    /// <summary>
    /// The price alert level for the active currency. SEK keeps the original scalar preference so
    /// an existing install keeps its level; every other currency reads the map macOS writes.
    /// </summary>
    public static double PriceThresholdFor(
        string? currency, double sekThreshold, string? thresholdMap)
    {
        var code = CurrencyCode.Normalize(currency, "SEK");
        if (string.Equals(code, "SEK", StringComparison.Ordinal))
        {
            return Math.Clamp(sekThreshold, 0, MaximumPricePerKwh);
        }

        return ParsePriceThresholds(thresholdMap).TryGetValue(code, out var value) ? value : 0;
    }

    /// <summary>
    /// Returns the map with one currency's level replaced. SEK is stored in the scalar preference,
    /// so the caller writes that field itself and keeps the map unchanged.
    /// </summary>
    public static string SetPriceThresholdFor(
        string? currency, double value, string? thresholdMap)
    {
        var code = CurrencyCode.Normalize(currency, "SEK");
        if (string.Equals(code, "SEK", StringComparison.Ordinal))
        {
            return NormalizePriceThresholdMap(thresholdMap);
        }

        var levels = ParsePriceThresholds(thresholdMap);
        levels[code] = Math.Clamp(value, 0, MaximumPricePerKwh);
        return JsonSerializer.Serialize(levels);
    }

    /// <summary>Canonicalizes the stored map: known currency codes, finite levels in range.</summary>
    public static string NormalizePriceThresholdMap(string? thresholdMap) =>
        JsonSerializer.Serialize(ParsePriceThresholds(thresholdMap));

    private static Dictionary<string, double> ParsePriceThresholds(string? thresholdMap)
    {
        var levels = new Dictionary<string, double>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(thresholdMap))
        {
            return levels;
        }

        try
        {
            using var document = JsonDocument.Parse(thresholdMap);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return levels;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                var code = CurrencyCode.Normalize(property.Name, "SEK");
                if (string.Equals(code, "SEK", StringComparison.Ordinal)
                    || property.Value.ValueKind != JsonValueKind.Number
                    || !property.Value.TryGetDouble(out var value)
                    || !double.IsFinite(value))
                {
                    continue;
                }

                levels[code] = Math.Clamp(value, 0, MaximumPricePerKwh);
            }
        }
        catch (JsonException)
        {
            return levels;
        }

        return levels;
    }

    /// <summary>Accepts a positive, finite price in the current culture's number format.</summary>
    public static bool TryParsePrice(string? text, out double price)
    {
        price = 0;
        if (string.IsNullOrWhiteSpace(text)
            || !double.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var parsed)
            || !double.IsFinite(parsed)
            || parsed <= 0
            || parsed > MaximumPricePerKwh)
        {
            return false;
        }

        price = parsed;
        return true;
    }

    public static string FormatPrice(double price) => price.ToString("0.##", CultureInfo.CurrentCulture);

    /// <summary>A currency symbol is one short line, matching the coercion in PreferenceKeys.</summary>
    public static bool TryNormalizeCurrencySymbol(string? text, out string symbol)
    {
        symbol = text?.Trim() ?? string.Empty;
        return symbol.Length is > 0 and <= MaximumCurrencySymbolLength
            && !symbol.Contains('\n')
            && !symbol.Contains('\r');
    }
}
