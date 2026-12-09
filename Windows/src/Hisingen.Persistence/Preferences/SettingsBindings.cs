using System.Globalization;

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
