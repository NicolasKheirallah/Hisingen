namespace Hisingen.App.Platform
{
    /// <summary>
    /// The browser-handoff seam for interactive sign-in, matching the macOS presenter's injected
    /// `openInBrowser`. The host supplies the concrete launcher, so a sign-in flow can be driven
    /// without opening a browser and a failed handoff is a boolean the UI can handle.
    /// </summary>
    public interface IUriLauncher
    {
        /// <summary>Returns true only when the OS accepted the URI for opening.</summary>
        Task<bool> Open(Uri uri);
    }
}
