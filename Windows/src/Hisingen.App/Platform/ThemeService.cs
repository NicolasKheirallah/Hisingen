using System.Diagnostics;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Hisingen.App.Platform;

/// <summary>
/// Renders the shipped palette into a resource dictionary owned by a live window. The host calls
/// this after XAML construction, so a failure leaves the static fallback colours readable.
/// High contrast keeps the system colours, which lets platform focus and border cues win.
/// </summary>
public static class ThemeService
{
    // The original four keys keep their names so shipped XAML and hosts do not break.
    public const string CanvasKey = "HisingenCanvasBrush";
    public const string InkKey = "HisingenInkBrush";
    public const string StudioKey = "HisingenStudioBrush";
    public const string LiveKey = "HisingenLiveBrush";

    public const string MutedKey = "HisingenMutedBrush";
    public const string HairlineKey = "HisingenHairlineBrush";
    public const string LiveOnKey = "HisingenLiveOnBrush";
    public const string LiveWashKey = "HisingenLiveWashBrush";
    public const string WarningKey = "HisingenWarningBrush";
    public const string CriticalKey = "HisingenCriticalBrush";
    public const string ChartPositiveKey = "HisingenChartPositiveBrush";
    public const string ChartInfoKey = "HisingenChartInfoBrush";
    public const string ChartAttentionKey = "HisingenChartAttentionBrush";
    public const string ChartHealthKey = "HisingenChartHealthBrush";

    public static IReadOnlyList<string> ResourceKeys { get; } = new[]
    {
        CanvasKey, InkKey, StudioKey, LiveKey, MutedKey, HairlineKey,
        LiveOnKey, LiveWashKey, WarningKey, CriticalKey,
        ChartPositiveKey, ChartInfoKey, ChartAttentionKey, ChartHealthKey
    };

    private static readonly ThemeRgb WarningLight = ThemeRgb.FromHex("#8A4B08");
    private static readonly ThemeRgb WarningDark = ThemeRgb.FromHex("#F0B429");
    private static readonly ThemeRgb CriticalLight = ThemeRgb.FromHex("#B3261E");
    private static readonly ThemeRgb CriticalDark = ThemeRgb.FromHex("#FF6B62");

    /// <summary>Legacy system probe. Prefer an <see cref="AppearanceService"/> snapshot.</summary>
    public static bool IsSystemDark() => AppearanceService.SystemIsDark();

    /// <summary>Backwards-compatible apply; detects high contrast from the system itself.</summary>
    public static void Apply(ThemeId theme, bool dark, ResourceDictionary resources) =>
        Apply(theme, new AppearanceSnapshot(dark, AppearanceService.IsSystemHighContrast()), resources);

    /// <summary>Preferred entry: every role comes from one consistent appearance snapshot.</summary>
    public static void ApplyAll(
        ThemeId theme, AppearanceSnapshot appearance, ResourceDictionary resources) =>
        Apply(theme, appearance, resources);

    public static void Apply(
        ThemeId theme, AppearanceSnapshot appearance, ResourceDictionary resources) =>
        ApplyAll(ThemeSelectionMap.TokensFor(ThemeSelection.ForShipped(theme)), appearance, resources);

    public static void ApplyAll(ThemeTokens tokens, AppearanceSnapshot appearance, ResourceDictionary resources)
    {
        try
        {
            if (resources is null)
            {
                return;
            }

            if (!tokens.HasValidReaderContrast())
            {
                // Keep a readable palette rather than leaving the previous theme half applied.
                StartupLog.Write("theme-contrast", new InvalidOperationException("The selected theme failed contrast validation."));
                tokens = ThemeTokens.Shipped;
            }

            if (appearance.HighContrast)
            {
                ApplySystemColours(resources);
                return;
            }

            var dark = appearance.Dark;
            var canvas = dark ? tokens.CanvasDark : tokens.CanvasLight;
            var ink = dark ? tokens.InkDark : tokens.InkLight;
            var studio = dark ? tokens.StudioDark : tokens.StudioLight;
            var live = dark ? tokens.LiveDark : tokens.LiveLight;
            var chart = dark ? tokens.ChartDark : tokens.ChartLight;
            var muted = ReaderMuted(ink, canvas, studio);

            Set(resources, CanvasKey, Brush(canvas));
            Set(resources, InkKey, Brush(ink));
            Set(resources, StudioKey, Brush(studio));
            Set(resources, LiveKey, Brush(live));
            Set(resources, MutedKey, Brush(muted));
            Set(resources, HairlineKey, Brush(ink.Mix(canvas, 0.88)));
            Set(resources, LiveOnKey, Brush(ThemeContrast.ReadableOn(live)));
            Set(resources, LiveWashKey, Brush(canvas.Mix(live, 0.12)));
            Set(resources, WarningKey, Brush(dark ? WarningDark : WarningLight));
            Set(resources, CriticalKey, Brush(dark ? CriticalDark : CriticalLight));
            Set(resources, ChartPositiveKey, Brush(chart?.Positive ?? muted));
            Set(resources, ChartInfoKey, Brush(chart?.Info ?? ink));
            Set(resources, ChartAttentionKey, Brush(chart?.Attention ?? live));
            Set(resources, ChartHealthKey, Brush(chart?.Health ?? muted));
        }
        catch (Exception exception)
        {
            StartupLog.Write("theme", exception);
        }
    }

