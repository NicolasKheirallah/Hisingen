using Hisingen.App.Platform;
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

    /// <summary>The full callback URI, raised before the window closes. Never logged or stored.</summary>
    public event EventHandler<Uri>? CallbackCaptured;

    /// <summary>Non-fatal browser failure; the host can fall back to pasting the callback URL.</summary>
    public event EventHandler<string>? BrowserUnavailable;

    /// <summary>Each page the browser heads to, for the diagnostic log. Subscribers must not
    /// record the query or fragment.</summary>
    public event EventHandler<Uri>? Navigating;

    /// <summary>The reader cancelled, including closing the window from its title bar.</summary>
    public event EventHandler? Cancelled;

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
            if (!WebView2Profile.Prepare())
            {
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
        catch (Exception)
        {
            // No usable browser runtime: the host launches the system browser as a fallback.
            // A subscriber that fails must not turn this fire-and-forget load into an unobserved
            // task exception; FailBrowser still closes the window in its own finally block.
            FailBrowserSafely();
        }
    }

    /// <summary>A failing subscriber must not turn a browser fallback into an unhandled UI exception.</summary>
    private void FailBrowserSafely()
    {
        try
        {
            FailBrowser();
        }
        catch (Exception)
        {
            // The host has already been told the browser is unavailable.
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
        Matches(candidate, redirectUri) || KnownRedirects.Any(known => Matches(candidate, known));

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

        if (completed)
        {
            return;
        }

        completed = true;
        Cancelled?.Invoke(this, EventArgs.Empty);
    }

    private void Detach()
    {
        Browser.NavigationStarting -= OnNavigationStarting;
        Browser.NavigationCompleted -= OnNavigationCompleted;
        Browser.CoreWebView2Initialized -= OnCoreWebView2Initialized;
        AppearanceService.GlobalAppearanceChanged -= OnAppearanceChanged;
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
            var left = work is { } area ? area.X + (area.Width - width) / 2 : 0;
            var top = work is { } bounds ? bounds.Y + (bounds.Height - height) / 2 : 0;
            AppWindow.MoveAndResize(new RectInt32(left, top, width, height));
        }
        catch (Exception)
        {
            // Keep the system default placement; the window remains usable.
        }
    }

    /// <summary>Never prints the authorization URL, callback, state, code or any token.</summary>
    public override string ToString() =>
        "SignInBrowserWindow(url=redacted, redirect=redacted, callback=redacted)";

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint window);
}
