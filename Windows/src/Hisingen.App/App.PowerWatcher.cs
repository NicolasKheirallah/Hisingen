using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>
    /// A hidden top-level window on the UI thread that receives WM_POWERBROADCAST (system suspend and
    /// resume) and WM_WTSSESSION_CHANGE (session lock and unlock). It needs no package reference and
    /// is created on the UI thread, so its callbacks already run there.
    /// </summary>
    private sealed class SystemPowerWatcher : IDisposable
    {
        private const string ClassName = "Hisingen.SystemPowerWatcher";
        private const uint WmPowerBroadcast = 0x0218;
        private const uint WmWtsSessionChange = 0x02B1;
        private const long PbtApmSuspend = 0x0004;
        private const long PbtApmResumeSuspend = 0x0007;
        private const long PbtApmResumeAutomatic = 0x0012;
        private const long PbtPowerSettingChange = 0x8013;
        private const long WtsSessionUnlock = 0x8;
        private static readonly Guid SessionDisplayStatus = new(0x2b84c20e, 0xad23, 0x4ddf,
            0x93, 0xdb, 0x05, 0xff, 0xbd, 0x7e, 0xfc, 0xa5);
        private const uint WsPopup = 0x80000000;
        private const int NotifyForThisSession = 0;
        private const int ErrorClassAlreadyExists = 1410;

        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint Size;
            public uint Style;
            public IntPtr WindowProcedure;
            public int ClassExtra;
            public int WindowExtra;
            public IntPtr Instance;
            public IntPtr Icon;
            public IntPtr Cursor;
            public IntPtr Background;
            public string? MenuName;
            public string ClassName;
            public IntPtr SmallIcon;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WindowClass windowClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? moduleName);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hwnd, int flags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, in Guid setting, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        // Keeps the native callback alive for the life of the window.
        private readonly WindowProc procedure;
        private readonly Action onSuspend;
        private readonly Action onResume;
        private readonly Action<bool> onDisplaySleeping;
        private IntPtr hwnd;
        private IntPtr displayRegistration;

        public bool DisplaySleeping { get; private set; }

        private SystemPowerWatcher(Action onSuspend, Action onResume, Action<bool> onDisplaySleeping)
        {
            this.onSuspend = onSuspend;
            this.onResume = onResume;
            this.onDisplaySleeping = onDisplaySleeping;
            procedure = WindowMessage;
        }

        /// <summary>Returns null, with the failure logged, when the window cannot be created.</summary>
        public static SystemPowerWatcher? TryCreate(Action onSuspend, Action onResume, Action<bool> onDisplaySleeping)
        {
            var watcher = new SystemPowerWatcher(onSuspend, onResume, onDisplaySleeping);
            try
            {
                watcher.Create();
                return watcher;
            }
            catch (Exception exception)
            {
                StartupLog.Write("power-watcher", exception);
                watcher.Dispose();
                return null;
            }
        }

        private void Create()
        {
            var instance = GetModuleHandle(null);
            var windowClass = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                WindowProcedure = Marshal.GetFunctionPointerForDelegate(procedure),
                Instance = instance,
                ClassName = ClassName
            };
            if (RegisterClassEx(ref windowClass) == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            hwnd = CreateWindowEx(0, ClassName, ClassName, WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            if (!WTSRegisterSessionNotification(hwnd, NotifyForThisSession))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            displayRegistration = RegisterPowerSettingNotification(hwnd, in SessionDisplayStatus, 0);
            if (displayRegistration == IntPtr.Zero)
            {
                StartupLog.Write("display-power", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
        }

        private IntPtr WindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (message == WmPowerBroadcast)
                {
                    var mode = wParam.ToInt64();
                    if (mode == PbtApmSuspend)
                    {
                        onSuspend();
                    }
                    else if (mode is PbtApmResumeAutomatic or PbtApmResumeSuspend)
                    {
                        onResume();
                    }
                    else if (mode == PbtPowerSettingChange && lParam != IntPtr.Zero
                        && Marshal.PtrToStructure<Guid>(lParam) == SessionDisplayStatus
                        && Marshal.ReadInt32(lParam, 16) >= sizeof(uint))
                    {
                        DisplaySleeping = Marshal.ReadInt32(lParam, 20) == 0;
                        onDisplaySleeping(DisplaySleeping);
                    }

                    return new IntPtr(1);
                }

                if (message == WmWtsSessionChange)
                {
                    var reason = wParam.ToInt64();
                    if (reason == WtsSessionUnlock)
                    {
                        onResume();
                    }

                    return IntPtr.Zero;
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("power-event", exception);
            }

            return DefWindowProc(window, message, wParam, lParam);
        }

        public void Dispose()
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (displayRegistration != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(displayRegistration);
                displayRegistration = IntPtr.Zero;
            }

            WTSUnRegisterSessionNotification(hwnd);
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }
    }
}
