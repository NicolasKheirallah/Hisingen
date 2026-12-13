using System.Runtime.InteropServices;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Hisingen.App.Platform;

/// <summary>Live monitor facts in virtual-screen physical pixels, and DPI-safe window moves.</summary>
internal static class MonitorProbe
{
    private const uint DefaultToPrimary = 1;
    private const uint DefaultToNearest = 2;

    /// <summary>The work area and DPI of the monitor at (or nearest to) a point.</summary>
    public static bool TryAt(int x, int y, out ShellRect work, out int dpi) =>
        TryRead(MonitorFromPoint(new PointInt32(x, y), DefaultToNearest), out work, out dpi);

    public static bool TryPrimary(out ShellRect work, out int dpi) =>
        TryRead(MonitorFromPoint(new PointInt32(0, 0), DefaultToPrimary), out work, out dpi);

    public static IReadOnlyList<ShellRect> WorkAreas()
    {
        var areas = new List<ShellRect>();
        bool Collect(nint monitor, nint deviceContext, nint rect, nint data)
        {
            if (TryRead(monitor, out var work, out _))
            {
                areas.Add(work);
            }

            return true;
        }

        MonitorEnumProcedure callback = Collect;
        EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);
        return areas;
    }

    /// <summary>
    /// Moving across monitors with different scale raises WM_DPICHANGED, and WinUI then resizes
    /// the window by the DPI ratio. Applying the bounds again lands the requested pixels.
    /// </summary>
    public static void MoveAndResize(AppWindow window, RectInt32 bounds)
    {
        window.MoveAndResize(bounds);
        if (window.Size.Width != bounds.Width || window.Size.Height != bounds.Height)
        {
            window.MoveAndResize(bounds);
        }
    }

    private static bool TryRead(nint monitor, out ShellRect work, out int dpi)
    {
        work = default;
        dpi = 96;
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        work = new ShellRect(
            info.Work.Left, info.Work.Top,
            info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        if (GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
        {
            dpi = (int)dpiX;
        }

        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal NativeRect Monitor;
        internal NativeRect Work;
        internal uint Flags;
    }

    private delegate bool MonitorEnumProcedure(nint monitor, nint deviceContext, nint rect, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(PointInt32 point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EnumDisplayMonitors(
        nint deviceContext, nint clip, MonitorEnumProcedure callback, nint data);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
}
