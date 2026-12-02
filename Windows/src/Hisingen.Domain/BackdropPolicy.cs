namespace Hisingen.Domain;

/// <summary>
/// Decides whether a window keeps a system material or falls back to its solid canvas.
/// Pure policy shared by the main window and the tray flyout; no platform types.
/// </summary>
public static class BackdropPolicy
{
    /// <summary>
    /// True in a contrast theme, where system resources own the surface, and in battery saver,
    /// where Windows drops the translucent material.
    /// </summary>
    public static bool UseSolid(bool highContrast, bool batterySaver) => highContrast || batterySaver;
}
