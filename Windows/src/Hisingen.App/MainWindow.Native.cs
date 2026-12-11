using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    /// <summary>Writes the minimum window size (MINMAXINFO.ptMinTrackSize) scaled for the window's monitor.</summary>
    private static void ApplyMinimumTrackSize(nint window, nint minMaxInfo)
    {
        try
        {
            var scale = TrayIcon.GetWindowDpi(window) / 96d;
            Marshal.WriteInt32(minMaxInfo, 24, (int)Math.Round(MinimumWidthDip * scale));
            // A 560 DIP minimum track is taller than a short work area (for example a
            // laptop panel under a taskbar at high DPI): Windows then refuses to shrink
            // the window onto that monitor at all. Cap the track at the work height.
            var heightDip = MinimumTrackHeightDip(MinimumHeightDip, WorkHeightDip(window, scale));
            Marshal.WriteInt32(minMaxInfo, 28, (int)Math.Round(heightDip * scale));
        }
        catch (Exception exception)
        {
            StartupLog.Write("min-size", exception);
        }
    }

    /// <summary>
    /// The minimum-track height in DIPs: the requested minimum, capped at the current
    /// monitor's work-area height in DIPs. A non-positive work height (the monitor probe
    /// failed) leaves the requested minimum untouched.
    /// </summary>
    internal static int MinimumTrackHeightDip(int minimumDip, int workHeightDip) =>
        workHeightDip > 0 ? Math.Min(minimumDip, workHeightDip) : minimumDip;

    /// <summary>The window monitor's work-area height in DIPs, or 0 when it cannot be read.</summary>
    private static int WorkHeightDip(nint window, double scale)
    {
        try
        {
            var monitor = MonitorFromWindow(window, 2);
            if (monitor == 0)
            {
                return 0;
            }

            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info))
            {
                return 0;
            }

            var workPhysical = info.Work.Bottom - info.Work.Top;
            return workPhysical > 0 && scale > 0
                ? (int)Math.Round(workPhysical / scale)
                : 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("min-size-work-area", exception);
            return 0;
        }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        internal int X;
        internal int Y;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private delegate nint SubclassProcedure(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure callback, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    // Windows shutdown/logoff posts WM_QUERYENDSESSION, then WM_ENDSESSION. Without handling,
    // OnClosing would cancel the close Windows sends next and hide to the tray in a dying
    // session instead of quitting. A second subclass (id 37) keeps the tray subclass (id 2)
    // untouched: every other message still flows through DefSubclassProc to it.
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const nuint SessionEndSubclassId = 37;

    private bool sessionEnding;
    private bool sessionEndHooked;
    private SubclassProcedure? sessionEndProcedure;

    internal static bool IsQueryEndSessionMessage(uint message) => message == WmQueryEndSession;

    internal static bool IsEndSessionMessage(uint message) => message == WmEndSession;

    private void EnsureSessionEndHook()
    {
        if (sessionEndHooked)
        {
            return;
        }

        try
        {
            sessionEndProcedure ??= OnSessionEndMessage;
            var hwnd = WindowNative.GetWindowHandle(this);
            sessionEndHooked = SetWindowSubclass(hwnd, sessionEndProcedure, SessionEndSubclassId, 0);
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-end-hook", exception);
        }
    }

    private void RemoveSessionEndHook()
    {
        if (!sessionEndHooked || sessionEndProcedure is null)
        {
            return;
        }

        try
        {
            RemoveWindowSubclass(WindowNative.GetWindowHandle(this), sessionEndProcedure, SessionEndSubclassId);
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-end-hook", exception);
        }
        finally
        {
            sessionEndHooked = false;
        }
    }

    private nint OnSessionEndMessage(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        if (IsQueryEndSessionMessage(message))
        {
            // TRUE: allow the session to end; there is nothing to veto.
            return 1;
        }

        if (IsEndSessionMessage(message))
        {
            // Set the flag and flush before DefSubclassProc, so any close it raises already
            // sees a session end and OnClosing follows the quit path instead of the tray.
            sessionEnding = true;
            FlushPendingFrame();
            if (wParam != 0)
            {
                try
                {
                    (Application.Current as App)?.RequestQuit();
                }
                catch (Exception exception)
                {
                    StartupLog.Write("session-end-quit", exception);
                }
            }
        }

        return DefSubclassProc(window, message, wParam, lParam);
    }
}
