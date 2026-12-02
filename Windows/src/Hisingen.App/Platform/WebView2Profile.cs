using Hisingen.Persistence.Security;

namespace Hisingen.App.Platform;

/// <summary>
/// The in-app sign-in browser keeps its profile in per-user local state, never beside the
/// executable. A read-only install or a copied app then cannot inherit an old browser session.
/// </summary>
internal static class WebView2Profile
{
    internal static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hisingen", "WebView2");

    private static readonly BrowserProfileCleanup Cleanup = new(Path);

    internal static bool Clear() => Cleanup.Clear();

    internal static bool Prepare() => Cleanup.Prepare();
}
