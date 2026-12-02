using Hisingen.Domain;

namespace Hisingen.App.Platform;

/// <summary>Per-action outcome of applying edited shortcuts. Win32Error is zero when registered;
/// 1409 means another application already owns the combination.</summary>
public readonly record struct HotkeyApplyResult(
    HotkeyAction Action, string Binding, bool Registered, int Win32Error)
{
    public const int ConflictError = 1409;

    public bool IsConflict => Win32Error == ConflictError;
}

/// <summary>
/// Owns the app's global shortcuts. Applying a new set registers only changed combinations; a
/// failed registration is reported for that action and the previous working binding stays active.
/// Every callback is navigation, refresh or the panel toggle, never a vehicle command.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private readonly nint window;
    private readonly Action<HotkeyAction> pressed;
    private readonly Dictionary<HotkeyAction, (HotkeyBinding Binding, GlobalHotkey Hotkey)> active = [];
    private bool disposed;

    public HotkeyManager(nint window, Action<HotkeyAction> pressed)
    {
        if (window == 0)
        {
            throw new ArgumentException("A window handle is required.", nameof(window));
        }

        ArgumentNullException.ThrowIfNull(pressed);
        this.window = window;
        this.pressed = pressed;
    }

    /// <summary>
    /// Re-registers changed actions and returns one result per requested action. An unchanged
    /// binding keeps its existing registration, and a failed change leaves the old one in place.
    /// </summary>
    public IReadOnlyList<HotkeyApplyResult> Apply(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(bindings);

        var results = new List<HotkeyApplyResult>();
        var claimed = new HashSet<(HotkeyModifierKeys, int)>();
        foreach (var action in HotkeyBindings.Actions)
        {
            if (!bindings.TryGetValue(action, out var desired))
            {
                Remove(action);
                continue;
            }

            var text = HotkeyBindings.Serialize(desired);
            if (active.TryGetValue(action, out var current) && current.Binding == desired)
            {
                results.Add(new HotkeyApplyResult(action, text, true, 0));
                continue;
            }

            // Win32 rejects the second registration of a combination with 1409. Report it here as
            // well so a duplicate inside the saved set cannot take a working binding away.
            if (!claimed.Add((desired.Modifiers, desired.VirtualKey)))
            {
                results.Add(new HotkeyApplyResult(action, text, false, HotkeyApplyResult.ConflictError));
                continue;
            }

            var candidate = Create(action, desired);
            var registration = candidate.Register();
            if (!registration.IsRegistered)
            {
                candidate.Dispose();
                results.Add(new HotkeyApplyResult(action, text, false, registration.Win32Error));
                continue;
            }

            Remove(action);
            active.Add(action, (desired, candidate));
            results.Add(new HotkeyApplyResult(action, text, true, 0));
        }

        foreach (var action in active.Keys.Except(bindings.Keys).ToArray())
        {
            Remove(action);
        }

        return results;
    }

    private GlobalHotkey Create(HotkeyAction action, HotkeyBinding binding)
    {
        var modifiers = HotkeyModifiers.None;
        if ((binding.Modifiers & HotkeyModifierKeys.Windows) != 0)
        {
            modifiers |= HotkeyModifiers.Windows;
        }

        if ((binding.Modifiers & HotkeyModifierKeys.Control) != 0)
        {
            modifiers |= HotkeyModifiers.Control;
        }

        if ((binding.Modifiers & HotkeyModifierKeys.Alt) != 0)
        {
            modifiers |= HotkeyModifiers.Alt;
        }

        if ((binding.Modifiers & HotkeyModifierKeys.Shift) != 0)
        {
            modifiers |= HotkeyModifiers.Shift;
        }

        return new GlobalHotkey(window, modifiers, (uint)binding.VirtualKey, () => pressed(action));
    }

    private void Remove(HotkeyAction action)
    {
        if (!active.Remove(action, out var current))
        {
            return;
        }

        current.Hotkey.Dispose();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreach (var action in active.Keys.ToArray())
        {
            Remove(action);
        }
    }
}
