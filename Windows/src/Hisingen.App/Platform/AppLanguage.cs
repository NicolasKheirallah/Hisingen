using System.Globalization;
using Hisingen.Domain;

namespace Hisingen.App.Platform;

/// <summary>Applies the saved interface language to Windows app resource selection.</summary>
public static class AppLanguage
{
    /// <summary>Applies a stored BCP-47 choice; an empty override restores Windows language selection.</summary>
    public static void ApplyPreference(string? preference)
    {
        try
        {
            var normalized = string.IsNullOrWhiteSpace(preference) ? "system" : preference.Trim();
            var language = string.Equals(normalized, "system", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : LocaleCatalog.Resolve(normalized).WindowsQualifier;

            if (!string.Equals(
                    Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride,
                    language,
                    StringComparison.OrdinalIgnoreCase))
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
            }

            if (language.Length > 0)
            {
                var culture = new CultureInfo(language);
                CultureInfo.DefaultThreadCurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = culture;
            }
        }
        catch (Exception exception)
        {
            // A resource-qualifier failure must not prevent the rest of the app from starting.
            StartupLog.Write("app-language", exception);
        }
    }

    /// <summary>The selected resource language, or the current Windows UI language for System.</summary>
    public static string EffectiveLanguageTag
    {
        get
        {
            var selected = Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride;
            return string.IsNullOrWhiteSpace(selected) ? CultureInfo.CurrentUICulture.Name : selected;
        }
    }
}
