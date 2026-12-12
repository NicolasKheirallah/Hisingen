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
    internal void OpenSettings()
    {
        if (settingsPage is not null)
        {
            SelectSettings();
        }
    }

    private void OnSettingsPreferencesChanged()
    {
        var settingsShowing = PageHost.Content is SettingsPage;
        ApplyAppearancePreference();
        ApplyTheme();
        ReloadTabComposition();
        if (settingsShowing && PageHost.Content is not SettingsPage && settingsPage is not null)
        {
            // Applying a preference (Appearance above all) must not carry the reader out
            // of Settings. If the theme re-apply or the tab-bar rebuild swapped the hosted
            // surface, put the same SettingsPage back with no tab selected, exactly as
            // SelectSettings leaves it; the page instance keeps its selected destination.
            suppressTabSelection = true;
            try
            {
                MainTabs.SelectedItem = null;
            }
            finally
            {
                suppressTabSelection = false;
            }

            PageHost.Content = settingsPage;
            SettingsUnderline.Opacity = 1;
        }

        SettingsChanged?.Invoke();
    }

    /// <summary>Host-owned services and action delegates for the Settings surfaces. Every delegate
    /// is optional: an absent one makes the corresponding control report an honest unavailable
    /// result rather than claiming success.</summary>
    internal sealed record SettingsHostServices(
        IReadOnlyList<ConnectedAccount> Accounts,
        IReadOnlyList<FleetVehicle> Vehicles,
        AutomationRuleStore? AutomationRules,
        IReadOnlyList<string> DatabaseStatistics,
        IReadOnlyList<string> ApiLogEntries,
        Func<AccountActionArgs, Task<SettingsActionResult>>? OnAccountAction = null,
        Func<HomeAssistantRequestArgs, Task<SettingsActionResult>>? OnHomeAssistant = null,
        Func<HomeAssistantPairArgs, Task<SettingsActionResult>>? OnHomeAssistantPair = null,
        Func<GridCarbonKeyArgs, Task<SettingsActionResult>>? OnGridKey = null,
        Func<ProviderSetupArgs, Task<SettingsActionResult>>? OnProvider = null,
        Func<AutomationRunArgs, Task<SettingsActionResult>>? OnAutomationRun = null,
        Func<NotificationTestArgs, Task<SettingsActionResult>>? OnNotificationTest = null,
        Func<DataWipeArgs, Task<SettingsActionResult>>? OnDataWipe = null,
        Func<BackupActionArgs, Task<SettingsActionResult>>? OnBackupAction = null,
        Func<HistoryExportArgs, Task<string?>>? OnHistoryExport = null,
        Func<UpdateCheckArgs, Task<SettingsActionResult>>? OnUpdateCheck = null,
        HomeAssistantSessionHost? HomeAssistant = null,
        DiagnosticsSnapshot? DiagnosticsSnapshot = null,
        Func<IReadOnlyList<HotkeyApplyResult>>? ApplyHotkeys = null,
        Func<IReadOnlyList<string>>? ReadDatabaseStatistics = null,
        bool UpdateCheckAvailable = false);

    internal void AttachSettingsServices(SettingsHostServices services)
    {
        settingsServices = services;
        if (settingsPage is not null)
        {
            ApplySettingsServices();
        }
    }

    internal void UpdateSettingsDiagnostics(DiagnosticsSnapshot snapshot)
    {
        if (settingsServices is { } services)
        {
            settingsServices = services with { DiagnosticsSnapshot = snapshot };
            if (settingsPage is { } page)
            {
                page.DiagnosticsSnapshot = snapshot;
            }
        }
    }

    internal void UpdateSettingsAccounts(IReadOnlyList<ConnectedAccount> accounts, IReadOnlyList<FleetVehicle> vehicles)
    {
        if (settingsServices is { } services
            && (!services.Accounts.SequenceEqual(accounts) || !services.Vehicles.SequenceEqual(vehicles)))
        {
            settingsServices = services with { Accounts = accounts, Vehicles = vehicles };
            ApplySettingsServices();
        }
    }

    private void ApplySettingsServices()
    {
        if (settingsPage is null || settingsServices is not { } services)
        {
            return;
        }

        var context = settingsPage.ServiceContext;
        context.Accounts = services.Accounts;
        context.Vehicles = services.Vehicles;
        context.SelectedScope = () => session?.SelectedScope();
        if (Application.Current is App app)
        {
            context.ApplyGarageVisibility = app.ApplyGarageVisibility;
            context.RefreshEnergyPrices = () => AsyncFaults.FireAndForget("refresh-energy-settings", () => app.RefreshEnergySettingsAsync());
            context.ApplyGaragePreferences = () =>
            {
                ApplyTheme();
                app.ApplyGaragePreferences();
            };
            context.ReadRemoteStatus = app.ReadSettingsRemoteStatus;
            context.ReadVehicleCapabilities = app.ReadVehicleCapabilities;
            context.ReadAccountHealth = app.ReadSettingsAccountHealth;
            context.AutomationReadiness = app.AutomationReadiness;
        }
        context.AutomationRules = services.AutomationRules;
        context.DatabaseStatistics = services.DatabaseStatistics;
        context.DatabaseStatisticsSource = services.ReadDatabaseStatistics;
        context.ApiLogEntries = services.ApiLogEntries;
        context.HomeAssistant = services.HomeAssistant;
        settingsPage.DiagnosticsSnapshot = services.DiagnosticsSnapshot;
        settingsPage.ApplyHotkeys = services.ApplyHotkeys;
        context.UpdateCheckAvailable = services.UpdateCheckAvailable;
        settingsPage.RefreshServices();
    }

    internal void RefreshSettingsRemoteStatus() => settingsPage?.RefreshRemoteStatus();

    /// <summary>
    /// Settings only asks for work; the host's delegates own persistence, transports and updates.
    /// No delegate means an explicit failure, never a claimed success.
    /// </summary>
    private void WireSettingsActions()
    {
        if (settingsPage is null)
        {
            return;
        }

        settingsPage.AccountActionRequested += async (_, args) =>
        {
            if (args.Action == SettingsAccountAction.SignOut && args.Scope == SettingsSignOutScope.Account)
            {
                AbandonSignIn();
            }

            SettingsActionResult result;
            if (args.Action == SettingsAccountAction.ReSignIn)
            {
                var vehicle = settingsServices?.Vehicles.FirstOrDefault(candidate =>
                    string.Equals(candidate.Provider, args.Provider, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(candidate.AccountId, args.AccountId, StringComparison.OrdinalIgnoreCase));
                if (vehicle is { Vin.Length: > 0 } reconnect)
                {
                    StartOnboarding(reconnect);
                }
                else
                {
                    StartOnboarding();
                }

                result = SettingsActionResult.Ok(Localized("Settings.Account.ReSignInStarted",
                    "Sign-in window opened. Finish sign-in there; this account keeps its saved cars until it succeeds."));
            }
            else if (args.Action is SettingsAccountAction.Reauthorize or SettingsAccountAction.ForceLogin)
            {
                result = session?.SelectedScope() is { } scope && scope.Provider == args.Provider
                    && scope.AccountId == args.AccountId
                    ? await AuthorizeRemoteCommandsAsync(forceLogin: args.Action == SettingsAccountAction.ForceLogin)
                    : SettingsActionResult.Fail(Localized("Settings.RemoteFeatures.SelectCar",
                        "Sign in and select a car to authorize remote commands."));
            }
            else
            {
                result = await InvokeOrDefault(
                    () => settingsServices?.OnAccountAction?.Invoke(args), Unavailable("Account action"));
            }
            if (args.Action == SettingsAccountAction.SignOut
                && args.Scope == SettingsSignOutScope.Account && !WebView2Profile.Clear())
            {
                result = SettingsActionResult.Fail(result.Message + " Browser data could not be removed yet; it will be cleared before the next embedded sign-in.");
            }
            args.Completion?.TrySetResult(result);
        };
        settingsPage.HomeAssistantRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnHomeAssistant?.Invoke(args), Unavailable("Home Assistant"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.HomeAssistantPairRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnHomeAssistantPair?.Invoke(args), Unavailable("Charger pairing"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.GridKeyRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnGridKey?.Invoke(args), Unavailable("Grid key storage"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.ProviderRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnProvider?.Invoke(args), Unavailable("Provider setup"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.AutomationRunRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnAutomationRun?.Invoke(args), Unavailable("Automation run"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.NotificationTestRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnNotificationTest?.Invoke(args), Unavailable("Test notification"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.DataWipeRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnDataWipe?.Invoke(args), Unavailable("Local data erase"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.BackupActionRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnBackupAction?.Invoke(args), Unavailable(AppStrings.Get("Parity.LocalDataBackup", "Local data backup")));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.HistoryExportRequested += async (_, args) =>
        {
            var fallback = Unavailable("History export");
            var result = await InvokeOrDefault(
                () => settingsServices?.OnHistoryExport?.Invoke(args), fallback.Message);
            args.Completion?.TrySetResult(result);
        };
        settingsPage.UpdateCheckRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnUpdateCheck?.Invoke(args), Unavailable("Update check"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.VehicleSwitchRequested += (_, vehicle) =>
        {
            NowCarSelected?.Invoke(VehicleId(vehicle.Scope));
        };
        settingsPage.VehicleReconnectRequested += (_, vehicle) => StartOnboarding(vehicle);
    }
}
