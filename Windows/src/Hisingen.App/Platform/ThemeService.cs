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

    /// <summary>The live accent darkened until it reads as text; <see cref="LiveKey"/> stays for fills and strokes.</summary>
    public const string LiveTextKey = "HisingenLiveTextBrush";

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

    /// <summary>Solid fill for past and unplanned chart bars; it clears 3:1 against the canvas in every appearance.</summary>
    public const string ChartBarKey = "HisingenChartBarBrush";

    public static IReadOnlyList<string> ResourceKeys { get; } = new[]
    {
        CanvasKey, InkKey, StudioKey, LiveKey, LiveTextKey, MutedKey, HairlineKey,
        LiveOnKey, LiveWashKey, WarningKey, CriticalKey,
        ChartPositiveKey, ChartInfoKey, ChartAttentionKey, ChartHealthKey, ChartBarKey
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
            Set(resources, LiveTextKey, Brush(ReaderLiveText(live, ink, canvas, studio)));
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
            // Muted text already clears 4.5:1 on the canvas, so it clears the 3:1 non-text bar on any theme.
            Set(resources, ChartBarKey, Brush(muted));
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
        Set(resources, LiveTextKey, new SolidColorBrush(foreground));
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
        Set(resources, ChartBarKey, new SolidColorBrush(foreground));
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

    /// <summary>
    /// The live accent as text: unchanged when it already reads on the canvas and studio
    /// surfaces, otherwise pulled toward the ink until it does.
    /// </summary>
    internal static ThemeRgb ReaderLiveText(ThemeRgb live, ThemeRgb ink, ThemeRgb canvas, ThemeRgb studio)
    {
        var text = live;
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

    /// <summary>Receives informational lines (for example command successes), for the file log at INFO level.</summary>
    public static Action<string>? InfoSink { get; set; }

    // Observability thresholds, kept here so the timing sites and their tests share one
    // definition: a startup phase over a second is marked slow, a UI probe over two seconds
    // is a stall, and a refresh enrich stage over a quarter second earns a line. A tick
    // gap over five minutes is a suspend/clock gap, not a diagnosable stall.
    internal const long SlowStartupPhaseMs = 1_000;
    internal const long UiStallThresholdMs = 2_000;
    internal const long UiStallSuspendGapMs = 300_000;
    internal const long EnrichLogThresholdMs = 250;

    /// <summary>Whether a startup phase delta is slow enough to mark in its milestone line.</summary>
    internal static bool IsSlowStartupPhase(long deltaMs) => deltaMs > SlowStartupPhaseMs;

    /// <summary>One startup milestone payload: its own delta, the elapsed total, and the slow mark.</summary>
    internal static string FormatStartupMilestone(long deltaMs, long cumulativeMs) =>
        FormattableString.Invariant(
            $"deltaMs={deltaMs} cumulativeMs={cumulativeMs} slow={(IsSlowStartupPhase(deltaMs) ? "true" : "false")}");

    /// <summary>Whether a queued probe waited long enough to count as a UI stall.</summary>
    internal static bool ShouldLogUiStallQueueDelay(long delayMs) => delayMs > UiStallThresholdMs;

    /// <summary>
    /// Whether a late timer tick counts as a stall. The suspend-gap cap keeps an overnight
    /// sleep (one coalesced tick on wake) from being reported as a stall.
    /// </summary>
    internal static bool ShouldLogUiStallTickDelay(long delayMs) =>
        delayMs > UiStallThresholdMs && delayMs <= UiStallSuspendGapMs;

    /// <summary>Whether either stall measurement earns the single ui-stall warning.</summary>
    internal static bool ShouldLogUiStall(long tickDelayMs, long queueDelayMs) =>
        ShouldLogUiStallTickDelay(tickDelayMs) || ShouldLogUiStallQueueDelay(queueDelayMs);

    /// <summary>One ui-stall payload with both measurements and the enqueue/run timestamps.</summary>
    internal static string FormatUiStall(
        long tickDelayMs, long queueDelayMs, DateTimeOffset enqueuedAt, DateTimeOffset ranAt) =>
        FormattableString.Invariant(
            $"tickDelayMs={tickDelayMs} queueDelayMs={queueDelayMs} enqueuedAt={enqueuedAt:O} ranAt={ranAt:O}");

    /// <summary>Whether a refresh enrich stage earns a timing line: faulted, or over the threshold.</summary>
    internal static bool ShouldLogEnrichDuration(long elapsedMs, bool faulted) =>
        faulted || elapsedMs > EnrichLogThresholdMs;

    /// <summary>One refresh-enrich payload naming the stage and its duration, never a value.</summary>
    internal static string FormatEnrichStage(string operation, long elapsedMs, bool faulted) =>
        FormattableString.Invariant(
            $"operation={DiagnosticRedaction.Label(operation)} durationMs={elapsedMs} faulted={(faulted ? "true" : "false")}");

    public static void Write(string stage, Exception exception)
    {
        string line;
        try
        {
            line = BuildExceptionLine(stage, exception);
        }
        catch (Exception)
        {
            // Formatting the failure must never become one: fall back to a literal line
            // built without touching the exception or the stage again.
            line = "StartupLog: diagnostic formatting failed";
        }

        Emit(line, Sink);
    }

    /// <summary>Logs a non-error outcome (for example a delivered command) as one sanitized line. Never throws.</summary>
    public static void Info(string stage, string message)
    {
        string line;
        try
        {
            line = string.Join(
                ": ",
                nameof(StartupLog),
                DiagnosticRedaction.Label(stage),
                "INFO",
                Sanitize(message));
        }
        catch (Exception)
        {
            line = "StartupLog: diagnostic formatting failed";
        }

        Emit(line, InfoSink ?? Sink);
    }

    private static string BuildExceptionLine(string stage, Exception exception)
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
        return string.Join(
            ": ",
            nameof(StartupLog),
            DiagnosticRedaction.Label(stage),
            DiagnosticRedaction.Label(detail.GetType().Name),
            message);
    }

    private static void Emit(string line, Action<string>? sink)
    {
        try
        {
            sink?.Invoke(line);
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
