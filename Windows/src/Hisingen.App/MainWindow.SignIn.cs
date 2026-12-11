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
                page.CallbackPasteRequested += OnCallbackPasteRequested;
                page.DisconnectRequested += OnDisconnectRequested;
                page.RetryRequested += OnOnboardingRetry;
                page.BackRequested += OnBackRequested;
                signInPage = page;
            }

            HideOnboardingNotice();
            OnboardingHost.Content = signInPage;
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
            if (request.Variant == WelcomePage.SignInVariantChoice.DataPortal)
            {
                if (request.Brand != WelcomePage.VehicleBrandChoice.Polestar)
                {
                    RefuseSignIn("OnboardingDeveloperUnsupported",
                        "The Developer Portal feed is available for Polestar only.");
                    return;
                }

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
                signInPage?.ShowCallbackState(
                    StateOf(url), polestar.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                    DateTimeOffset.UtcNow);
                LogSignIn("polestar sign-in started");
                // The embedded window intercepts the callback; without WebView2 it falls back to
                // the system browser and the paste field.
                TryOpenEmbeddedSignIn(url);
                return;
            }

            if (volvoSignIn is not { } volvo)
            {
                RefuseSignIn("OnboardingVolvoUnavailable",
                    "Volvo sign-in needs VOLVO_CLIENT_ID, VOLVO_CLIENT_SECRET and VOLVO_VCC_API_KEY.");
                return;
            }

            var volvoUrl = volvo.Begin(account);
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
            // Logged before construction so a failure before the window exists is
            // distinguishable in the diagnostic log from a WebView2 load failure after it.
            LogSignIn(isVolvo ? "opening embedded volvo sign-in window" : "opening embedded sign-in window");
            var redirect = isVolvo
                ? new Uri(VolvoHttpTransport.DefaultRedirectUri)
                : new Uri(PolestarFlows.Read.RedirectUri);
            var browser = new SignInBrowserWindow(url, redirect);
            browser.Navigating += (_, address) => LogSignIn("page " + PageOf(address));
            browser.CallbackCaptured += (_, callback) =>
            {
                signInBrowser = null;
                LogSignIn("callback captured");
                _ = CompleteSignInAsync(callback);
            };
            browser.BrowserUnavailable += async (_, _) =>
            {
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
                if (!ReferenceEquals(signInBrowser, browser))
                {
                    return;
                }

                signInBrowser = null;
                if (isVolvo)
                {
                    volvoSignIn?.Cancel();
                }
                else
                {
                    interactiveSignIn?.Cancel();
                }

                LogSignIn("sign-in window closed before a callback");
                signInPage?.ReportFailure(WelcomePage.OnboardingFailure.SignInFailed);
                ShowOnboardingNotice(Localized("OnboardingWindowClosed",
                    "The sign-in window closed before sign-in finished."));
            };
            signInBrowser = browser;
            browser.Show();
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-browser", exception);
            signInBrowser = null;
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

    private async Task<bool> CompleteSignInAsync(Uri callback)
    {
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
                        FailSignIn("garage-cancelled");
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

    private async void OnCallbackPasteRequested(object? sender, string callback)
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

    /// <summary>Drops any started flow, so the next attempt gets a fresh request.</summary>
    private void AbandonSignIn()
    {
        pendingPolestarVin = null;
        interactiveSignIn?.Cancel();
        remoteSignIn?.Cancel();
        volvoSignIn?.Cancel();
        var browser = signInBrowser;
        signInBrowser = null;
        browser?.Close();
    }
}
