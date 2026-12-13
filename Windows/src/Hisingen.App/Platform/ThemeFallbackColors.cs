using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Hisingen.App.Platform;

/// <summary>The system colours a high-contrast fallback resolves through.</summary>
public readonly record struct ThemeFallbackContext(
    bool Dark, bool HighContrast, Color Window, Color WindowText, Color Highlight);

/// <summary>
/// Last-resort colours for a palette brush that is not in the application resources yet (a page
/// built before the theme service applies its brushes, or a unit-test host). Each role mirrors
/// the Light, Dark and HighContrast entries in Themes/HisingenStyles.xaml, so a fallback never
/// shows a light-theme grey on a dark canvas or ignores the high-contrast system colours.
/// Light and Dark text roles stay at or above 4.5:1 on their canvas.
/// </summary>
public static class ThemeFallbackColors
{
    private static readonly HashSet<string> PaletteKeys = new(StringComparer.Ordinal)
    {
        "HisingenCanvasBrush", "HisingenInkBrush", "HisingenStudioBrush", "HisingenLiveBrush", "HisingenLiveTextBrush",
        "HisingenMutedBrush", "HisingenHairlineBrush", "HisingenLiveOnBrush", "HisingenLiveWashBrush",
        "HisingenWarningBrush", "HisingenWarningWashBrush", "HisingenCriticalBrush", "HisingenChartAttentionBrush", "HisingenChartBarBrush"
    };

    /// <summary>Whether the key names a palette brush this class can resolve.</summary>
    public static bool IsPaletteKey(string key) => PaletteKeys.Contains(key);

    /// <summary>
    /// A fallback brush for a palette key, or the caller's colour for a key outside the palette.
    /// </summary>
    public static SolidColorBrush Brush(string key, Color unknownKeyColour) =>
        IsPaletteKey(key) ? Brush(key) : new SolidColorBrush(unknownKeyColour);

    /// <summary>Resolves the fallback colour for a Hisingen palette key.</summary>
    public static Color ForKey(string key, ThemeFallbackContext context)
    {
        if (context.HighContrast)
        {
            return key switch
            {
                "HisingenCanvasBrush" or "HisingenStudioBrush" or "HisingenLiveWashBrush" or "HisingenWarningWashBrush" => context.Window,
                "HisingenLiveBrush" or "HisingenChartAttentionBrush" => context.Highlight,
                _ => context.WindowText
            };
        }

        var dark = context.Dark;
        return key switch
        {
            "HisingenCanvasBrush" => dark ? Rgb(0x00, 0x00, 0x00) : Rgb(0xFF, 0xFF, 0xFF),
            "HisingenInkBrush" => dark ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0x00, 0x00, 0x00),
            "HisingenLiveOnBrush" => Rgb(0x00, 0x00, 0x00),
            "HisingenStudioBrush" => dark ? Rgb(0x1A, 0x1A, 0x1A) : Rgb(0xEF, 0xEF, 0xEF),
            "HisingenLiveBrush" or "HisingenChartAttentionBrush" =>
                dark ? Rgb(0xE8, 0xA9, 0x3A) : Rgb(0xB5, 0x77, 0x0F),
            "HisingenLiveTextBrush" => dark ? Rgb(0xE8, 0xA9, 0x3A) : Rgb(0x8F, 0x5C, 0x00),
            "HisingenWarningWashBrush" =>
                dark ? Color.FromArgb(0x1F, 0xF0, 0xB4, 0x29) : Color.FromArgb(0x1F, 0x8A, 0x4B, 0x08),
            "HisingenLiveWashBrush" =>
                dark ? Color.FromArgb(0x1F, 0xE8, 0xA9, 0x3A) : Color.FromArgb(0x1F, 0xB5, 0x77, 0x0F),
            "HisingenHairlineBrush" =>
                dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00),
            "HisingenWarningBrush" => dark ? Rgb(0xF0, 0xB4, 0x29) : Rgb(0x8A, 0x4B, 0x08),
            "HisingenChartBarBrush" => Rgb(0x7A, 0x7A, 0x7A),
            "HisingenCriticalBrush" => dark ? Rgb(0xFF, 0x6B, 0x62) : Rgb(0xB3, 0x26, 0x1E),
            _ => dark ? Rgb(0xA3, 0xA3, 0xA3) : Rgb(0x66, 0x66, 0x66)
        };
    }

    /// <summary>The fallback colour for the theme and contrast mode the app is in right now.</summary>
    public static Color ForKey(string key) => ForKey(key, CurrentContext());

    /// <summary>A brush at the live fallback colour, optionally with its own alpha.</summary>
    public static SolidColorBrush Brush(string key, byte alpha)
    {
        var colour = ForKey(key);
        return new SolidColorBrush(Color.FromArgb(alpha, colour.R, colour.G, colour.B));
    }

    /// <summary>A brush at the live fallback colour.</summary>
    public static SolidColorBrush Brush(string key) => new(ForKey(key));

    /// <summary>A fallback brush with the alpha given as a 0 to 1 opacity.</summary>
    public static SolidColorBrush Brush(string key, double opacity) =>
        Brush(key, (byte)Math.Clamp(opacity * 255d, 0d, 255d));

    private static ThemeFallbackContext CurrentContext()
    {
        var settings = new UISettings();
        var highContrast = AppearanceService.IsSystemHighContrast();
        var dark = Application.Current is { } app
            ? app.RequestedTheme == ApplicationTheme.Dark
            : AppearanceService.SystemIsDark();
        return new ThemeFallbackContext(
            dark,
            highContrast,
            settings.UIElementColor(UIElementType.Window),
            settings.UIElementColor(UIElementType.WindowText),
            settings.UIElementColor(UIElementType.Highlight));
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(0xFF, r, g, b);
}