    private static void ApplySystemColours(ResourceDictionary resources)
    {
        var ui = new UISettings();
        var background = ui.GetColorValue(UIColorType.Background);
        var foreground = ui.GetColorValue(UIColorType.Foreground);
        var accent = ui.GetColorValue(UIColorType.Accent);
        var onAccent = ThemeContrast.ReadableOn(ToToken(accent));

        Set(resources, CanvasKey, new SolidColorBrush(background));
        Set(resources, InkKey, new SolidColorBrush(foreground));
        Set(resources, StudioKey, new SolidColorBrush(background));
        Set(resources, LiveKey, new SolidColorBrush(accent));
        Set(resources, MutedKey, new SolidColorBrush(foreground));
        Set(resources, HairlineKey, new SolidColorBrush(foreground));
        Set(resources, LiveOnKey, Brush(onAccent));
        Set(resources, LiveWashKey, new SolidColorBrush(background));
        Set(resources, WarningKey, new SolidColorBrush(foreground));
        Set(resources, CriticalKey, new SolidColorBrush(foreground));
        Set(resources, ChartPositiveKey, new SolidColorBrush(foreground));
        Set(resources, ChartInfoKey, new SolidColorBrush(foreground));
        Set(resources, ChartAttentionKey, new SolidColorBrush(accent));
        Set(resources, ChartHealthKey, new SolidColorBrush(foreground));
    }

    /// <summary>
    /// Writes a palette role. An existing brush under the key keeps its identity and takes the
    /// new colour, so ThemeResource references that already resolved it repaint. A key that is
    /// not in this dictionary yet gets the new brush.
    /// </summary>
    private static void Set(ResourceDictionary resources, string key, SolidColorBrush brush)
    {
        if (resources.ContainsKey(key) && resources[key] is SolidColorBrush existing)
        {
            existing.Color = brush.Color;
            return;
        }

        resources[key] = brush;
    }

    /// <summary>Secondary text: step from a soft mix toward ink until both surfaces read.</summary>
    private static ThemeRgb ReaderMuted(ThemeRgb ink, ThemeRgb canvas, ThemeRgb studio)
    {
        var text = ink.Mix(canvas, 0.4);
        for (var i = 0; i < 40
            && (!ThemeContrast.IsReadable(text, canvas) || !ThemeContrast.IsReadable(text, studio)); i++)
        {
            text = text.Mix(ink, 0.08);
        }

        return text;
    }

    private static ThemeRgb ToToken(Color colour) =>
        new(colour.R / 255d, colour.G / 255d, colour.B / 255d);

    private static SolidColorBrush Brush(ThemeRgb colour) => new(Color.FromArgb(
        255,
        Channel(colour.R),
        Channel(colour.G),
        Channel(colour.B)));

    private static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
}

/// <summary>
/// Bounded, single-line diagnostics for startup failures. Messages are scrubbed of paths and
/// token-like values so a failed launch never writes credentials or local locations to a log.
/// </summary>
internal static class StartupLog
{
    /// <summary>Receives each already redacted line, for the file log.</summary>
    public static Action<string>? Sink { get; set; }

    public static void Write(string stage, Exception exception)
    {
        var detail = exception;
        while (detail.InnerException is { } inner)
        {
            detail = inner;
        }

        var message = Sanitize(detail.Message);
        if (detail is System.Runtime.InteropServices.COMException { HResult: var hresult })
        {
            message += $" (0x{hresult:X8})";
        }

        if (detail.StackTrace is { Length: > 0 } trace)
        {
            var frames = trace
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Take(6);
            message += " @ " + DiagnosticRedaction.Label(string.Join(" | ", frames));
        }

        // Keep the stage and exception type readable: they are labels, not values that can
        // carry a token. The message and stack still go through the full value redactor.
        var line = string.Join(
            ": ",
            nameof(StartupLog),
            DiagnosticRedaction.Label(stage),
            DiagnosticRedaction.Label(detail.GetType().Name),
            message);
        try
        {
            Sink?.Invoke(line);
        }
        catch (Exception)
        {
            // Diagnostics must never become a startup failure.
        }

        try
        {
            Debug.WriteLine(line);
        }
        catch (Exception)
        {
            // Diagnostics must never become a startup failure.
        }

        try
        {
            Console.Error.WriteLine(line);
        }
        catch (Exception)
        {
            // A GUI host may not have a stderr handle; ignore it.
        }
    }

    /// <summary>
    /// The app-facing seam for startup diagnostics. It deliberately delegates the complete value
    /// parser so quoted, escaped and structured credential values are handled exactly like FileLog.
    /// </summary>
    internal static string Sanitize(string? message) =>
        DiagnosticRedaction.SingleLine(message);
}
