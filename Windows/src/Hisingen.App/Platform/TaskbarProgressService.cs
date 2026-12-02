using System.ComponentModel;
using System.Runtime.InteropServices;
using Hisingen.Domain;

namespace Hisingen.App.Platform;

/// <summary>
/// Charging progress on the taskbar button of the main window. ITaskbarList3 is reached through
/// hand-declared COM so the unpackaged development build works without CsWin32 or package identity.
/// The host calls <see cref="Attach"/> and forwards the registered TaskbarButtonCreated message to
/// <see cref="HandleMessage"/> from its window subclass. Every shell failure is logged and ignored;
/// <see cref="Clear"/> is the single idle, hidden and sign-out path.
/// </summary>
public sealed class TaskbarProgressService : IDisposable
{
    private const int SOk = 0;
    private const int RpcChangedMode = unchecked((int)0x80010106);
    private const uint TbpfNoProgress = 0;
    private const uint TbpfIndeterminate = 1;
    private const uint TbpfNormal = 2;
    private const int IconSize = 16;
    private const int MaxDescriptionLength = 64;

    private readonly uint taskbarButtonCreated;
    private nint hwnd;
    private Native.ITaskbarList3? taskbar;
    private bool initializedHere;
    private int lastValue;
    private int lastMax;
    private string? lastDescription;
    private bool hasProgress;
    private int overlayPercent = -1;
    private string? overlayDescription;
    private bool disposed;

    public TaskbarProgressService() =>
        taskbarButtonCreated = Native.RegisterWindowMessage("TaskbarButtonCreated");

    /// <summary>The message id the host's window subclass must forward.</summary>
    public uint TaskbarButtonCreatedMessage => taskbarButtonCreated;

    public bool IsAttached => hwnd != nint.Zero && taskbar is not null;

    /// <summary>Binds the progress bar to a window handle. Safe to call again on recreation.</summary>
    public void Attach(nint window)
    {
        if (disposed || window == nint.Zero)
        {
            return;
        }

        hwnd = window;
        if (EnsureTaskbar() is not null)
        {
            Reapply();
        }
    }

