using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Hisingen.App.Platform;

[Flags]
internal enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Windows = 0x0008
}

/// <summary>Outcome of a registration attempt. Win32Error is zero when registered.</summary>
internal readonly record struct GlobalHotkeyRegistration(bool IsRegistered, int Win32Error)
{
    public static GlobalHotkeyRegistration Success { get; } = new(true, 0);
}

/// <summary>
/// A system-wide hotkey delivered to one window through WM_HOTKEY. The window is subclassed for
/// the lifetime of the registration, so the pressed callback runs on the window's UI thread.
/// Registration failure (for example a combination another application already owns) is
/// reported in the result and logged, not thrown. Dispose unregisters the key and removes the
/// subclass.
/// </summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const uint WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private static int nextId;

    private readonly nint window;
    private readonly uint modifiers;
    private readonly uint virtualKey;
    private readonly Action pressed;
    private readonly SubclassProc subclassProc;
    private readonly nuint subclassId;
    private readonly int hotkeyId;
    private bool subclassed;
    private bool registered;
    private bool disposed;

    public GlobalHotkey(nint window, HotkeyModifiers modifiers, uint virtualKey, Action pressed)
    {
        if (window == 0)
        {
            throw new ArgumentException("A window handle is required.", nameof(window));
        }

        ArgumentNullException.ThrowIfNull(pressed);
        this.window = window;
        this.modifiers = (uint)modifiers | ModNoRepeat;
        this.virtualKey = virtualKey;
        this.pressed = pressed;
        hotkeyId = Interlocked.Increment(ref nextId);
        subclassId = (nuint)hotkeyId;
        subclassProc = OnSubclassMessage;
    }

    public bool IsRegistered => registered;

    /// <summary>Registers the key. Safe to call again after a failure; a no-op when registered.</summary>
    public GlobalHotkeyRegistration Register()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (registered)
        {
            return GlobalHotkeyRegistration.Success;
        }

        if (!subclassed)
        {
            if (!SetWindowSubclass(window, subclassProc, subclassId, 0))
            {
                return Failure("subclass", Marshal.GetLastPInvokeError());
            }

            subclassed = true;
        }

        if (!RegisterHotKey(window, hotkeyId, modifiers, virtualKey))
        {
            var error = Marshal.GetLastPInvokeError();
            RemoveSubclass();
            return Failure("register", error);
        }

        registered = true;
        return GlobalHotkeyRegistration.Success;
    }

    /// <summary>Releases the key without disposing the object; Register can be called again.</summary>
    public void Unregister()
    {
        if (registered)
        {
            UnregisterHotKey(window, hotkeyId);
            registered = false;
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Unregister();
        RemoveSubclass();
    }

    private static GlobalHotkeyRegistration Failure(string stage, int error)
    {
        StartupLog.Write("global-hotkey-" + stage, new Win32Exception(error));
        return new GlobalHotkeyRegistration(false, error);
    }

    private void RemoveSubclass()
    {
        if (subclassed)
        {
            RemoveWindowSubclass(window, subclassProc, subclassId);
            subclassed = false;
        }
    }

    private nint OnSubclassMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint refData)
    {
        if (message == WmHotkey && wParam == (nuint)hotkeyId && registered)
        {
            try
            {
                pressed();
            }
            catch (Exception exception)
            {
                StartupLog.Write("global-hotkey-pressed", exception);
            }

            return 0;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
