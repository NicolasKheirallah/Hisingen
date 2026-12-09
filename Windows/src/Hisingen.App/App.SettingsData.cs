using Hisingen.App.Platform;
using Hisingen.App.Views;
using System.Globalization;
using System.Text.Json;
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
            receipts?.EraseAccount(args.Provider, args.AccountId);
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
                    case SettingsDataWipeScope.Vehicle:
                        var candidateScopes = active.AsEnumerable();
                        if (scope is not null)
                        {
                            candidateScopes = candidateScopes.Append(scope);
                        }

                        var target = candidateScopes.FirstOrDefault(candidate =>
                            candidate.Provider == args.Provider
                            && candidate.AccountId == args.AccountId
                            && string.Equals(candidate.Vin, args.Vin, StringComparison.OrdinalIgnoreCase));
                        if (target is null)
                        {
                            return false;
                        }

                        if (target == scope)
                        {
                            if (!SelectedHistoryErase.TryErase(scope, target, historyStore, tripStore, Invalidate))
                            {
                                return false;
                            }
                        }
                        else
                        {
                            coordinator.Erase(target);
                            Invalidate(target);
                        }

                        receipts?.Erase(target);
                        store.EraseVehicle(target.Vin);
                        carImageCache?.Remove(target.Vin);
                        return true;
                    case SettingsDataWipeScope.Account when scope is not null && scope.Provider == args.Provider
                        && scope.AccountId == args.AccountId:
                        var accountScopes = active.Append(scope)
                            .Where(candidate => candidate.Provider == args.Provider
                                && candidate.AccountId == args.AccountId)
                            .Distinct()
                            .ToArray();
                        coordinator.EraseAccount(args.Provider, args.AccountId, accountScopes, Invalidate);
                        receipts?.EraseAccount(args.Provider, args.AccountId);
                        foreach (var candidate in accountScopes)
                        {
                            carImageCache?.Remove(candidate.Vin);
                        }

                        return true;
                    case SettingsDataWipeScope.LocationEverywhere:
                        store.Set(PreferenceKeys.PersistLocationHistory, false);
                        coordinator.ClearAllLocations(scope is null ? active : active.Append(scope), Invalidate);
                        return true;
                    case SettingsDataWipeScope.DerivedOnly:
                        coordinator.PruneDerived(DateTimeOffset.UtcNow.AddDays(-store.Get(PreferenceKeys.HistorySampleRetentionDays)));
                        return true;
                    case SettingsDataWipeScope.Everything:
                        // The reader-chosen full erase: both history ledgers, every receipt, the
                        // image cache, the redacted log, all per-vehicle preferences and the
                        // sign-in browser profile. Account credentials stay, as on macOS, so the
                        // next launch can still restore a connected account.
                        coordinator.EraseAllLocalData();
                        receipts?.EraseAllLocalData();
                        store.EraseAllVehicles();
                        carImageCache?.RemoveAll();
                        fileLog?.EraseAll();
                        WebView2Profile.Clear();
                        refresh?.InvalidateAll();
                        lastReadingByVin.Clear();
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
            if (args.Scope == SettingsDataWipeScope.Everything)
            {
                OnRefreshRequested();
            }

            return SettingsActionResult.Ok(Localized("Settings.LocalData.MaintenanceComplete", "The requested history cleanup is complete."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-history-erase", exception);
            return SettingsActionResult.Fail(Localized("Settings.LocalData.MaintenanceFailed", "History cleanup could not be completed. Retry the same action."));
        }
    }

    /// <summary>
    /// Whole-store backup, restore and the macOS JSON history import. Restore validates every
    /// snapshot before replacing a live file and leaves a pre-restore copy; the import reads only
    /// history rows from the macOS archive.
    /// </summary>
    private async Task<SettingsActionResult> HandleBackupAction(BackupActionArgs args)
    {
        var stores = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["history.sqlite3"] = Path.Combine(DataDirectory, "history.sqlite3"),
            ["trips.sqlite3"] = Path.Combine(DataDirectory, "trips.sqlite3"),
            ["preferences.sqlite3"] = Path.Combine(DataDirectory, "preferences.sqlite3"),
            ["receipts.sqlite3"] = Path.Combine(DataDirectory, "receipts.sqlite3"),
            ["automation.sqlite3"] = Path.Combine(DataDirectory, "automation.sqlite3"),
            ["automation-occurrences.sqlite3"] = Path.Combine(DataDirectory, "automation-occurrences.sqlite3")
        };

        try
        {
            switch (args.Action)
            {
                case SettingsBackupAction.ExportLocalBackup:
                    var existing = stores.Where(pair => File.Exists(pair.Value))
                        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                    if (existing.Count == 0)
                    {
                        return SettingsActionResult.Fail("There is no local database to back up yet.");
                    }

                    var manifest = await Task.Run(() => LocalDataBackup.Export(args.Path, existing));
                    return SettingsActionResult.Ok(
                        $"Backed up {manifest.Files.Count} local databases.");

                case SettingsBackupAction.RestoreLocalBackup:
                    var restored = await Task.Run(() => LocalDataBackup.Restore(args.Path, stores));
                    lastReadingByVin.Clear();
                    refresh?.InvalidateAll();
                    await Task.Run(RefreshHistoryAndPresent);
                    OnRefreshRequested();
                    return SettingsActionResult.Ok($"Restored {restored} local databases.");

                case SettingsBackupAction.ImportMacHistory:
                    if (history is not { } historyStore || trips is not { } tripStore
                        || session?.SelectedScope() is not { } scope)
                    {
                        return SettingsActionResult.Fail("Select a vehicle before importing history.");
                    }

                    var json = await File.ReadAllTextAsync(args.Path);
                    var imported = await Task.Run(() => LocalDataBackup.ImportMacHistory(
                        json, scope.Provider, scope.AccountId, historyStore, tripStore, scope.Vin,
                        preferences));
                    await Task.Run(RefreshHistoryAndPresent);
                    if (imported.Error is { Length: > 0 } error)
                    {
                        return SettingsActionResult.Fail(
                            error + " " + ImportedHistorySummary(imported)
                            + (imported.Note is { Length: > 0 } failureNote
                                ? " " + failureNote : string.Empty));
                    }

                    if (imported.Total == 0)
                    {
                        return SettingsActionResult.Ok(imported.Note
                            ?? SettingsPage.Text("Settings.LocalData.ImportMacUpToDate",
                                "This backup is already up to date for this vehicle."));
                    }

                    return SettingsActionResult.Ok(
                        string.Format(CultureInfo.CurrentCulture,
                            SettingsPage.Text("Settings.LocalData.ImportMacDone",
                                "macOS history imported: {0}."),
                            ImportedHistorySummary(imported))
                        + (imported.Note is { Length: > 0 } note ? " " + note : string.Empty));

                default:
                    return SettingsActionResult.Fail("That backup action is not supported.");
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or UnauthorizedAccessException or JsonException)
        {
            StartupLog.Write("settings-backup", exception);
            return SettingsActionResult.Fail(
                args.Action == SettingsBackupAction.ExportLocalBackup
                    ? "The backup could not be written."
                    : "The selected file is not a valid Hisingen backup. Nothing was changed.");
        }
    }

    /// <summary>One line naming every dataset the import changed, so a partial or re-imported
    /// backup cannot look like a complete one.</summary>
    private static string ImportedHistorySummary(MacHistoryImportResult imported)
    {
        var parts = new List<string>();
        void Add(int count, string label)
        {
            if (count > 0)
            {
                parts.Add($"{count} {label}");
            }
        }

        Add(imported.Sessions, "sessions");
        Add(imported.Telemetry, "telemetry");
        Add(imported.ChargingSamples, "samples");
        Add(imported.BatteryHealth, "health");
        Add(imported.AirQuality, "air");
        Add(imported.TyrePressure, "tyres");
        Add(imported.Warnings, "warnings");
        Add(imported.Connectivity, "connectivity");
        Add(imported.CabinClimate, "cabin");
        Add(imported.Fuel, "fuel");
        Add(imported.Maintenance, "maintenance");
        Add(imported.RemoteCommands, "commands");
        Add(imported.Ownership, "ownership");
        return parts.Count == 0 ? "0" : string.Join(", ", parts);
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
