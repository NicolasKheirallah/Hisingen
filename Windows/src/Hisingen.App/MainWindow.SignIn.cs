using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    /// <summary>Set by the host: stores the Volvo registration entered on the sign-in page and
    /// rebuilds Volvo sign-in without a restart. Returns generic error text only, never values;
    /// the shell swaps the rebuilt host in through <see cref="SetVolvoSignIn"/>.</summary>
    internal Func<string, string, string, (bool Saved, string? Error)>? SaveVolvoCredentialsHandler;

    /// <summary>Swaps in the Volvo sign-in host the host rebuilt after a credentials save.</summary>
    internal void SetVolvoSignIn(VolvoSignInHost? host) => volvoSignIn = host;

    // Retry-collision guards. AbandonSignIn bumps the generation, which makes every handler the
    // previous embedded window captured stale; the superseded-state list classifies a callback
    // from an older flow (a retained system-browser tab, a paste of the prior attempt's URL) so
    // it drains instead of failing the fresh attempt. State values stay memory-only, never logged.
    private int signInGeneration;
    private Task? signInBrowserTeardown;
    private string currentSignInState = string.Empty;
    private readonly List<string> supersededSignInStates = [];

    private void OnSignInRequested(object? sender, WelcomePage.VehicleBrandChoice brand) =>
        OnSignInRequested(sender, brand, null);

    private void OnSignInRequested(object? sender, WelcomePage.VehicleBrandChoice brand, string? vin)
    {
        if (!onboardingActive || onboardingFlow is null)
        {
            return;
        }

        if (brand == WelcomePage.VehicleBrandChoice.None)
        {
            // Add account has no provider to open until a brand is chosen. Nothing is guessed.
            ShowOnboardingNotice(Localized("WelcomeChooseBrand", "Choose a car brand first."));
            return;
        }

        try
        {
            if (signInPage is null)
            {
                var page = new SignInPage(onboardingFlow, vin);
                page.ConnectRequested += OnConnectRequested;
                page.VolvoCredentialsSaveRequested += OnVolvoCredentialsSaveRequested;
                page.CallbackPasteRequested += OnCallbackPasteRequested;
                page.DisconnectRequested += OnDisconnectRequested;
                page.RetryRequested += OnOnboardingRetry;
                page.BackRequested += OnBackRequested;
                signInPage = page;
            }

            // The same availability Connect starts from: with no registration, the page offers
            // the credential fields instead of letting Connect refuse after the click.
            signInPage.SetVolvoCredentialsNeeded(volvoSignIn is null);

            HideOnboardingNotice();
            OnboardingHost.Content = signInPage;
            HideStaleShellNoticeForSignInSurface();
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-signin", exception);
        }
    }

    private async void OnConnectRequested(object? sender, SignInPage.SignInRequest request)
    {
        try
        {
            var account = string.IsNullOrWhiteSpace(request.AccountLabel)
                ? AccountSessions.DefaultAccountId : request.AccountLabel.Trim();
            pendingAccountId = account;
            AbandonSignIn();
            if (request.Variant == WelcomePage.SignInVariantChoice.DataPortal
                && request.Brand == WelcomePage.VehicleBrandChoice.None)
            {
                RefuseSignIn("OnboardingDeveloperUnsupported",
                    "Choose your car brand to continue.");
                return;
            }

            // The Developer Portal feed is Polestar-only. A Volvo developer account uses the
            // same interactive flow as a regular Volvo account below, because the client
            // registration is a developer-portal app either way and Begin takes no variant.
            if (request.Variant == WelcomePage.SignInVariantChoice.DataPortal
                && request.Brand == WelcomePage.VehicleBrandChoice.Polestar)
            {

                if (AccountSessions.NormalizePolestarVin(request.PolestarVin) is not { } portalVin)
                {
                    RefuseSignIn("SignInNeedPolestarVin", "Enter your Polestar's 17-character VIN.");
                    return;
                }

                if (ConnectDataPortalAsync is not { } connect)
                {
                    RefuseSignIn("OnboardingDeveloperUnavailable",
                        "Developer account sign-in is not available in this build.");
                    return;
                }

                var portal = await connect(account, portalVin);
                if (!portal.Ok)
                {
                    RefuseSignIn("OnboardingDeveloperRefused", portal.Message);
                    return;
                }

                pendingPolestarVin = portalVin;
                DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        HideOnboardingNotice();
                        signInPage?.ShowCallbackState(string.Empty, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                        onboardingFlow?.Complete();
                        pendingPolestarVin = null;
                        AccountSignedIn?.Invoke(ProviderRegistry.PolestarProviderName, account, portalVin);
                        OnOnboardingComplete(this, EventArgs.Empty);
                        ShowOnboardingNotice(portal.Message);
                    }
                    catch (Exception exception)
                    {
                        StartupLog.Write("signin-finish-portal", exception);
                    }
                });
                return;
            }

            if (request.Brand == WelcomePage.VehicleBrandChoice.Polestar)
            {
                // A typed VIN is the fallback. The regular flow signs in first and lists the
                // account's cars afterwards, so the reader is not asked for an identifier the
                // provider can discover itself.
                var vin = AccountSessions.NormalizePolestarVin(request.PolestarVin);

                if (interactiveSignIn is not { } polestar)
                {
                    RefuseSignIn("OnboardingPolestarUnavailable", "Polestar sign-in could not start.");
                    return;
                }

                pendingPolestarVin = vin;
                polestar.Begin(account, PolestarMode.Consumer, CredentialGrant.Read);
                var url = polestar.AuthorizationUrl!;
                TrackSignInState(StateOf(url));
                signInPage?.ShowCallbackState(
                    StateOf(url), polestar.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                    DateTimeOffset.UtcNow);
                LogSignIn("polestar sign-in started");
                // The embedded window intercepts the callback; without WebView2 it falls back to
                // the system browser and the paste field.
                TryOpenEmbeddedSignIn(url);
                return;
            }

            // Both Volvo account types reach this shared Begin; the variant changes only which
            // account the reader signs in with on Volvo's page, not the flow or the registration.
            if (volvoSignIn is not { } volvo)
            {
                RefuseSignIn("OnboardingVolvoUnavailable",
                    "Enter your Volvo developer credentials on this page, then try Connect again.");
                return;
            }

            var volvoUrl = volvo.Begin(account);
            TrackSignInState(StateOf(volvoUrl));
            signInPage?.ShowCallbackState(
                StateOf(volvoUrl), volvo.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                DateTimeOffset.UtcNow);
            LogSignIn("volvo sign-in started");
            // Volvo uses the embedded window like Polestar: it intercepts the navigation to the
            // hosted redirect page, so the callback completes without relying on the OS handing
            // hisingen:// to this process (unpackaged builds register no scheme at all).
            TryOpenEmbeddedSignIn(volvoUrl, isVolvo: true);
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-begin", exception);
            signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
        }
    }

    /// <summary>Stores the registration entered on the sign-in page through the host seam and,
    /// on success, hides the panel. The rebuilt host arrives through SetVolvoSignIn; Connect is
    /// left for the reader. Credential values are never logged here.</summary>
    private void OnVolvoCredentialsSaveRequested(object? sender, SignInPage.VolvoCredentialsRequest request)
    {
        try
        {
            if (SaveVolvoCredentialsHandler is not { } save)
            {
                signInPage?.ReportVolvoCredentialsError(Localized("SignInVolvoCredentialsUnavailable",
                    "Protected credential storage is not available in this build."));
                return;
            }

            var (saved, error) = save(request.ClientId, request.ClientSecret, request.ApiKey);
            if (saved)
            {
                signInPage?.ReportVolvoCredentialsSaved();
            }
            else
            {
                signInPage?.ReportVolvoCredentialsError(error ?? Localized(
                    "SignInVolvoCredentialsFailed",
                    "The credentials could not be saved. Nothing changed."));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("volvo-credentials-save", exception);
            signInPage?.ReportVolvoCredentialsError(Localized("SignInVolvoCredentialsFailed",
                "The credentials could not be saved. Nothing changed."));
        }
    }

    private void RefuseSignIn(string key, string fallback)
    {
        LogSignIn("refused: " + key);
        signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
        ShowOnboardingNotice(Localized(key, fallback));
    }

    private void LogSignIn(string message) => diagnostics?.Info("signin", message);

    /// <summary>The host and path of a sign-in page. Long segments are session identifiers and are
    /// dropped, as are the query and fragment.</summary>
    private static string PageOf(Uri address) =>
        address.Scheme + "://" + address.Host + string.Join('/',
            address.AbsolutePath.Split('/').Select(part => part.Length > 24 ? "..." : part));

    /// <summary>Opens the embedded sign-in window; a browser failure falls back to the system browser
    /// and the paste field. The callback is never logged or stored here.</summary>
    private async void TryOpenEmbeddedSignIn(Uri url, bool isVolvo = false)
    {
        try
        {
            await TryOpenEmbeddedSignInCoreAsync(url, false);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("try-open-embedded-sign-in", exception,
                () => signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable));
        }
    }

    private async Task TryOpenEmbeddedSignInCoreAsync(Uri url, bool isVolvo = false)
    {
        var generation = signInGeneration;
        SignInBrowserWindow? browser = null;
        try
        {
            // Logged before construction so a failure before the window exists is
            // distinguishable in the diagnostic log from a WebView2 load failure after it.
            LogSignIn(isVolvo ? "opening embedded volvo sign-in window" : "opening embedded sign-in window");
            // Serialize behind the previous window's teardown: its browser process holds the
            // profile files until it exits, and preparing against them races the pending erase
            // the close just queued (the rapid-retry profile-lock failure).
            if (signInBrowserTeardown is { } teardown)
            {
                signInBrowserTeardown = null;
                await teardown;
            }

            var previous = signInBrowser;
            if (previous is not null)
            {
                signInBrowser = null;
                await CloseSignInBrowserAsync(previous);
            }

            if (generation != signInGeneration)
            {
                LogSignIn("stale sign-in window ignored");
                return;
            }

            var redirect = isVolvo
                ? new Uri(VolvoHttpTransport.DefaultRedirectUri)
                : new Uri(PolestarFlows.Read.RedirectUri);
            browser = new SignInBrowserWindow(url, redirect);
            browser.Navigating += (_, address) => LogSignIn("page " + PageOf(address));
            browser.CallbackCaptured += (_, callback) =>
            {
                if (generation != signInGeneration
                    || !ReferenceEquals(signInBrowser, browser))
                {
                    LogSignIn("stale callback ignored");
                    return;
                }

                signInBrowser = null;
                LogSignIn("callback captured");
                AsyncFaults.FireAndForget("complete-sign-in", () => CompleteSignInAsync(callback, generation));
            };
            browser.BrowserUnavailable += async (_, _) =>
            {
                if (generation != signInGeneration
                    || !ReferenceEquals(signInBrowser, browser))
                {
                    LogSignIn("stale browser failure ignored");
                    return;
                }

                signInBrowser = null;
                LogSignIn("embedded browser unavailable");
                try
                {
                    if (!await uriLauncher.Open(url))
                    {
                        // Both browsers are now unavailable and the launcher gave no reason;
                        // record the refusal so this cannot read as a silent no-op.
                        LogSignIn("system browser fallback refused");
                        signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
                    }
                }
                catch (Exception exception)
                {
                    StartupLog.Write("signin-browser-fallback", exception);
                    signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
                }
            };
            browser.Cancelled += (_, _) =>
            {
                if (generation != signInGeneration
                    || !ReferenceEquals(signInBrowser, browser))
                {
                    return;
                }

                // Clear the field before abandoning so AbandonSignIn does not close this window
                // again: its CancelFlow/OnClosed path already owns that close, and the next
                // attempt's bounded prepare wait covers the profile erase that close queues.
                // AbandonSignIn still supersedes the pending state, bumps the generation and
                // cancels the provider hosts, exactly as a fresh Connect does.
                signInBrowser = null;
                AbandonSignIn();
                ReportSignInCancelled();
            };
            signInBrowser = browser;
            browser.Show();
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-browser", exception);
            if (browser is not null && ReferenceEquals(signInBrowser, browser))
            {
                signInBrowser = null;
            }
            try
            {
                if (!await uriLauncher.Open(url))
                {
                    LogSignIn("system browser fallback refused");
                    DispatcherQueue.TryEnqueue(() => signInPage?.ReportFailure(
                        WelcomePage.OnboardingFailure.ConnectionUnavailable));
                }
            }
            catch (Exception fallbackException)
            {
                StartupLog.Write("signin-browser-fallback", fallbackException);
                DispatcherQueue.TryEnqueue(() => signInPage?.ReportFailure(
                    WelcomePage.OnboardingFailure.ConnectionUnavailable));
            }
        }
    }

    internal async Task<bool> HandleProtocolActivationAsync(Uri callback)
    {
        if (remoteAuthorizationInProgress
            && remoteProtocolCallback is { } pending
            && volvoSignIn?.MatchesPendingCallback(callback) == true)
        {
            return pending.TrySetResult(callback);
        }

        return volvoSignIn is { HasPending: true } active && active.Handles(callback)
            ? await CompleteSignInAsync(callback)
            : false;
    }

    private async Task<bool> CompleteSignInAsync(Uri callback, int? generation = null)
    {
        // A completion already in flight when a newer attempt abandoned this generation must
        // not validate against the newer attempt's pending state.
        if (generation is { } expectedGeneration && expectedGeneration != signInGeneration)
        {
            LogSignIn("stale callback ignored");
            return true;
        }

        // A callback for a superseded flow (a retained system-browser tab completing its older
        // authorization URL, or a paste of the prior attempt's callback) drains here: its state
        // was cancelled when this attempt began, so the provider could never accept it, and the
        // live flow stays pending for its own callback. This changes only the reporting; the
        // provider's state validation for the live flow is untouched.
        if (IsSupersededSignInState(StateOf(callback), currentSignInState, supersededSignInStates))
        {
            LogSignIn("stale callback ignored");
            return true;
        }

        if (remoteAuthorizationInProgress && volvoSignIn?.Handles(callback) == true)
        {
            return false;
        }

        try
        {
            string provider;
            string account = pendingAccountId;
            string? vin = null;
            if (volvoSignIn is { } volvo && volvo.Handles(callback))
            {
                var result = await volvo.CompleteAsync(callback);
                if (result.RetryUrl is { } retry)
                {
                    LogSignIn("volvo asks for narrower scopes");
                    TrackSignInState(StateOf(retry));
                    signInPage?.ShowCallbackState(
                        StateOf(retry), volvo.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                        DateTimeOffset.UtcNow);
                    // Same embedded window as the first attempt, or the narrower request would
                    // strand its callback on the system-browser protocol path again.
                    TryOpenEmbeddedSignIn(retry, isVolvo: true);
                    return true;
                }

                if (!result.Accepted)
                {
                    FailSignIn(result.Reason);
                    return true;
                }

                provider = ProviderRegistry.VolvoProviderName;
                account = result.Account?.AccountId ?? account;
            }
            else if (interactiveSignIn is { } polestar)
            {
                var typedVin = pendingPolestarVin;
                var result = await polestar.CompleteAsync(callback);
                if (!result.Accepted)
                {
                    FailSignIn(result.Reason);
                    return true;
                }

                provider = ProviderRegistry.PolestarProviderName;
                vin = typedVin;
                if (vin is null)
                {
                    var garage = await ChoosePolestarCarAsync(polestar, account);
                    if (garage.Cancelled)
                    {
                        // Choosing no car is the reader cancelling, not a provider refusal:
                        // same clean SignIn presentation as closing the embedded window.
                        AbandonSignIn();
                        ReportSignInCancelled();
                        return true;
                    }

                    vin = garage.Vin;
                }
            }
            else
            {
                FailSignIn("no-sign-in-host");
                return false;
            }

            LogSignIn("accepted for " + provider);
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    HideOnboardingNotice();
                    signInPage?.ShowCallbackState(string.Empty, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                    onboardingFlow?.Complete();
                    pendingPolestarVin = null;
                    AccountSignedIn?.Invoke(provider, account, vin);
                    OnOnboardingComplete(this, EventArgs.Empty);
                }
                catch (Exception exception)
                {
                    StartupLog.Write("signin-finish", exception);
                }
            });
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-complete", exception);
            FailSignIn("error");
            return true;
        }
    }

    /// <summary>
    /// Lists the freshly signed-in account's cars and asks the reader which one to use when the
    /// account has more than one. Discovery is best effort: when it cannot answer, the account
    /// selection path picks the first visible car, and a typed VIN is still honoured above.
    /// </summary>
    private async Task<(string? Vin, bool Cancelled)> ChoosePolestarCarAsync(
        InteractiveSignInHost host, string account)
    {
        PolestarDiscovery discovery;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            discovery = await host.DiscoverCarsAsync(account, timeout.Token);
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-garage", exception);
            return (null, false);
        }

        var cars = discovery.Cars
            .Where(car => car.Vin.IsAvailable && !string.IsNullOrWhiteSpace(car.Vin.Value))
            .ToArray();
        if (cars.Length <= 1)
        {
            return (cars.FirstOrDefault().Vin.Value, false);
        }

        if (Content?.XamlRoot is not { } root)
        {
            return (null, false);
        }

        var choices = cars.Select(CarChoiceLabel).ToArray();
        var picker = new ComboBox
        {
            ItemsSource = choices,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 320
        };
        AutomationProperties.SetName(picker, Localized("SignInChooseCarLabel", "Car"));
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Localized("SignInChooseCarTitle", "Choose your car"),
            Content = picker,
            PrimaryButtonText = Localized("SignInChooseCarConfirm", "Use this car"),
            CloseButtonText = Localized("SignInChooseCarCancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        DialogTheme.Apply(dialog);
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? (cars[picker.SelectedIndex].Vin.Value, false)
                : (null, true);
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-garage-dialog", exception);
            return (null, false);
        }
    }

    private static string CarChoiceLabel(ConsumerCarTelemetry car)
    {
        var parts = new[]
        {
            car.ModelName.Value,
            car.ModelYear.Value,
            car.RegistrationNo.Value,
            car.Vin.Value
        }.Where(part => !string.IsNullOrWhiteSpace(part)).ToArray();
        return parts.Length == 0 ? "Polestar" : string.Join(" · ", parts);
    }

    /// <summary>Provider reasons name a refusal kind, never a code, state or token.</summary>
    private void FailSignIn(string? reason) => DispatcherQueue.TryEnqueue(() =>
    {
        LogSignIn("failed: " + (reason ?? "unknown"));
        signInPage?.ReportFailure(WelcomePage.OnboardingFailure.SignInFailed);
        ShowOnboardingNotice(Localized("OnboardingSignInRefused", "Sign-in did not finish.")
            + " (" + (reason ?? "unknown") + ")");
    });

    /// <summary>An explicit user cancel is not a failure: log the stage only and return the flow
    /// to a clean SignIn stage. MarkDisconnected clears only the requested/waiting state (and the
    /// callback countdown), so the brand, variant and account label the reader chose stay
    /// selected and Connect is enabled again; no failure banner, live-region announcement or
    /// Retry is presented. Genuine refusals keep <see cref="FailSignIn"/> above.</summary>
    private void ReportSignInCancelled() => DispatcherQueue.TryEnqueue(() =>
    {
        LogSignIn("sign-in cancelled");
        signInPage?.MarkDisconnected();
        HideOnboardingNotice();
    });

    private async void OnCallbackPasteRequested(object? sender, string callback)
    {
        try
        {
            await OnCallbackPasteRequestedCoreAsync(sender, callback);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-callback-paste-requested", exception,
                () => signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable));
        }
    }

    private async Task OnCallbackPasteRequestedCoreAsync(object? sender, string callback)
    {
        if (!Uri.TryCreate(callback.Trim(), UriKind.Absolute, out var uri))
        {
            FailSignIn("not-an-address");
            return;
        }

        _ = await CompleteSignInAsync(uri);
    }

    /// <summary>Reads only the state query value for display; nothing is logged or persisted.</summary>
    private static string StateOf(Uri url)
    {
        var value = url.Query.TrimStart('?').Split('&')
            .FirstOrDefault(part => part.StartsWith("state=", StringComparison.Ordinal));
        return value is null ? string.Empty : Uri.UnescapeDataString(value["state=".Length..]);
    }

    private void OnDisconnectRequested(object? sender, EventArgs args)
    {
        AbandonSignIn();
        HideOnboardingNotice();
    }

    /// <summary>Drops any started flow, so the next attempt gets a fresh request. The generation
    /// bump invalidates the previous window's handlers before its teardown even starts, and the
    /// current state becomes superseded so a late callback for it drains as stale.</summary>
    private void AbandonSignIn()
    {
        signInGeneration++;
        SupersedeCurrentSignInState();
        pendingPolestarVin = null;
        interactiveSignIn?.Cancel();
        remoteSignIn?.Cancel();
        volvoSignIn?.Cancel();
        var browser = signInBrowser;
        signInBrowser = null;
        if (browser is not null)
        {
            // Stored, not awaited here (callers stay synchronous): the next embedded window
            // awaits this teardown before preparing its profile.
            signInBrowserTeardown = CloseSignInBrowserAsync(browser);
        }
    }

    /// <summary>Closes a sign-in window and waits bounded for its close to land. The window's own
    /// profile erase runs inside that close; the browser process it releases can outlive it,
    /// which the next prepare's bounded wait covers. Never throws.</summary>
    private async Task CloseSignInBrowserAsync(SignInBrowserWindow browser)
    {
        try
        {
            browser.Close();
        }
        catch (Exception)
        {
            // Already closed; its WhenClosed completion is already set in that case.
        }

        try
        {
            await browser.WhenClosed.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException)
        {
            LogSignIn("previous sign-in window still closing");
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-browser-close", exception);
        }
    }

    /// <summary>Records the live attempt's state, superseding the one it replaces.</summary>
    private void TrackSignInState(string state)
    {
        if (state.Length == 0)
        {
            return;
        }

        SupersedeCurrentSignInState();
        currentSignInState = state;
        supersededSignInStates.Remove(state);
    }

    private void SupersedeCurrentSignInState()
    {
        if (currentSignInState.Length == 0)
        {
            return;
        }

        if (!supersededSignInStates.Contains(currentSignInState))
        {
            supersededSignInStates.Add(currentSignInState);
        }

        while (supersededSignInStates.Count > 8)
        {
            supersededSignInStates.RemoveAt(0);
        }

        currentSignInState = string.Empty;
    }

    /// <summary>True when a callback's state belongs to a superseded flow rather than the live
    /// one. A superseded state can never be accepted by the provider (its flow was cancelled
    /// when the superseding attempt began), so classifying it here changes only the reporting,
    /// never the validation. Pure seam for the retry-collision tests.</summary>
    internal static bool IsSupersededSignInState(
        string callbackState, string currentState, IReadOnlyList<string> supersededStates) =>
        callbackState.Length > 0
        && !string.Equals(callbackState, currentState, StringComparison.Ordinal)
        && supersededStates.Contains(callbackState, StringComparer.Ordinal);
}
