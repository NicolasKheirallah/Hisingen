using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;

namespace Hisingen.App.Platform;

/// <summary>
/// The in-app sign-in browser keeps its profile in per-user local state, never beside the
/// executable. A read-only install or a copied app then cannot inherit an old browser session.
/// </summary>
internal static class WebView2Profile
{
    internal static string Path { get; } = AppDataDirectory.Combine("WebView2");

    private static readonly BrowserProfileCleanup Cleanup = new(Path);

    internal static bool Clear() => Cleanup.Clear();

    internal static bool Prepare() => Cleanup.Prepare();

    /// <summary>
    /// Prepares with a bounded wait for a pending erase still releasing its files (the previous
    /// sign-in browser process exiting after its window closed). Five seconds of polling covers
    /// that exit with margin; after it the caller falls back exactly as a failed prepare did.
    /// </summary>
    internal static Task<bool> PrepareAsync(CancellationToken cancellationToken = default) =>
        Cleanup.PrepareAsync(
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100), cancellationToken);
}