    /// <summary>
    /// Consumes the registered taskbar message. Returns true only for that message; the host may
    /// pass its whole WndProc through this method. The bar is rebuilt and state reapplied.
    /// </summary>
    public bool HandleMessage(uint message)
    {
        if (message == 0 || message != taskbarButtonCreated)
        {
            return false;
        }

        try
        {
            if (EnsureTaskbar() is not null)
            {
                Reapply();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("taskbar-button-created", exception);
        }

        return true;
    }

    /// <summary>Shows the charging fraction on a 0..100 bar and adds a neutral battery overlay.</summary>
    public void SetProgress(int value, int max) => SetProgress(value, max, null);

    /// <summary>
    /// The optional overlay description must be plain status text. Callers pass a localized string
    /// such as "Charging"; VINs, locations and identifiers are stripped before it reaches the shell.
    /// </summary>
    public void SetProgress(int value, int max, string? overlayDescription)
    {
        if (disposed || hwnd == nint.Zero || EnsureTaskbar() is not { } bar)
        {
            return;
        }

        var percent = TaskbarProgressMapping.MapPercent(value, max);
        var hr = bar.SetProgressValue(hwnd, (ulong)percent, 100);
        if (hr < 0)
        {
            Failed("taskbar-progress-value", hr);
            return;
        }

        hr = bar.SetProgressState(hwnd, max <= 0 ? TbpfIndeterminate : TbpfNormal);
        if (hr < 0)
        {
            Failed("taskbar-progress-state", hr);
            return;
        }

        lastValue = value;
        lastMax = max;
        lastDescription = overlayDescription;
        hasProgress = true;
        UpdateOverlay(bar, percent, overlayDescription);
    }

    /// <summary>Removes the bar and overlay. Call whenever charging ends, the window hides or sign-out starts.</summary>
    public void Clear()
    {
        lastValue = 0;
        lastMax = 0;
        hasProgress = false;
        ClearOverlay();

        if (disposed || hwnd == nint.Zero || taskbar is null)
        {
            return;
        }

        var hr = taskbar.SetProgressState(hwnd, TbpfNoProgress);
        if (hr < 0)
        {
            Failed("taskbar-progress-clear", hr);
        }

        hr = taskbar.SetProgressValue(hwnd, 0, 100);
        if (hr < 0)
        {
            Failed("taskbar-progress-zero", hr);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        Clear();
        disposed = true;
        if (taskbar is not null)
        {
            Marshal.ReleaseComObject(taskbar);
            taskbar = null;
        }

        if (initializedHere)
        {
            Native.CoUninitialize();
            initializedHere = false;
        }
    }

    private Native.ITaskbarList3? EnsureTaskbar()
    {
        if (taskbar is not null)
        {
            return taskbar;
        }

        try
        {
            var init = initializedHere ? SOk : Native.CoInitializeEx(nint.Zero, Native.CoinitApartmentThreaded);
            if (init >= 0)
            {
                initializedHere = true;
            }
            else if (init != RpcChangedMode)
            {
                Failed("taskbar-com-init", init);
                return null;
            }

            var hr = Native.CreateTaskbarList(
                in Native.ClsidTaskbarList, nint.Zero, Native.ClsctxInprocServer,
                in Native.IidTaskbarList3, out Native.ITaskbarList3? created);
            if (hr < 0 || created is null)
            {
                Failed("taskbar-create", hr);
                return null;
            }

            hr = created.HrInit();
            if (hr < 0)
            {
                Failed("taskbar-init", hr);
                Marshal.ReleaseComObject(created);
                return null;
            }

            taskbar = created;
            return taskbar;
        }
        catch (Exception exception)
        {
            StartupLog.Write("taskbar-attach", exception);
            return null;
        }
    }

    private void Reapply()
    {
        if (hasProgress)
        {
            SetProgress(lastValue, lastMax, lastDescription);
            return;
        }

        if (hwnd != nint.Zero && taskbar is not null)
        {
            var hr = taskbar.SetProgressState(hwnd, TbpfNoProgress);
            if (hr < 0)
            {
                Failed("taskbar-progress-reset", hr);
            }
        }
    }

    private void UpdateOverlay(Native.ITaskbarList3 bar, int percent, string? description)
    {
        var safeDescription = SafeDescription(description);
        if (percent == overlayPercent && string.Equals(safeDescription, overlayDescription, StringComparison.Ordinal))
        {
            return;
        }

        ClearOverlay();
        var icon = CreateChargingIcon(percent);
        if (icon == nint.Zero)
        {
            return;
        }

        var hr = bar.SetOverlayIcon(hwnd, icon, safeDescription);
        Native.DestroyIcon(icon);
        if (hr < 0)
        {
            Failed("taskbar-overlay", hr);
            return;
        }

        overlayPercent = percent;
        overlayDescription = safeDescription;
    }

    private void ClearOverlay()
    {
        if (overlayPercent < 0 || hwnd == nint.Zero || taskbar is null)
        {
            return;
        }

        var hr = taskbar.SetOverlayIcon(hwnd, nint.Zero, null);
        if (hr < 0)
        {
            Failed("taskbar-overlay-clear", hr);
        }

        overlayPercent = -1;
        overlayDescription = null;
    }

    /// <summary>
    /// Draws a small battery outline with a proportional fill. The pixels encode only a fraction;
    /// no vehicle, account, location or network value is derivable from the icon.
    /// </summary>
    private static nint CreateChargingIcon(int percent)
    {
        var pixels = new byte[IconSize * IconSize * 4];
        var filled = (int)Math.Round(percent / 100.0 * 9, MidpointRounding.AwayFromZero);
        for (var y = 0; y < IconSize; y++)
        {
            for (var x = 0; x < IconSize; x++)
            {
                var outline = x is 2 or 12 && y is >= 5 and <= 10
                    || y is 5 or 10 && x is >= 2 and <= 12
                    || x == 13 && y is 7 or 8;
                var fill = x is >= 3 and <= 11 && y is >= 6 and <= 9
                    && x < 3 + filled;
                if (!outline && !fill)
                {
                    continue;
                }

                var offset = ((IconSize - 1 - y) * IconSize + x) * 4;
                pixels[offset] = fill ? (byte)90 : (byte)210;
                pixels[offset + 1] = fill ? (byte)205 : (byte)210;
                pixels[offset + 2] = fill ? (byte)60 : (byte)210;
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

            StartupLog.Write("taskbar-overlay-bitmap",
                new Win32Exception(Marshal.GetLastWin32Error()));
            return nint.Zero;
        }

        var info = new Native.IconInfo { IsIcon = 1, Mask = monochrome, Color = color };
        var icon = Native.CreateIconIndirect(ref info);
        Native.DeleteObject(color);
        Native.DeleteObject(monochrome);
        if (icon == nint.Zero)
        {
            StartupLog.Write("taskbar-overlay-icon", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return icon;
    }

    private static string? SafeDescription(string? description)
    {
        var scrubbed = DiagnosticRedactor.RedactVins(description ?? string.Empty);
        var visible = new string(scrubbed.Where(character => !char.IsControl(character))
            .Take(MaxDescriptionLength).ToArray()).Trim();
        return visible.Length == 0 ? null : visible;
    }

    private static void Failed(string stage, int hr) =>
        StartupLog.Write(stage, new COMException("A Windows shell call failed.", hr));

    private static class Native
    {
        internal const int CoinitApartmentThreaded = 0x0002;
        internal const uint ClsctxInprocServer = 0x0001;

        internal static readonly Guid ClsidTaskbarList = new("56fdf344-fd6d-11d0-958a-006097c9a090");
        internal static readonly Guid IidTaskbarList3 = new("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf");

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
            [PreserveSig] int SetThumbnailClip(nint window, nint clip);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern int CoInitializeEx(nint reserved, uint coInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern void CoUninitialize();

        [DllImport("ole32.dll", EntryPoint = "CoCreateInstance", ExactSpelling = true)]
        internal static extern int CreateTaskbarList(
            in Guid clsid, nint outer, uint context, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out ITaskbarList3 result);

        [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW",
            ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string message);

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
