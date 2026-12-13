using Hisingen.App.Platform;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Providers;
using Microsoft.Web.WebView2.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App.Views;

/// <summary>
/// Native WinUI sign-in surface for the interactive Polestar flow. It hosts the WebView2 control
/// from Microsoft.WinUI.dll and cancels a navigation to the registered redirect before the
/// callback page can load, handing the full callback URI to the host. The callback is never
/// rendered, retained in a field or written to a diagnostic; a browser-runtime failure is
/// non-fatal and lets the host keep the paste fallback.
/// </summary>
public sealed partial class SignInBrowserWindow : Window
{
    private const int WidthDip = 900;
    private const int HeightDip = 700;

    private const string UnavailableMessage =
        "In-app sign-in is unavailable. Sign in in your browser, then paste the callback URL on the sign-in page.";

    // The two redirects registered for the Polestar web client. The host supplies the redirect
    // for this flow; the known pair is accepted as well so a provider-side switch cannot strand
    // a completed login in a page Hisingen does not control.
    private static readonly Uri[] KnownRedirects =
    [
        new Uri("https://www.polestar.com/sign-in-callback", UriKind.Absolute),
        new Uri("polestar-explore://explore.polestar.com", UriKind.Absolute)
    ];

    private readonly Uri authorizationUrl;
    private readonly Uri redirectUri;
    private bool completed;
    private bool resumedAuthorization;
    private bool loadStarted;
    private bool browserClosed;
    private readonly CancellationTokenSource loadCancellation = new();
    private readonly TaskCompletionSource closedCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The full callback URI, raised before the window closes. Never logged or stored.</summary>
    public event EventHandler<Uri>? CallbackCaptured;

    /// <summary>Non-fatal browser failure; the host can fall back to pasting the callback URL.</summary>
    public event EventHandler<string>? BrowserUnavailable;

    /// <summary>Each page the browser heads to, for the diagnostic log. Subscribers must not
    /// record the query or fragment.</summary>
    public event EventHandler<Uri>? Navigating;

    /// <summary>The reader cancelled, including closing the window from its title bar.</summary>
    public event EventHandler? Cancelled;

    /// <summary>Completes when the window has closed and its profile erase was attempted, so a
    /// host opening the next sign-in window can serialize behind this window's teardown instead
    /// of racing its still-exiting browser process.</summary>
    internal Task WhenClosed => closedCompletion.Task;

    public SignInBrowserWindow(Uri authorizationUrl, Uri redirectUri)
    {
        ArgumentNullException.ThrowIfNull(authorizationUrl);
        ArgumentNullException.ThrowIfNull(redirectUri);
        if (!authorizationUrl.IsAbsoluteUri || !redirectUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Sign-in URLs must be absolute.", nameof(authorizationUrl));
        }

        this.authorizationUrl = authorizationUrl;
        this.redirectUri = redirectUri;

        InitializeComponent();
        Closed += OnClosed;
        Browser.CoreWebView2Initialized += OnCoreWebView2Initialized;
        AppearanceService.GlobalAppearanceChanged += OnAppearanceChanged;
        ApplyTheme();

        if (Content is UIElement root)
        {
            var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
            escape.Invoked += (_, args) =>
            {
                args.Handled = true;
                CancelFlow();
            };
            root.KeyboardAccelerators.Add(escape);
        }

        // Typed events are compile-checked. A projection change breaks the build instead of
        // silently disabling the guard that keeps the callback out of the browser page.
        Browser.NavigationStarting += OnNavigationStarting;
        Browser.NavigationCompleted += OnNavigationCompleted;
    }

    /// <summary>Sizes and centres the window, then loads the authorization URL supplied by the host.</summary>
    public void Show()
    {
        ApplyInitialSize();
        base.Activate();
        // Deferred from construction so the host can subscribe first and the profile can be
        // initialized before a URL is committed.
        if (completed || loadStarted)
        {
            return;
        }

        loadStarted = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            // Bounded wait first: the previous sign-in window's browser process can hold the
            // profile for a few seconds after its window closed, and preparing against it at
            // once made a retry that arrived that fast fall back to the system browser.
            if (!await WebView2Profile.PrepareAsync(loadCancellation.Token))
            {
                if (completed)
                {
                    return;
                }

                // A pending profile erase could not finish even after the wait (its files are
                // still locked, for example by a WebView2 process orphaned from a killed
                // earlier run). Log it: silently falling back made a locked profile
                // indistinguishable from a missing browser runtime when sign-in never opened
                // a window.
                ReportBrowserPrepareFailure();
                FailBrowserSafely();
                return;
            }

            var profile = WebView2Profile.Path;
            System.IO.Directory.CreateDirectory(profile);
            // The WinUI projection exposes the folder overload as CreateWithOptionsAsync.
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, profile, null);
            await Browser.EnsureCoreWebView2Async(environment);
            if (completed)
            {
                return;
            }

