using System.Globalization;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App.Platform;

/// <summary>A persisted expanded-window placement: the normal (not maximized) bounds in physical
/// pixels, the DPI they were written at (0 when unknown) and whether the window was maximized.</summary>
internal readonly record struct SavedWindowFrame(ShellRect Rect, int Dpi, bool Maximized);

/// <summary>
/// Placement rules with no window, monitor or preference dependency, so multi-monitor, DPI and
/// taskbar cases can be tested on a one-monitor machine. All rectangles are physical pixels in
/// virtual-screen coordinates.
/// </summary>
internal static class WindowGeometry
{
    public const int FloatingWidthDip = 320;
    public const int FloatingHeightDip = 180;
    private const int FloatingMarginDip = 16;

    // A window is reachable while this much of its top strip can still be grabbed.
    private const int GrabWidth = 64;
    private const int GrabHeight = 48;
    private const int TopTolerance = 16;

    /// <summary>Reads "x,y,width,height[,dpi[,maximized]]"; older four and five field values load.</summary>
    public static bool TryParseFrame(string? text, out SavedWindowFrame frame)
    {
        frame = default;
        var parts = (text ?? string.Empty).Split(',');
        if (parts.Length is < 4 or > 6
            || !int.TryParse(parts[0], out var x)
            || !int.TryParse(parts[1], out var y)
            || !int.TryParse(parts[2], out var width)
            || !int.TryParse(parts[3], out var height)
            || width <= 0 || height <= 0)
        {
            return false;
        }

        var dpi = parts.Length >= 5 && int.TryParse(parts[4], out var parsed) && parsed > 0 ? parsed : 0;
        var maximized = parts.Length == 6 && parts[5] == "1";
        frame = new SavedWindowFrame(new ShellRect(x, y, width, height), dpi, maximized);
        return true;
    }

    public static string FormatFrame(SavedWindowFrame frame)
    {
        int[] fields = [frame.Rect.X, frame.Rect.Y, frame.Rect.Width, frame.Rect.Height, frame.Dpi];
        var saved = string.Join(',', fields.Select(field => field.ToString(CultureInfo.InvariantCulture)));
        return frame.Maximized ? saved + ",1" : saved;
    }

    /// <summary>
    /// True when the window's title strip can be grabbed on at least one work area: at least 64 px
    /// of width overlap, the top edge not above that area and at least 48 px above its bottom.
    /// </summary>
    public static bool IsReachable(ShellRect window, IReadOnlyList<ShellRect> workAreas)
    {
        foreach (var work in workAreas)
        {
            var overlap = Math.Min(window.X + window.Width, work.X + work.Width) - Math.Max(window.X, work.X);
            if (overlap >= GrabWidth
                && window.Y >= work.Y - TopTolerance
                && window.Y <= work.Y + work.Height - GrabHeight
                && window.Y + window.Height >= work.Y + GrabHeight)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The charging panel keeps its DIP size on whichever monitor it sits on.</summary>
    public static ShellRect FloatingFrame(int x, int y, int dpi)
    {
        var scale = Scale(dpi);
        return new ShellRect(x, y,
            (int)Math.Round(FloatingWidthDip * scale), (int)Math.Round(FloatingHeightDip * scale));
    }

    /// <summary>First-show position: the bottom-right corner of the work area, inset by 16 DIP.</summary>
    public static ShellRect DefaultFloatingFrame(ShellRect workArea, int dpi)
    {
        var size = FloatingFrame(0, 0, dpi);
        var margin = (int)Math.Round(FloatingMarginDip * Scale(dpi));
        return ShellViewModel.ClampToWorkArea(
            new ShellRect(
                workArea.X + workArea.Width - size.Width - margin,
                workArea.Y + workArea.Height - size.Height - margin,
                size.Width, size.Height),
            workArea);
    }

    private static double Scale(int dpi) => (dpi <= 0 ? 96 : dpi) / 96d;
}
