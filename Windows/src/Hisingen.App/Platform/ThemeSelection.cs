using Hisingen.Domain;

namespace Hisingen.App.Platform;

/// <summary>What a theme render asks for: a palette selection and an explicit appearance, if any.</summary>
/// <param name="Selection">The shipped or reader-made palette.</param>
/// <param name="Appearance">The in-app light or dark choice. Null follows the system colour mode.</param>
public readonly record struct ThemeRequest(ThemeSelection Selection, AppearancePreference? Appearance);

/// <summary>
/// Maps the stored AppTheme and AppearanceMode preferences to a palette and to the request
/// <see cref="AppearanceService.RequestedAppearance"/> takes. The type is named apart from
/// <see cref="ThemeSelection"/> in Hisingen.Domain so the two never shadow each other.
/// </summary>
public static class ThemeSelectionMap
{
    /// <summary>Reads both stored preferences. Unknown values fall back to the defaults.</summary>
    public static ThemeRequest FromPreferences(string? appTheme, string? appearanceMode) =>
        new(Selection(appTheme), Appearance(appearanceMode));

    /// <summary>
    /// The palette a stored AppTheme names. Shipped raw values, Windows display ids and the renamed
    /// identifiers resolve; a <c>custom:</c> id resolves to a reader-made theme; anything else is the
    /// Hisingen palette, the same default the Swift app uses.
    /// </summary>
    public static ThemeSelection Selection(string? appTheme) =>
        ThemeCatalog.ResolveSelection(appTheme) ?? ThemeSelection.ForShipped(ThemeId.Hisingen);

    /// <summary>
    /// The AppearanceService request for a stored AppearanceMode. "light" and "dark" are explicit;
    /// "system" and anything else return null so the system colour mode decides.
    /// </summary>
    public static AppearancePreference? Appearance(string? appearanceMode) => appearanceMode switch
    {
        "light" => AppearancePreference.Light,
        "dark" => AppearancePreference.Dark,
        _ => null
    };

    /// <summary>
    /// The four role colours for a selection, in both appearances. A shipped palette maps its own
    /// values. A reader-made theme resolves through <see cref="CustomThemeColors"/> when its
    /// definition is supplied. A missing definition (a deleted theme) reads as the default palette,
    /// as it does in the Swift app.
    /// </summary>
    public static ThemeTokens TokensFor(ThemeSelection selection, CustomThemeDefinition? custom = null)
    {
        if (selection.Shipped is { } shipped)
        {
            return ToTokens(ShippedPalettes.Get(shipped));
        }

        return custom is { } definition
            ? CustomThemeColors.Resolve(definition).ToTokens()
            : ToTokens(ShippedPalettes.Get(ThemeId.Hisingen));
    }

    private static ThemeTokens ToTokens(ShippedPalette palette) => new(
        palette.Light.Canvas,
        palette.Dark.Canvas,
        palette.Light.Ink,
        palette.Dark.Ink,
        palette.Light.Studio,
        palette.Dark.Studio,
        palette.Light.ActiveFill,
        palette.Dark.ActiveFill,
        palette.Light.Chart,
        palette.Dark.Chart);
}