            Browser.Source = authorizationUrl;
        }
        catch (OperationCanceledException) when (loadCancellation.IsCancellationRequested)
        {
            // The reader closed the window while the profile prepare waited; OnClosed has
            // already run its profile erase, so there is no failure to report.
            return;
        }
        catch (Exception exception)
        {
            // No usable browser runtime: the host launches the system browser as a fallback.
            // The failure is logged before the fallback so a sign-in that opens no browser
            // still leaves the exact WebView2 error (runtime missing, profile locked, ...)
            // in the diagnostic log instead of vanishing into this catch block.
            // A subscriber that fails must not turn this fire-and-forget load into an unobserved
            // task exception; FailBrowser still closes the window in its own finally block.
            ReportBrowserLoadFailure(exception);
            FailBrowserSafely();
        }
    }

    /// <summary>Records that the embedded browser profile could not be prepared. Never logs a URL.</summary>
    internal static void ReportBrowserPrepareFailure() =>
        StartupLog.Write("signin-webview2-prepare", new InvalidOperationException(
            "The WebView2 sign-in profile could not be prepared; a pending erase is still locked."));

    /// <summary>Records a WebView2 environment/load failure. The exception carries no URL or token.</summary>
    internal static void ReportBrowserLoadFailure(Exception exception) =>
        StartupLog.Write("signin-webview2-load", exception);

    /// <summary>Records a WebView2 initialization failure reported by the control itself.</summary>
    internal static void ReportBrowserInitFailure(Exception exception) =>
        StartupLog.Write("signin-webview2-init", exception);

    /// <summary>A failing subscriber must not turn a browser fallback into an unhandled UI exception.</summary>
    private void FailBrowserSafely()
    {
        try
        {
            FailBrowser();
        }
        catch (Exception exception)
        {
            // The host has already been told the browser is unavailable, but the subscriber
            // failure still belongs in the diagnostic log rather than being swallowed.
            StartupLog.Write("signin-webview2-fallback", exception);
        }
    }

    private void CancelClick(object sender, RoutedEventArgs e) => CancelFlow();

    private void OnNavigationStarting(WebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (completed)
        {
            return;
        }

        var target = Uri.TryCreate(args.Uri, UriKind.Absolute, out var parsed) ? parsed : null;
        if (target is not null)
        {
            Navigating?.Invoke(this, target);
        }

        if (target is null || !IsCallback(target))
        {
            return;
        }

        // Cancel first: the callback page must never be committed to the web view.
        args.Cancel = true;
        Capture(target);
    }

    /// <summary>
    /// Polestar sometimes finishes a separate website login and lands on its own site instead of
    /// returning to the app. The session now exists, so the original request is sent once more.
    /// </summary>
    private void OnNavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (completed || resumedAuthorization || Browser.Source is not { } current
            || !current.Host.Equals("www.polestar.com", StringComparison.OrdinalIgnoreCase)
            || IsCallback(current))
        {
            return;
        }

        resumedAuthorization = true;
        Browser.Source = authorizationUrl;
    }

    private bool IsCallback(Uri candidate) =>
        Matches(candidate, redirectUri) || KnownRedirects.Any(known => Matches(candidate, known))
        || IsVolvoAppCallback(candidate);

    /// <summary>The Volvo hosted page forwards to the app scheme from its script. If that
    /// navigation ever starts inside this window, capture it here too — the host rewrites it to
    /// the registered hosted redirect before the token exchange. Only a Volvo window (the hosted
    /// redirect is this window's redirect) may claim it.</summary>
    private bool IsVolvoAppCallback(Uri candidate) =>
        string.Equals(redirectUri.AbsoluteUri, VolvoHttpTransport.DefaultRedirectUri, StringComparison.Ordinal)
        && Matches(candidate, VolvoSignInHost.AppCallback);

    private static bool Matches(Uri candidate, Uri expected)
    {
        if (!candidate.IsAbsoluteUri || !expected.IsAbsoluteUri)
        {
            return false;
        }

        // Query and fragment carry the one-time code and state; the target is the scheme,
        // authority and path. Trailing slashes are equivalent for the two registered paths.
        return candidate.Scheme.Equals(expected.Scheme, StringComparison.OrdinalIgnoreCase)
            && candidate.Host.Equals(expected.Host, StringComparison.OrdinalIgnoreCase)
            && candidate.Port == expected.Port
            && candidate.AbsolutePath.TrimEnd('/')
                .Equals(expected.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal);
    }

    /// <summary>WebView2 can be absent on an unpackaged install; that is a fallback, not a crash.</summary>
    private void OnCoreWebView2Initialized(WebView2 sender, CoreWebView2InitializedEventArgs args)
    {
        if (args.Exception is not null)
        {
            ReportBrowserInitFailure(args.Exception);
            FailBrowserSafely();
        }
    }

    private void Capture(Uri callback)
    {
        if (completed)
        {
            return;
        }

        completed = true;
        Detach();
        try
        {
            CallbackCaptured?.Invoke(this, callback);
        }
        finally
        {
            Close();
        }
    }

    private void CancelFlow()
    {
        if (completed)
        {
            return;
        }

        completed = true;
        try
        {
            Cancelled?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            Close();
        }
    }

    private void FailBrowser()
    {
        if (completed)
        {
            return;
        }

        completed = true;
        Detach();
        // The host owns the single system-browser launch when it receives BrowserUnavailable.
        try
        {
            BrowserUnavailable?.Invoke(this, UnavailableMessage);
        }
        finally
        {
            Close();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        loadCancellation.Cancel();
        Detach();
        // A closed sign-in window must not leave provider cookies for a later sign-in to reuse.
        try
        {
            WebView2Profile.Clear();
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-profile-close", exception);
        }

        try
        {
            if (!completed)
            {
                completed = true;
                Cancelled?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            closedCompletion.TrySetResult();
        }
    }

    private void Detach()
    {
        Browser.NavigationStarting -= OnNavigationStarting;
        Browser.NavigationCompleted -= OnNavigationCompleted;
        Browser.CoreWebView2Initialized -= OnCoreWebView2Initialized;
        AppearanceService.GlobalAppearanceChanged -= OnAppearanceChanged;
        CloseBrowser();
    }

    /// <summary>Releases the browser process deterministically instead of leaving it to the GC.
    /// Runs once: Capture/FailBrowser detach before closing the window, and OnClosed detaches
    /// again when the window close lands, so the guard keeps the second pass a no-op.</summary>
    private void CloseBrowser()
    {
        if (browserClosed)
        {
            return;
        }

        browserClosed = true;
        try
        {
            Browser.Close();
        }
        catch (Exception)
        {
            // The runtime may never have initialized (or is already gone); nothing holds it now.
        }
    }

    private void ApplyTheme()
    {
        try
        {
            var appearance = AppearanceService.Published;
            Root.RequestedTheme = appearance.HighContrast
                ? ElementTheme.Default
                : appearance.Dark ? ElementTheme.Dark : ElementTheme.Light;
        }
        catch (Exception)
        {
            // Theme resources have their own light/dark fallbacks.
        }
    }

    private void OnAppearanceChanged(object? sender, AppearanceSnapshot snapshot)
    {
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (queue is not null && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(ApplyTheme);
            return;
        }

        ApplyTheme();
    }

    /// <summary>
    /// The placement for a sign-in window of the desired size inside a monitor work area:
    /// centred, but never larger than the work area and never starting outside it. At high
    /// scaling the desired size can exceed a small work area, which previously centred the
    /// window partly off-screen (negative or overflowed origin) where it looked like it
    /// never opened. A non-positive work area keeps the system default origin and size.
    /// </summary>
    internal static (int Left, int Top, int Width, int Height) PlaceInWorkArea(
        int workX, int workY, int workWidth, int workHeight, int desiredWidth, int desiredHeight)
    {
        if (workWidth <= 0 || workHeight <= 0)
        {
            return (0, 0, desiredWidth, desiredHeight);
        }

        var width = Math.Min(desiredWidth, workWidth);
        var height = Math.Min(desiredHeight, workHeight);
        var left = Math.Clamp(workX + (workWidth - width) / 2, workX, workX + workWidth - width);
        var top = Math.Clamp(workY + (workHeight - height) / 2, workY, workY + workHeight - height);
        return (left, top, width, height);
    }

    /// <summary>Places the window at a modest DIP size, centred on the current monitor.</summary>
    private void ApplyInitialSize()
    {
        try
        {
            var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
            if (dpi <= 0)
            {
                dpi = 96;
            }

            var scale = dpi / 96d;
            var width = (int)Math.Round(WidthDip * scale);
            var height = (int)Math.Round(HeightDip * scale);
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary)?.WorkArea;
            var (left, top, placedWidth, placedHeight) = work is { } area
                ? PlaceInWorkArea(area.X, area.Y, area.Width, area.Height, width, height)
                : (0, 0, width, height);
            AppWindow.MoveAndResize(new RectInt32(left, top, placedWidth, placedHeight));
        }
        catch (Exception exception)
        {
            // Keep the system default placement; the window remains usable. The failure is
            // logged so "the window opened off-screen" cannot hide behind a silent catch.
            StartupLog.Write("signin-window-size", exception);
        }
    }

    /// <summary>Never prints the authorization URL, callback, state, code or any token.</summary>
    public override string ToString() =>
        "SignInBrowserWindow(url=redacted, redirect=redacted, callback=redacted)";

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint window);
}
