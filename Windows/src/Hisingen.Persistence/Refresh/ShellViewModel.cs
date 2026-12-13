namespace Hisingen.Persistence.Refresh;

/// <summary>Which surface currently owns the screen. At most one is ever visible.</summary>
public enum ShellSurface
{
    Hidden,
    Compact,
    Expanded
}

/// <summary>Platform-neutral point for tray anchors and work-area math.</summary>
public readonly record struct ShellPoint(int X, int Y);

/// <summary>Platform-neutral rectangle for tray icon bounds and monitor work areas.</summary>
public readonly record struct ShellRect(int X, int Y, int Width, int Height);

/// <summary>Sizes the expanded window can open with. Standard is the first-run default.</summary>
public enum ShellWindowPreset
{
    Compact,
    Standard,
    Wide
}

/// <summary>
/// Pure state machine for the Windows shell. The tray activates a compact panel, the expanded
/// window is a separate surface, and focus loss, Escape and Explorer restarts tear surfaces down.
/// It holds no window, display or credential state; the App-side controller mirrors its flags onto
/// real windows and supplies the platform geometry.
/// </summary>
public sealed class ShellViewModel
{
    private const int BaselineDpi = 96;
    public const int CompactWidthDip = 440;
    public const int CompactHeightDip = 620;
    private const int AnchorGap = 6;

    // Expanded-window presets, in device-independent pixels. The tray panel keeps its own,
    // smaller geometry above; these sizes cover the five-tab bar and a readable page beneath it.
    public const int CompactPresetWidthDip = 420;
    public const int CompactPresetHeightDip = 260;
    public const int StandardWidthDip = 1100;
    public const int StandardHeightDip = 720;
    public const int WideWidthDip = 1440;
    public const int WideHeightDip = 900;

    /// <summary>Five labelled tab headers at 132 DIP each, before page margins.</summary>
    public const int FiveTabMinimumWidthDip = 660;

    /// <summary>The tab strip plus page margins; also the floor for a restored saved size.
    /// MainWindow aliases this constant for its enforced minimum width.</summary>
    public const int MinimumWindowWidthDip = FiveTabMinimumWidthDip + 60;

    /// <summary>The floor for a restored saved height. Must match the enforced window minimum
    /// (MainWindow's MinimumHeightDip literal, applied via MINMAXINFO); a lower floor here let
    /// saved heights pass restore and then clamp upward on first frame.</summary>
    public const int MinimumWindowHeightDip = 560;

    private readonly Func<DateTimeOffset> now;
    private readonly TimeSpan sameClickWindow;
    private ShellSurface surface;
    private DateTimeOffset? lastActivation;
    private DateTimeOffset? suppressToggleUntil;

    public ShellViewModel(Func<DateTimeOffset>? now = null, TimeSpan? sameClickWindow = null)
    {
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.sameClickWindow = sameClickWindow ?? TimeSpan.FromMilliseconds(300);
    }

    public bool CompactVisible => surface == ShellSurface.Compact;

    public bool ExpandedVisible => surface == ShellSurface.Expanded;

    public ShellSurface Surface => surface;

    /// <summary>Clock time of the last real open, or null before any surface was shown.</summary>
    public DateTimeOffset? LastActivation => lastActivation;

    /// <summary>Carried independently of visibility so the App can drop transitions for the user.</summary>
    public bool ReducedMotion { get; set; }

    public bool OpenCompact()
    {
        if (surface == ShellSurface.Compact)
        {
            return false;
        }

        surface = ShellSurface.Compact;
        NoteActivation();
        return true;
    }

    public bool OpenExpanded()
    {
        if (surface == ShellSurface.Expanded)
        {
            return false;
        }

        surface = ShellSurface.Expanded;
        NoteActivation();
        return true;
    }

    public bool Close()
    {
        if (surface == ShellSurface.Hidden)
        {
            return false;
        }

        surface = ShellSurface.Hidden;
        suppressToggleUntil = null;
        return true;
    }

    /// <summary>The window closed to the tray: nothing is showing, so no later close restores it.</summary>
    public bool NotifyExpandedHidden() => surface == ShellSurface.Expanded && Close();

    /// <summary>
    /// Puts the expanded window back after the compact panel closed. Unlike
    /// <see cref="OpenExpanded"/> it is not a new activation, so the guard against the tray
    /// click that dismissed the panel stays armed.
    /// </summary>
    public void RestoreExpanded() => surface = ShellSurface.Expanded;

    public bool OnFocusLost() => CloseTransient();

    public bool OnEscape() => CloseTransient();

