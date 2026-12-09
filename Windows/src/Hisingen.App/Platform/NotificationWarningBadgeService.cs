using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Hisingen.App.Platform;

/// <summary>
/// Optional taskbar overlay that shows a warning mark while at least one car reports a warning.
/// It is the visible consumer of the ShowWarningBadge preference on Windows. Every shell call is
/// best-effort: a missing taskbar, an unpackaged identity or a COM failure leaves the app usable.
/// The overlay description is generic; no car name, VIN, account or location reaches the shell.
/// </summary>
internal sealed class NotificationWarningBadgeService
{
    private const int RpcChangedMode = unchecked((int)0x80010106);
    private const int IconSize = 16;
    private const int CoinitApartmentThreaded = 0x0002;
    private const uint ClsctxInprocServer = 0x0001;

    private static readonly Guid ClsidTaskbarList = new("56fdf344-fd6d-11d0-958a-006097c9a090");
    private static readonly Guid IidTaskbarList3 = new("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf");

    private readonly object gate = new();
    private nint lastWindow;
    private bool visible;

    public void Apply(nint window, bool show, int warningVehicleCount)
    {
        lock (gate)
        {
            if (window == nint.Zero)
            {
                return;
            }

            if (show == visible && window == lastWindow)
            {
                return;
            }

            if (!show)
            {
                if (visible)
                {
                    SetOverlay(window, nint.Zero, null);
                }

                visible = false;
                lastWindow = window;
                return;
            }

            var icon = CreateWarningIcon();
            if (icon == nint.Zero)
            {
                return;
            }

            try
            {
                var description = warningVehicleCount > 1
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        AppStrings.Get("Notification.WarningBadge.Multiple", "{0} vehicles need attention"),
                        warningVehicleCount)
                    : AppStrings.Get("Notification.WarningBadge.VehicleWarning", "Vehicle warning");
                if (SetOverlay(window, icon, description))
                {
                    visible = true;
                    lastWindow = window;
                }
            }
            finally
            {
                Native.DestroyIcon(icon);
            }
        }
    }

    private static bool SetOverlay(nint window, nint icon, string? description)
    {
        var initialized = false;
        try
        {
            var init = Native.CoInitializeEx(nint.Zero, CoinitApartmentThreaded);
            if (init >= 0)
            {
                initialized = true;
            }
            else if (init != RpcChangedMode)
            {
                return false;
            }

            var hr = Native.CreateTaskbarList(
                in ClsidTaskbarList, nint.Zero, ClsctxInprocServer, in IidTaskbarList3, out var taskbar);
            if (hr < 0 || taskbar is null)
            {
                return false;
            }

            try
            {
                hr = taskbar.HrInit();
                if (hr < 0)
                {
                    return false;
                }

                hr = taskbar.SetOverlayIcon(window, icon, description);
                return hr >= 0;
            }
            finally
            {
                Marshal.ReleaseComObject(taskbar);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("notification-warning-badge", exception);
            return false;
        }
        finally
        {
            if (initialized)
            {
                Native.CoUninitialize();
            }
        }
    }

    /// <summary>Draws a 16 px amber warning disc with a dark exclamation mark.</summary>
    private static nint CreateWarningIcon()
    {
        var pixels = new byte[IconSize * IconSize * 4];
        for (var y = 0; y < IconSize; y++)
        {
            for (var x = 0; x < IconSize; x++)
            {
                var dx = x - 7.5;
                var dy = y - 7.5;
                if (dx * dx + dy * dy > 42)
                {
                    continue;
                }

                var mark = x is 7 or 8 && y is >= 4 and <= 9
                    || x is 7 or 8 && y == 11;
                var offset = ((IconSize - 1 - y) * IconSize + x) * 4;
                pixels[offset] = mark ? (byte)32 : (byte)232;
                pixels[offset + 1] = mark ? (byte)32 : (byte)169;
                pixels[offset + 2] = mark ? (byte)32 : (byte)58;
                pixels[offset + 3] = 255;
            }
        }

        var mask = new byte[IconSize * 4];
        var color = Native.CreateBitmap(IconSize, IconSize, 1, 32, pixels);
        var monochrome = Native.CreateBitmap(IconSize, IconSize, 1, 1, mask);
        if (color == nint.Zero || monochrome == nint.Zero)
        {
            if (color != nint.Zero)
            {
                Native.DeleteObject(color);
            }

            if (monochrome != nint.Zero)
            {
                Native.DeleteObject(monochrome);
            }

            StartupLog.Write("notification-warning-bitmap",
                new Win32Exception(Marshal.GetLastWin32Error()));
            return nint.Zero;
        }

        var info = new Native.IconInfo { IsIcon = 1, Mask = monochrome, Color = color };
        var icon = Native.CreateIconIndirect(ref info);
        Native.DeleteObject(color);
        Native.DeleteObject(monochrome);
        if (icon == nint.Zero)
        {
            StartupLog.Write("notification-warning-icon",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return icon;
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct IconInfo
        {
            internal int IsIcon;
            internal int XHotspot;
            internal int YHotspot;
            internal nint Mask;
            internal nint Color;
        }

        [ComImport, Guid("56fdf342-fd6d-11d0-958a-006097c9a090"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ITaskbarList
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(nint window);
            [PreserveSig] int DeleteTab(nint window);
            [PreserveSig] int ActivateTab(nint window);
            [PreserveSig] int SetActiveAlt(nint window);
        }

        [ComImport, Guid("602d4995-b13a-429b-a66e-1935e44f4317"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ITaskbarList2 : ITaskbarList
        {
            [PreserveSig] int MarkFullscreenWindow(nint window, int fullscreen);
        }

        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ITaskbarList3 : ITaskbarList2
        {
            [PreserveSig] int SetProgressValue(nint window, ulong completed, ulong total);
            [PreserveSig] int SetProgressState(nint window, uint flags);
            [PreserveSig] int RegisterTab(nint tab, nint owner);
            [PreserveSig] int UnregisterTab(nint tab);
            [PreserveSig] int SetTabOrder(nint tab, nint insertBefore);
            [PreserveSig] int SetTabActive(nint tab, nint owner, uint reserved);
            [PreserveSig] int ThumbBarAddButtons(nint window, uint count, nint buttons);
            [PreserveSig] int ThumbBarUpdateButtons(nint window, uint count, nint buttons);
            [PreserveSig] int ThumbBarSetImageList(nint window, nint imageList);
            [PreserveSig]
            int SetOverlayIcon(
                nint window, nint icon, [MarshalAs(UnmanagedType.LPWStr)] string? description);
            [PreserveSig]
            int SetThumbnailTooltip(
                nint window, [MarshalAs(UnmanagedType.LPWStr)] string? tooltip);
            [PreserveSig]
            int SetThumbnailClip(nint window, nint clip);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern int CoInitializeEx(nint reserved, uint coInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern void CoUninitialize();

        [DllImport("ole32.dll", EntryPoint = "CoCreateInstance", ExactSpelling = true)]
        internal static extern int CreateTaskbarList(
            in Guid clsid, nint outer, uint context, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out ITaskbarList3 result);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[] pixels);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern bool DeleteObject(nint handle);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern nint CreateIconIndirect(ref IconInfo info);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool DestroyIcon(nint icon);
    }
}
