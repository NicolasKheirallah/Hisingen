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
    // Documented provider authorization endpoints. They are public sign-in URLs, not secrets;
    // the redirect URIs come from the provider flow catalog in Hisingen.Persistence. The Volvo
    // host is chosen per client in VolvoAuthorization, so it is not repeated here.
    private const string PolestarAuthorizeUrl =
        "https://polestarid.eu.polestar.com/as/authorization.oauth2";

    private async void OnRemoteAuthorizationRequested()
    {
        try
        {
            var result = await AuthorizeRemoteCommandsAsync();
            ShowCommandNotice(new CommandMessage(result.Message));
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-authorize", exception);
        }
    }

    /// <summary>
    /// Signs in the Polestar command client in the embedded browser, as the macOS app does. It is a
    /// second grant beside the ordinary sign-in and sends nothing to the car.
    /// </summary>
    private async Task<SettingsActionResult> AuthorizeRemoteCommandsAsync(bool forceLogin = false)
    {
        if (session?.SelectedScope() is { } volvoScope && volvoScope.Provider == ProviderRegistry.VolvoProviderName)
        {
            return await AuthorizeVolvoCommandsAsync(volvoScope, forceLogin);
        }

        if (remoteSignIn is not { } polestar
            || session?.SelectedScope() is not { } scope
            || scope.Provider != ProviderRegistry.PolestarProviderName)
        {
            return SettingsActionResult.Fail(Localized("RemoteAuthorizeNeedsPolestar",
                "Sign in and select a Polestar before authorizing remote commands."));
        }

        var failed = SettingsActionResult.Fail(Localized("RemoteAuthorizeFailed",
            "Remote commands were not authorized. Nothing was sent to the car."));
        if (remoteAuthorizationInProgress || signInBrowser is not null || polestar.HasPending)
        {
            return failed;
        }

        if (forceLogin && !WebView2Profile.Clear())
        {
            return SettingsActionResult.Fail(Localized(
                "SignInBrowserCleanupFailed",
                "The saved browser session could not be removed. Close any sign-in window and try again."));
        }

        remoteAuthorizationInProgress = true;
        SignInBrowserWindow? browser = null;
        var completion = new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var request = polestar.Begin(scope.AccountId, PolestarMode.Consumer, CredentialGrant.Write,
                PolestarFlows.Command.RedirectUri);
            var url = forceLogin ? new Uri(request.Url.AbsoluteUri + "&prompt=login") : request.Url;
            browser = new SignInBrowserWindow(url, new Uri(PolestarFlows.Command.RedirectUri));
            browser.CallbackCaptured += (_, callback) => completion.TrySetResult(callback);
            browser.BrowserUnavailable += (_, _) => completion.TrySetResult(null);
            browser.Cancelled += (_, _) => completion.TrySetResult(null);
            signInBrowser = browser;
            browser.Show();
            var address = await completion.Task.WaitAsync(InteractiveSignInHost.PendingLifetime);
            if (address is null || session?.SelectedScope() != scope)
            {
                return failed;
            }

            var outcome = await polestar.CompleteAsync(address);
            LogSignIn(outcome.Accepted ? "remote commands authorized" : "remote authorization refused");
            if (!outcome.Accepted)
            {
                return failed;
            }

            RemoteCommandsAuthorized?.Invoke();
            return SettingsActionResult.Ok(Localized("RemoteAuthorizeDone",
                "Remote commands are authorized for this account."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("remote-authorize", exception);
            return failed;
        }
        finally
        {
            remoteAuthorizationInProgress = false;
            polestar.Cancel();
            if (ReferenceEquals(signInBrowser, browser))
            {
                signInBrowser = null;
                if (browser is not null && !completion.Task.IsCompleted)
                {
                    browser.Close();
                }
            }
        }
    }

    private async Task<SettingsActionResult> AuthorizeVolvoCommandsAsync(TripHistoryScope scope, bool forceLogin)
    {
        var failed = SettingsActionResult.Fail(Localized("RemoteAuthorizeFailed",
            "Remote commands were not authorized. Nothing was sent to the car."));
        if (volvoSignIn is not { } host || RootPanel.XamlRoot is not { } root
            || remoteAuthorizationInProgress || host.HasPending || signInBrowser is not null)
        {
            return failed;
        }

        if (forceLogin && !WebView2Profile.Clear())
        {
            return SettingsActionResult.Fail(Localized(
                "SignInBrowserCleanupFailed",
                "The saved browser session could not be removed. Close any sign-in window and try again."));
        }

        remoteAuthorizationInProgress = true;
        using var timeout = new CancellationTokenSource(VolvoSignInHost.PendingLifetime);
        TaskCompletionSource<Uri?>? protocol = null;
        try
        {
            var url = await host.BeginCommandsAsync(scope.AccountId, scope.Vin, timeout.Token);
            if (url is null || session?.SelectedScope() != scope) return failed;
            if (forceLogin) url = new Uri(url.AbsoluteUri + "&prompt=login");
            protocol = new TaskCompletionSource<Uri?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            remoteProtocolCallback = protocol;
            var opened = await uriLauncher.Open(url);
            if (!opened && !protocol.Task.IsCompleted) return failed;

            var callback = new PasswordBox { Header = Localized("VolvoCommandCallback", "Paste the Volvo callback URL") };
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = Localized("VolvoCommandAuthorization", "Authorize Volvo remote commands"),
                Content = callback,
                PrimaryButtonText = Localized("Continue", "Continue"),
                CloseButtonText = Localized("Cancel", "Cancel")
            };
            DialogTheme.Apply(dialog);
            var dialogTask = dialog.ShowAsync().AsTask();
            var first = await Task.WhenAny(dialogTask, protocol.Task).WaitAsync(timeout.Token);
            Uri? address;
            if (first == protocol.Task)
            {
                dialog.Hide();
                address = await protocol.Task;
            }
            else
            {
                var choice = await dialogTask;
                var entered = callback.Password.Trim();
                callback.Password = string.Empty;
                address = choice == ContentDialogResult.Primary
                    && Uri.TryCreate(entered, UriKind.Absolute, out var pasted)
                        ? pasted
                        : null;
            }

            if (address is null || session?.SelectedScope() != scope) return failed;
            var outcome = await host.CompleteAsync(address, timeout.Token);
            if (!outcome.Accepted || session?.SelectedScope() != scope) return failed;

            RemoteCommandsAuthorized?.Invoke();
            return SettingsActionResult.Ok(Localized("RemoteAuthorizeDone",
                "Remote commands are authorized for this account."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("volvo-remote-authorize", exception);
            return failed;
        }
        finally
        {
            if (protocol is not null && ReferenceEquals(remoteProtocolCallback, protocol))
            {
                remoteProtocolCallback = null;
            }

            protocol?.TrySetCanceled();
            host.Cancel();
            remoteAuthorizationInProgress = false;
        }
    }

    private void OnSessionExpired()
    {
        try
        {
            // The event can arrive while the app is resident in the tray. Show the window
            // before the sign-in page so the reader actually sees the prompt.
            ShowExpanded();
            StartOnboarding();
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-expired", exception);
        }
    }
}
