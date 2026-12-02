using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Security;

namespace Hisingen.App.Views;

/// <summary>
/// Compatibility entry point for the older sign-in host. It owns no browser, no WebView2 event
/// wiring and no callback path: it delegates to <see cref="SignInBrowserWindow"/>, the existing
/// embedded surface that cancels the redirect navigation and lets the host fall back to the
/// system browser and the paste field. The validated callback is returned to the caller, which
/// hands it to <see cref="InteractiveSignInHost"/>. Nothing here logs a URL, state,
/// code or token.
/// </summary>
internal sealed class PolestarSignInWindow
{
    private readonly PolestarBrowserFlow flow;

    public PolestarSignInWindow(PolestarBrowserFlow flow)
    {
        this.flow = flow ?? throw new ArgumentNullException(nameof(flow));
    }

    public async Task<Uri?> AuthorizeAsync(DateTimeOffset expiresAt)
    {
        var remaining = expiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }

        var completion = new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        SignInBrowserWindow? browser = null;
        void OnCallback(object? sender, Uri callback) => completion.TrySetResult(flow.Callback(callback));
        void OnUnavailable(object? sender, string message) => completion.TrySetResult(null);
        void OnCancelled(object? sender, EventArgs args) => completion.TrySetResult(null);

        try
        {
            // Same redirect MainWindow uses for the embedded sign-in; no new scheme is introduced.
            browser = new SignInBrowserWindow(flow.AuthorizationUrl, new Uri(PolestarFlows.Read.RedirectUri));
            browser.CallbackCaptured += OnCallback;
            browser.BrowserUnavailable += OnUnavailable;
            browser.Cancelled += OnCancelled;
            browser.Show();
            return await completion.Task.WaitAsync(remaining);
        }
        catch (Exception)
        {
            // A browser failure is non-fatal: the caller keeps the paste fallback.
            return null;
        }
        finally
        {
            if (browser is not null)
            {
                browser.CallbackCaptured -= OnCallback;
                browser.BrowserUnavailable -= OnUnavailable;
                browser.Cancelled -= OnCancelled;
                if (!completion.Task.IsCompleted)
                {
                    try
                    {
                        browser.Close();
                    }
                    catch (Exception)
                    {
                        // The window may already have closed; nothing else to clean up.
                    }
                }
            }
        }
    }
}
