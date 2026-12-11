using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    private Task<SettingsActionResult> HandleSettingsAccount(AccountActionArgs args)
    {
        if (accounts is null || providers is null || session is null)
        {
            return Task.FromResult(SettingsActionResult.Fail("Account services are unavailable."));
        }

        try
        {
            if (args.Action == SettingsAccountAction.SignOut && args.Scope == SettingsSignOutScope.Vehicle)
            {
                return SignOutVehicleAsync(args);
            }

            if (args.Action == SettingsAccountAction.SignOut && args.Scope == SettingsSignOutScope.Account)
            {
                var vehicles = providers.Fleet.For(args.Provider, args.AccountId);
                foreach (var vehicle in vehicles)
                {
                    commands?.SetCapabilities(vehicle.Scope, Array.Empty<string>());
                }

                accounts.SignOut(args.Provider, args.AccountId);
                SyncRemoteCommandConsent();
                automation = null;
                automationScope = null;
                polestarCommandCapabilities = null;
                accountPresent = accounts.Accounts.Count > 0;
                window?.UpdateSettingsAccounts(accounts.Accounts, providers.Fleet.Vehicles);
                OnRefreshRequested();
                if (args.EraseLocalHistory && TryGetPreference(SettingsPreferences.EraseOnSignOut, false))
                {
                    return EraseHistoryAfterSignOutAsync(args, vehicles.Select(vehicle => vehicle.Scope).ToArray());
                }
                return Task.FromResult(SettingsActionResult.Ok("Signed out."));
            }

            if (args.Action == SettingsAccountAction.EditCredentials)
            {
                return Task.FromResult(SaveProviderCredentials(args));
            }

            if (args.Action == SettingsAccountAction.TestConnection)
            {
                return TestAccountConnectionAsync(args);
            }

            if (args.Action == SettingsAccountAction.SetActive)
            {
                var car = providers.Fleet.For(args.Provider, args.AccountId)
                    .FirstOrDefault(vehicle => providers.Fleet.IsVisible(vehicle.Scope));
                if (car.Scope is null)
                {
                    return Task.FromResult(SettingsActionResult.Fail("This account has no available vehicle."));
                }

                session.Select(car.Scope.Provider, car.Scope.AccountId, car.Scope.Vin);
                SyncRemoteCommandConsent();
                OnRefreshRequested();
                return Task.FromResult(SettingsActionResult.Ok("Account selected."));
            }

            return Task.FromResult(SettingsActionResult.Fail("This account action is not available yet."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-account", exception);
            return Task.FromResult(SettingsActionResult.Fail("The account action could not be completed."));
        }
    }

    /// <summary>Stores a provider's client registration in protected storage. A Volvo set applies
    /// immediately through the sign-in-page rebuild; other providers apply at the next launch
    /// because their live transports are built before the window exists.</summary>
    private SettingsActionResult SaveProviderCredentials(AccountActionArgs args)
    {
        if (credentials is null)
        {
            return SettingsActionResult.Fail(Localized(
                "Settings.Account.CredentialsUnavailable",
                "Protected credential storage is not available in this build."));
        }

        try
        {
            ProviderClientCredentialsStore.Write(
                credentials, args.Provider, args.ClientId, args.ClientSecret, args.ApiKey);
            if (string.Equals(args.Provider, ProviderRegistry.VolvoProviderName,
                    StringComparison.OrdinalIgnoreCase)
                && RebuildVolvoRegistration())
            {
                return SettingsActionResult.Ok(Localized(
                    "Settings.Account.CredentialsSavedLive", "Credentials saved."));
            }

            return SettingsActionResult.Ok(Localized(
                "Settings.Account.CredentialsSaved",
                "Credentials saved. Restart Hisingen to apply them."));
        }
        catch (ArgumentException)
        {
            return SettingsActionResult.Fail(Localized(
                "Settings.Account.CredentialsIncomplete",
                "Enter the client id and secret. Volvo also needs its API key."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-account-credentials", exception);
            return SettingsActionResult.Fail(Localized(
                "Settings.Account.CredentialsFailed",
                "The credentials could not be saved. Nothing changed."));
        }
    }

    /// <summary>Asks the provider for the account's car list without selecting or remembering one.</summary>
    private async Task<SettingsActionResult> TestAccountConnectionAsync(AccountActionArgs args)
    {
        if (accounts is null)
        {
            return SettingsActionResult.Fail(Localized(
                "Settings.Account.TestUnavailable", "Account testing is not available in this build."));
        }

        try
        {
            var result = await accounts.TestAsync(args.Provider, args.AccountId);
            return result switch
            {
                AccountConnection.Connected => SettingsActionResult.Ok(Localized(
                    "Settings.Account.TestConnected", "Connection checked: the account answered and lists at least one car.")),
                AccountConnection.NoVehicles => SettingsActionResult.Fail(Localized(
                    "Settings.Account.TestNoVehicles", "The account answered but lists no car.")),
                AccountConnection.SignInRequired => SettingsActionResult.Fail(Localized(
                    "Settings.Account.TestSignInRequired", "The saved sign-in is no longer valid. Re-sign in and try again.")),
                _ => SettingsActionResult.Fail(Localized(
                    "Settings.Account.TestUnavailableNow", "The provider could not be reached. The saved sign-in was kept."))
            };
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-account-test", exception);
            return SettingsActionResult.Fail(Localized(
                "Settings.Account.TestFailed", "The connection test could not be completed."));
        }
    }

    /// <summary>Removes one vehicle from the garage while the account keeps its grants and other cars.</summary>
    private Task<SettingsActionResult> SignOutVehicleAsync(AccountActionArgs args)
    {
        if (preferences is null || providers is null || string.IsNullOrWhiteSpace(args.Vin))
        {
            return Task.FromResult(SettingsActionResult.Fail(Localized(
                "Settings.Account.VehicleSignOutUnavailable", "The vehicle could not be removed.")));
        }

        try
        {
            VehiclePreferenceStore.SetDetached(preferences, args.Vin, true);
            ApplyGarageVisibility();
            if (args.EraseLocalHistory && TryGetPreference(SettingsPreferences.EraseOnSignOut, false))
            {
                return EraseVehicleAfterSignOutAsync(args);
            }

            return Task.FromResult(SettingsActionResult.Ok(Localized(
                "Settings.Account.VehicleSignedOut",
                "This vehicle was removed. The account stays signed in for your other vehicles.")));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-account-vehicle-signout", exception);
            return Task.FromResult(SettingsActionResult.Fail(Localized(
                "Settings.Account.VehicleSignOutFailed", "The vehicle could not be removed.")));
        }
    }

    private async Task<SettingsActionResult> EraseVehicleAfterSignOutAsync(AccountActionArgs args)
    {
        var erased = await HandleSettingsDataWipe(new DataWipeArgs
        {
            Scope = SettingsDataWipeScope.Vehicle,
            Provider = args.Provider,
            AccountId = args.AccountId,
            Vin = args.Vin
        });
        return erased.Succeeded
            ? SettingsActionResult.Ok(Localized(
                "Settings.Account.VehicleSignedOutErased",
                "This vehicle was removed and its saved history was erased."))
            : SettingsActionResult.Fail(Localized(
                "Settings.Account.VehicleSignedOutEraseFailed",
                "This vehicle was removed, but some saved history could not be erased. Retry from SQLite storage."));
    }

    /// <summary>What the host can prove about an account without moving a token into the panel.</summary>
    internal AccountHealthSummary ReadSettingsAccountHealth(string provider, string accountId)
    {
        if (accounts is null || credentials is null)
        {
            return new AccountHealthSummary(
                SettingsAccountHealthState.Unavailable,
                Localized("Settings.Account.HealthUnavailableTitle", "Account status unavailable"),
                Localized("Settings.Account.HealthUnavailableDetail",
                    "The host did not report a state for this account."));
        }

        var read = credentials.Read(new CredentialScope(provider, accountId, CredentialGrant.Read));
        var write = credentials.Read(new CredentialScope(provider, accountId, CredentialGrant.Write));
        if (read is null && write is null)
        {
            return new AccountHealthSummary(
                SettingsAccountHealthState.SignInRequired,
                Localized("Settings.Account.HealthSignInTitle", "Sign-in required"),
                Localized("Settings.Account.HealthSignInDetail",
                    "The saved sign-in is no longer valid. Re-sign in to continue."));
        }

        if (providers is null || !providers.IsRegistered(provider))
        {
            return new AccountHealthSummary(
                SettingsAccountHealthState.Unavailable,
                Localized("Settings.Account.HealthProviderUnavailableTitle", "Provider unavailable"),
                Localized("Settings.Account.HealthProviderUnavailableDetail",
                    "This provider is not available in this build."));
        }

        return write is null
            ? new AccountHealthSummary(
                SettingsAccountHealthState.ReadOnly,
                Localized("Settings.Account.HealthReadOnlyTitle", "Connected · read only"),
                Localized("Settings.Account.HealthReadOnlyDetail",
                    "Readings are available. Authorize remote commands to send controls."))
            : new AccountHealthSummary(
                SettingsAccountHealthState.Connected,
                Localized("Settings.Account.HealthConnectedTitle", "Connected"),
                Localized("Settings.Account.HealthConnectedDetail",
                    "Readings and remote commands are authorized for this account."));
    }

    /// <summary>True only for a fresh sign-in this launch, when the one-time pass has not been recorded and
    /// no restored account already carried the reader through it. Never true for an upgrade launch.</summary>
    public bool SetupPassNeeded =>
        accountPresent && !restoredAccountAtStartup && !setupPassRequested
        && !TryGetPreference(SetupPassCompleteKey, false);

    /// <summary>Asks the host to show the post-sign-in pass. Safe to call more than once.</summary>
    public void RequestSetupPass()
    {
        if (!SetupPassNeeded)
        {
            return;
        }

        setupPassRequested = true;
        var launch = new SetupPassLaunch(
            providers?.Fleet.Selected?.Provider ?? string.Empty,
            providers?.Fleet.Selected?.Label ?? string.Empty);
        Enqueue(() => SetupPassRequested?.Invoke(launch));
    }

    /// <summary>
    /// Applies the same feature sets as the macOS pass. Remote controls are never stored in the
    /// data-feature list: the projection adds them from the separate consent switch.
    /// </summary>
    private void ApplySetupPreset(string preset, bool remoteConsent)
    {
        if (preferences is null)
        {
            return;
        }

        preferences.Set(PreferenceKeys.EnabledDataFeatures,
            SetupPresets.FeatureIds(
                preset,
                preferences.Get(PreferenceKeys.EnabledDataFeatures),
                remoteConsent));
    }

    /// <summary>
    /// Records a completed pass. Only an explicit remote grant writes consent; the two safe
    /// presets never grant or revoke it, and the recorded preset is non-transferable.
    /// </summary>
    public void CompleteSetupPass(string preset, bool remoteConsent)
    {
        if (preferences is null)
        {
            return;
        }

        try
        {
            preferences.Set(SetupPassCompleteKey, true);
            var existing = preferences.Get(PreferenceKeys.OnboardingPreset);
            if (preset is "recommended" or "safe" or "remote")
            {
                ApplySetupPreset(preset, remoteConsent);
                if (existing is "none" or "")
                {
                    preferences.Set(PreferenceKeys.OnboardingPreset, preset);
                }
            }

            if (remoteConsent)
            {
                preferences.Set(PreferenceKeys.RemoteControlsConsent, true);
            }

            setupPassRequested = false;
            Enqueue(PresentSettingsChange);
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-pass", exception);
        }
    }

    /// <summary>Forwards the pass's authorization request without granting anything here.</summary>
    public void RequestRemoteAuthorization() => Enqueue(() => RemoteAuthorizationRequested?.Invoke());

    /// <summary>True when a restored session reported an expired sign-in during startup.</summary>
    public bool SessionExpiredAtStartup { get; private set; }

    /// <summary>Publishes an expired session to the host so it can navigate or reopen the panel.</summary>
    public void NotifySessionExpired()
    {
        SessionExpiredAtStartup = true;
        Enqueue(() => SessionExpired?.Invoke());
    }

    /// <summary>Lists the cars of a freshly signed-in account, then reads the selected one.</summary>
    private async Task ConnectAccountAsync(string provider, string accountId, string? polestarVin = null)
    {
        if (accounts is null)
        {
            ShowNowMessage("AccountStorageUnavailable",
                "Signed in, but local storage could not be opened, so no car can be read.");
            return;
        }

        try
        {
            ShowRefreshLoading();
            var result = await accounts.ConnectAsync(provider, accountId, polestarVin: polestarVin);
            Enqueue(() => PresentAccount(result));
        }
        catch (Exception exception)
        {
            StartupLog.Write("account-connect", exception);
            ReportFailure("account-connect", "Sign-in could not be completed. Nothing was changed.");
            Enqueue(() => PresentAccount(AccountConnection.Unavailable));
        }
    }

    private async Task RestoreAccountsAsync()
    {
        if (accounts is null)
        {
            return;
        }

        try
        {
            var restored = await accounts.RestoreAsync();
            if (restored.Count == 0)
            {
                return;
            }

            // One working account is enough to show a car; otherwise report the first problem.
            var working = restored.Any(entry => entry.Result == AccountConnection.Connected);
            var outcome = working ? AccountConnection.Connected : restored[0].Result;
            Enqueue(() =>
            {
                // Only a working restored account proves a signed-in reader. An expired or failed
                // restore must not claim one, even though it still reports its expired state.
                // Restored credentials also belong to an earlier install session: the one-time pass
                // and its consent must not be repeated for them.
                if (working)
                {
                    accountPresent = true;
                    restoredAccountAtStartup = true;
                }

                PresentAccount(outcome, restored: true);
            });
        }
        catch (Exception exception)
        {
            StartupLog.Write("account-restore", exception);
            ReportFailure("account-restore", "Saved accounts could not be restored. Sign in again.");
        }
    }

    private void PresentAccount(AccountConnection result, bool restored = false)
    {
        fileLog?.Info("signin", "account " + result);
        if (accounts?.LastFailure is { } failure && result != AccountConnection.Connected)
        {
            StartupLog.Write("discovery", failure);
        }

        switch (result)
        {
            case AccountConnection.Connected:
                OnRefreshRequested();
                // Only a fresh interactive connection starts the post-sign-in pass. A restored
                // account has already passed it on an earlier launch.
                if (!restored)
                {
                    RequestSetupPass();
                }

                break;
            case AccountConnection.VehicleNotOnAccount:
                ShowNowMessage("AccountPolestarVinNotFound",
                    "The entered VIN is not on this Polestar account. Nothing was selected.");
                break;
            case AccountConnection.NoVehicles:
                ShowNowMessage("AccountNoVehicles", "Signed in, but this account lists no car.");
                break;
            case AccountConnection.SignInRequired:
                ShowNowMessage("AccountSignInRequired", "The sign-in has expired. Sign in again.");
                // The shell decides how to reopen the panel; the app only reports the signal.
                NotifySessionExpired();
                break;
            default:
                var status = (accounts?.LastFailure as PolestarProviderException)?.StatusCode
                    ?? (accounts?.LastFailure as VolvoDiscoveryException)?.StatusCode ?? 0;
                ShowNowMessage("AccountCarsUnreadable",
                    status > 0
                        ? Localized("AccountCarsUnreadableStatus",
                            "Signed in, but the car list could not be read. (HTTP {0})", status)
                        : Localized("AccountCarsUnreadable",
                            "Signed in, but the car list could not be read."));
                break;
        }
    }

    /// <summary>
    /// An account exists when a car is selected, a completed sign-in happened this run, or the
    /// coordinator can restore the default account of either provider. Nothing here reads a token.
    /// </summary>
    private bool IsSignedIn()
    {
        if (session?.SelectedScope() is not null || accountPresent || signIn is null)
        {
            return session?.SelectedScope() is not null || accountPresent;
        }

        return signIn.CanRestoreSession(ProviderRegistry.PolestarProviderName, "default")
            || signIn.CanRestoreSession(ProviderRegistry.VolvoProviderName, "default");
    }
}
