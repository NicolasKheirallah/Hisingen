using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private async Task<SettingsActionResult> EraseHistoryAfterSignOutAsync(AccountActionArgs args, TripHistoryScope[] scopes)
    {
        var failed = SettingsActionResult.Fail(Localized("Settings.Account.SignOutEraseFailed",
            "Signed out. Some saved history could not be erased."));
        if (history is not { } historyStore || trips is not { } tripStore)
        {
            window?.ShowFailureNotice(nameof(EraseHistoryAfterSignOutAsync), failed.Message);
            return failed;
        }

        try
        {
            await Task.Run(() => new HistoryEraseCoordinator(historyStore, tripStore).EraseAccount(
                args.Provider, args.AccountId, scopes, scope => refresh?.InvalidatePrivacy(scope)));
            return SettingsActionResult.Ok(Localized("Settings.Account.SignOutErased", "Signed out and erased the account’s saved history."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-signout-erase", exception);
            window?.ShowFailureNotice(nameof(EraseHistoryAfterSignOutAsync), failed.Message);
            return failed;
        }
    }

    private Task<SettingsActionResult> HandleSettingsNotificationTest(NotificationTestArgs args)
    {
        if (notifications is null || preferences is null)
        {
            return Task.FromResult(SettingsActionResult.Fail(Localized("Settings.Notifications.TestUnavailable", "Notifications are unavailable.")));
        }

        try
        {
            var decision = notifications.PublishTest(preferences.Get(SettingsPreferences.MasterNotifications),
                Localized("Settings.Notifications.TestTitle", "Hisingen notification test"),
                Localized("Settings.Notifications.TestBody", "This is a test notification."));
            var result = decision.Status switch
            {
                ActivationStatus.Allowed => SettingsActionResult.Ok(Localized("Settings.Notifications.TestSent", "The test was sent to Windows. Check notification settings if it does not appear.")),
                ActivationStatus.Deferred => SettingsActionResult.Fail(Localized("Settings.Notifications.TestQuiet", "Quiet hours are active; no test was sent.")),
                _ => SettingsActionResult.Fail(Localized("Settings.Notifications.TestSuppressed", "The test was not sent. Check notification settings."))
            };
            return Task.FromResult(result);
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-notification-test", exception);
            return Task.FromResult(SettingsActionResult.Fail(Localized("Settings.Notifications.TestFailed", "The test notification could not be sent.")));
        }
    }

    private async Task<string?> HandleSettingsHistoryExport(HistoryExportArgs args)
    {
        var scope = args.Scope;
        var store = trips;
        if (scope is null || store is null || args.IncludePreciseLocation
            || session?.SelectedScope() != scope)
        {
            return null;
        }

        try
        {
            var result = await Task.Run(() => RecentTripExport.Create(store, scope, args.Format));
            return session?.SelectedScope() == scope ? result : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-history-export", exception);
            return null;
        }
    }

    private async Task<SettingsActionResult> HandleSettingsDataWipe(DataWipeArgs args)
    {
        if (history is not { } historyStore || trips is not { } tripStore || preferences is not { } store)
        {
            return SettingsActionResult.Fail(Localized("Settings.LocalData.WipeUnavailable", "Erasing data is not available in this build."));
        }

        try
        {
            var coordinator = new HistoryEraseCoordinator(historyStore, tripStore);
            var active = providers?.Fleet.Vehicles.Select(vehicle => vehicle.Scope).ToArray() ?? Array.Empty<TripHistoryScope>();
            var erased = await Task.Run(() =>
            {
                void Invalidate(TripHistoryScope selected) => refresh?.InvalidatePrivacy(selected);
                var scope = session?.SelectedScope();
                switch (args.Scope)
                {
                    case SettingsDataWipeScope.Vehicle when scope is not null && scope.Provider == args.Provider
                        && scope.AccountId == args.AccountId && string.Equals(scope.Vin, args.Vin, StringComparison.OrdinalIgnoreCase):
                        return SelectedHistoryErase.TryErase(session?.SelectedScope(), scope, historyStore, tripStore, Invalidate);
                    case SettingsDataWipeScope.Account when scope is not null && scope.Provider == args.Provider
                        && scope.AccountId == args.AccountId:
                        coordinator.EraseAccount(args.Provider, args.AccountId, active.Append(scope), Invalidate);
                        return true;
                    case SettingsDataWipeScope.LocationEverywhere:
                        store.Set(PreferenceKeys.PersistLocationHistory, false);
                        coordinator.ClearAllLocations(scope is null ? active : active.Append(scope), Invalidate);
                        return true;
                    case SettingsDataWipeScope.DerivedOnly:
                        coordinator.PruneDerived(DateTimeOffset.UtcNow.AddDays(-store.Get(PreferenceKeys.HistorySampleRetentionDays)));
                        return true;
                    default:
                        return false;
                }
            });
            if (!erased)
            {
                return SettingsActionResult.Fail(Localized("Settings.LocalData.VehicleChanged", "The selected vehicle changed; nothing was erased."));
            }
            await Task.Run(RefreshHistoryAndPresent);
            return SettingsActionResult.Ok(Localized("Settings.LocalData.MaintenanceComplete", "The requested history cleanup is complete."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-history-erase", exception);
            return SettingsActionResult.Fail(Localized("Settings.LocalData.MaintenanceFailed", "History cleanup could not be completed. Retry the same action."));
        }
    }

    /// <summary>Stores the transient grid API key in per-user protected storage; never logs it.</summary>
    private Task<SettingsActionResult> HandleGridKey(GridCarbonKeyArgs args)
    {
        if (credentials is null || preferences is null)
        {
            return Task.FromResult(SettingsActionResult.Fail("Protected storage is unavailable."));
        }

        var scope = new CredentialScope("grid", "carbon", CredentialGrant.ApiKey);
        try
        {
            if (args.Erase)
            {
                credentials.Delete(scope);
                preferences.Set(SettingsPreferences.HasGridCarbonKey, false);
                return Task.FromResult(SettingsActionResult.Ok("Grid key removed."));
            }

            if (string.IsNullOrWhiteSpace(args.Key))
            {
                return Task.FromResult(SettingsActionResult.Fail("Enter a grid API key."));
            }

            credentials.Write(scope, args.Key.Trim());
            preferences.Set(SettingsPreferences.HasGridCarbonKey, true);
            return Task.FromResult(SettingsActionResult.Ok("Grid key saved."));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StartupLog.Write("grid-key", exception);
            return Task.FromResult(SettingsActionResult.Fail("The grid key could not be stored."));
        }
    }

    /// <summary>Runs one saved rule through the same authority as an automatic evaluation.</summary>
    private Task<SettingsActionResult> HandleAutomationRun(AutomationRunArgs args)
    {
        var snapshot = AutomationSnapshot();
        if (automation is null || automationRules is null || snapshot is null || !snapshot.Authorized
            || session?.SelectedScope() is not { } scope || automationScope != scope
            || !SelectedAutomationSession.TargetsSelected(args.Rule, scope))
        {
            return Task.FromResult(SettingsActionResult.Fail(
                "This rule cannot run for the selected car right now."));
        }

        try
        {
            var report = automation.Evaluate((AutomationRule[])[args.Rule], snapshot, DateTimeOffset.Now);
            foreach (var outcome in report.Outcomes.Where(item => item.Sent))
            {
                automationRules.MarkFired(
                    outcome.Dispatch.RuleId,
                    outcome.Dispatch.OccurrenceDay
                    ?? DateOnly.FromDateTime(outcome.Dispatch.At.Date));
            }

            return Task.FromResult(report.Outcomes.Any(item => item.Sent)
                ? SettingsActionResult.Ok("The rule ran.")
                : SettingsActionResult.Fail("The rule was not admitted. Check consent, capability and confirmation."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("automation-run", exception);
            return Task.FromResult(SettingsActionResult.Fail("The rule could not be run."));
        }
    }
}
