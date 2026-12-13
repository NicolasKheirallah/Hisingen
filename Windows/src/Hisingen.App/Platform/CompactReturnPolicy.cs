namespace Hisingen.App.Platform;

/// <summary>
/// Remembers whether the main window was really on screen when the compact panel covered it.
/// Only then does closing the panel bring it back: a window closed to the tray or minimized
/// stays where the reader left it.
/// </summary>
internal sealed class CompactReturnPolicy
{
    private bool pending;

    public void CompactOpened(bool expandedOnScreen) => pending |= expandedOnScreen;

    public void Reset() => pending = false;

    /// <summary>True once, when the closing panel owes the reader the main window back.</summary>
    public bool Take()
    {
        var owed = pending;
        pending = false;
        return owed;
    }
}