    /// <param name="clickedAt">When the tray click happened, for a toggle that runs later than
    /// the click (the double-click defer). Null means now.</param>
    public bool Toggle(DateTimeOffset? clickedAt = null)
    {
        // A transient close can arrive before the tray click that caused it. Without this guard
        // that same click would toggle straight back open.
        if (suppressToggleUntil is { } until && (clickedAt ?? now()) < until)
        {
            return false;
        }

        return surface == ShellSurface.Compact ? Close() : OpenCompact();
    }

    /// <summary>
    /// Explorer restart or icon overflow re-anchors the tray icon. The compact panel is pinned to
    /// the old icon bounds, so it closes; the expanded window keeps its geometry and stays put.
    /// </summary>
    public bool RecreateTrayAfterExplorerRestart()
    {
        // The restart is not a user click, so it must not swallow the next activation.
        suppressToggleUntil = null;
        return CloseTransient(suppress: false);
    }

    /// <summary>Places the compact panel against a tray anchor, scaled by DPI and clamped to a monitor.</summary>
    public static ShellRect CompactBounds(
        ShellPoint anchor, ShellRect iconBounds, ShellRect workArea, int dpi,
        int widthDip = CompactWidthDip, int heightDip = CompactHeightDip)
    {
        var width = Math.Max(0, Math.Min(Scaled(widthDip, dpi), workArea.Width));
        var height = Math.Max(0, Math.Min(Scaled(heightDip, dpi), workArea.Height));
        return ClampToWorkArea(new ShellRect(
            AnchorX(anchor, iconBounds, workArea, width),
            AnchorY(anchor, iconBounds, workArea, height),
            width, height), workArea);
    }

    /// <summary>Compact fallback when activation came from a shortcut and no icon bounds exist.</summary>
    public static ShellRect DefaultCompactBounds(
        ShellRect workArea, int dpi, int widthDip = CompactWidthDip, int heightDip = CompactHeightDip)
    {
        var width = Math.Max(0, Math.Min(Scaled(widthDip, dpi), workArea.Width));
        var height = Math.Max(0, Math.Min(Scaled(heightDip, dpi), workArea.Height));
        return ClampToWorkArea(new ShellRect(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + workArea.Height - height,
            width, height), workArea);
    }

    /// <summary>
    /// First-run expanded size. Kept as the host-facing alias for the Standard preset so callers
    /// that already use it get the new, readable default without changing method names.
    /// </summary>
    public static ShellRect DefaultExpandedBounds(ShellRect workArea, int dpi) =>
        ResolveInitialBounds(workArea, dpi, null, ShellWindowPreset.Standard);

    /// <summary>A preset's size in pixels, scaled from DIPs by the monitor DPI.</summary>
    public static (int Width, int Height) PresetSize(ShellWindowPreset preset, int dpi) => preset switch
    {
        ShellWindowPreset.Compact => (Scaled(CompactPresetWidthDip, dpi), Scaled(CompactPresetHeightDip, dpi)),
        ShellWindowPreset.Wide => (Scaled(WideWidthDip, dpi), Scaled(WideHeightDip, dpi)),
        _ => (Scaled(StandardWidthDip, dpi), Scaled(StandardHeightDip, dpi))
    };

    /// <summary>Smallest expanded window that keeps five tabs and their pages readable.</summary>
    public static (int Width, int Height) MinimumWindowSize(int dpi) =>
        (Scaled(MinimumWindowWidthDip, dpi), Scaled(MinimumWindowHeightDip, dpi));

    /// <summary>Largest window that still fits one monitor's work area.</summary>
    public static (int Width, int Height) MaximumWindowSize(ShellRect workArea) =>
        (Math.Max(0, workArea.Width), Math.Max(0, workArea.Height));

    /// <summary>
    /// Resolves the bounds the expanded window should open with. Work area, saved bounds and the
    /// result share one pixel coordinate space; <paramref name="dpi"/> converts DIP presets and the
    /// minimum into that space. Saved geometry is honoured only when it is at least the readable
    /// minimum; a tiny legacy size (including the WinUI 660x348 default) falls back to the preset.
    /// The work area always wins, so a preset or saved size larger than the monitor shrinks to fit
    /// instead of collapsing. A zero or negative work area is the only case that returns 0x0.
    /// </summary>
    public static ShellRect ResolveInitialBounds(
        ShellRect workArea,
        int dpi,
        ShellRect? savedBounds,
        ShellWindowPreset preset = ShellWindowPreset.Standard)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return new ShellRect(workArea.X, workArea.Y, 0, 0);
        }

        var (minimumWidth, minimumHeight) = MinimumWindowSize(dpi);
        // A monitor smaller than the minimum enforces its own size, so a saved frame that filled
        // it still counts as readable.
        ShellRect? saved = savedBounds is { } bounds
            && bounds.Width >= Math.Min(minimumWidth, workArea.Width)
            && bounds.Height >= Math.Min(minimumHeight, workArea.Height)
            ? bounds
            : default(ShellRect?);

        var (presetWidth, presetHeight) = PresetSize(preset, dpi);
        var width = Math.Min(saved?.Width ?? presetWidth, workArea.Width);
        var height = Math.Min(saved?.Height ?? presetHeight, workArea.Height);

        var x = saved is { } kept ? kept.X : workArea.X + (workArea.Width - width) / 2;
        var y = saved is { } keptY ? keptY.Y : workArea.Y + (workArea.Height - height) / 2;
        return new ShellRect(
            Math.Clamp(x, workArea.X, workArea.X + workArea.Width - width),
            Math.Clamp(y, workArea.Y, workArea.Y + workArea.Height - height),
            width, height);
    }

    /// <summary>
    /// Keeps a saved or requested rectangle on one monitor, shrinking it when necessary. An
    /// oversized rectangle takes the work area's size; only a degenerate work area yields 0x0.
    /// </summary>
    public static ShellRect ClampToWorkArea(ShellRect desired, ShellRect workArea)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return new ShellRect(workArea.X, workArea.Y, 0, 0);
        }

        var width = Math.Clamp(desired.Width, 0, workArea.Width);
        var height = Math.Clamp(desired.Height, 0, workArea.Height);
        return new ShellRect(
            Math.Clamp(desired.X, workArea.X, workArea.X + workArea.Width - width),
            Math.Clamp(desired.Y, workArea.Y, workArea.Y + workArea.Height - height),
            width, height);
    }

    private bool CloseTransient(bool suppress = true)
    {
        if (surface != ShellSurface.Compact)
        {
            return false;
        }

        surface = ShellSurface.Hidden;
        if (suppress)
        {
            suppressToggleUntil = now() + sameClickWindow;
        }

        return true;
    }

    private void NoteActivation()
    {
        lastActivation = now();
        suppressToggleUntil = null;
    }

    private static int Scaled(int dips, int dpi) =>
        (int)Math.Round(dips * ((dpi <= 0 ? BaselineDpi : dpi) / (double)BaselineDpi));

    private enum TaskbarEdge
    {
        Bottom,
        Top,
        Right,
        Left
    }

    /// <summary>
    /// The screen edge the tray icon belongs to. An icon outside the work area names it directly;
    /// an auto-hidden taskbar or the overflow flyout leaves the icon inside, so the nearest edge
    /// wins, with the bottom preferred on a tie.
    /// </summary>
    private static (TaskbarEdge Edge, bool Docked) EdgeOf(ShellRect icon, ShellRect work)
    {
        if (icon.Y >= work.Y + work.Height)
        {
            return (TaskbarEdge.Bottom, true);
        }

        if (icon.Y + icon.Height <= work.Y)
        {
            return (TaskbarEdge.Top, true);
        }

        if (icon.X + icon.Width <= work.X)
        {
            return (TaskbarEdge.Left, true);
        }

        if (icon.X >= work.X + work.Width)
        {
            return (TaskbarEdge.Right, true);
        }

        var x = icon.X + icon.Width / 2;
        var y = icon.Y + icon.Height / 2;
        var best = (Edge: TaskbarEdge.Bottom, Distance: work.Y + work.Height - y);
        foreach (var candidate in new[]
        {
            (Edge: TaskbarEdge.Top, Distance: y - work.Y),
            (Edge: TaskbarEdge.Right, Distance: work.X + work.Width - x),
            (Edge: TaskbarEdge.Left, Distance: x - work.X)
        })
        {
            if (candidate.Distance < best.Distance)
            {
                best = candidate;
            }
        }

        return (best.Edge, false);
    }

    private static int AnchorX(ShellPoint anchor, ShellRect iconBounds, ShellRect workArea, int width) =>
        EdgeOf(iconBounds, workArea) switch
        {
            (TaskbarEdge.Left, true) => workArea.X,
            (TaskbarEdge.Left, false) => iconBounds.X + iconBounds.Width + AnchorGap,
            (TaskbarEdge.Right, true) => workArea.X + workArea.Width - width,
            (TaskbarEdge.Right, false) => iconBounds.X - width - AnchorGap,
            _ => anchor.X - width / 2
        };

    private static int AnchorY(ShellPoint anchor, ShellRect iconBounds, ShellRect workArea, int height) =>
        EdgeOf(iconBounds, workArea).Edge switch
        {
            TaskbarEdge.Top => iconBounds.Y + iconBounds.Height + AnchorGap,
            TaskbarEdge.Bottom => iconBounds.Y - height - AnchorGap,
            _ => anchor.Y - height / 2
        };
}
