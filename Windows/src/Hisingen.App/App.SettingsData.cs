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
        var historyStore = history;
        if (scope is null || store is null || args.IncludePreciseLocation
            || session?.SelectedScope() != scope)
        {
            return null;
        }

        try
        {
            if (args.Dataset is { } dataset && dataset != SettingsHistoryDataset.Trips)
            {
                if (historyStore is null)
                {
                    return null;
                }

                return await Task.Run(() => CreateDatasetExport(
                    historyStore, scope, dataset, args.Format));
            }

            var result = await Task.Run(() => RecentTripExport.Create(store, scope, args.Format));
            return session?.SelectedScope() == scope ? result : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-history-export", exception);
            return null;
        }
    }

    /// <summary>
    /// One non-trip dataset as the same audited CSV/JSON the Log surface writes. Columns are the
    /// union of the stored payload keys, the VIN and precise coordinates are removed, and rows are
    /// read newest first from the selected vehicle's own scope.
    /// </summary>
    private static string? CreateDatasetExport(
        VehicleHistoryStore history,
        TripHistoryScope scope,
        SettingsHistoryDataset dataset,
        HistoryExportFormat format)
    {
        var kind = dataset switch
        {
            SettingsHistoryDataset.ChargingSessions => HistoryKind.ChargingSession,
            SettingsHistoryDataset.Telemetry => HistoryKind.ConsumptionUnit,
            SettingsHistoryDataset.ChargingSamples => HistoryKind.ChargingSample,
            SettingsHistoryDataset.BatteryHealth => HistoryKind.Health,
            SettingsHistoryDataset.AirQuality => HistoryKind.AirQuality,
            SettingsHistoryDataset.TyrePressure => HistoryKind.TyrePressure,
            SettingsHistoryDataset.Warnings => HistoryKind.Warning,
            SettingsHistoryDataset.Connectivity => HistoryKind.Connectivity,
            SettingsHistoryDataset.CabinClimate => HistoryKind.CabinClimate,
            SettingsHistoryDataset.Fuel => HistoryKind.Fuel,
            SettingsHistoryDataset.Maintenance => HistoryKind.Maintenance,
            _ => HistoryKind.Activity
        };
        var records = history.Read(scope, kind, limit: int.MaxValue);
        if (records.Count == 0)
        {
            return null;
        }

        // Two passes over the already-materialised records, disposing each JsonDocument as soon
        // as its record is processed. The union of keys is only known after the first pass, so
        // the second pass re-parses each payload; that trades CPU for never retaining every
        // parsed document beside the payload list and the finished rows. The records list
        // itself stays (it comes from the store read), but it is no longer multiplied by a
        // co-resident JsonDocument per row.
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var parsedCount = 0;
        foreach (var record in records)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (!IsExcludedDatasetKey(property.Name))
                        {
                            keys.Add(property.Name);
                        }
                    }
                }

                parsedCount++;
            }
            catch (JsonException)
            {
                // A malformed row is skipped rather than emitted as a half-filled CSV line.
            }
        }

        if (parsedCount == 0)
        {
            return null;
        }

        var columns = new List<string> { AppStrings.Get("Parity.RecordedAt", AppStrings.Get("Parity.RecordedAt", "Recorded At")), AppStrings.Get("Parity.RecordId", AppStrings.Get("Parity.RecordId", "Record ID")) };
        columns.AddRange(keys);
        var rows = new List<IReadOnlyList<string>>(parsedCount);
        foreach (var record in records)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var row = new List<string>(columns.Count)
                {
                    record.RecordedAt.ToString("O", CultureInfo.InvariantCulture),
                    record.Id.ToString(CultureInfo.InvariantCulture)
                };
                foreach (var key in keys)
                {
                    row.Add(document.RootElement.TryGetProperty(key, out var value)
                        ? DatasetCell(value)
                        : string.Empty);
                }

                rows.Add(row);
            }
            catch (JsonException)
            {
                // The same payload failed to parse in the first pass; it stays skipped.
            }
        }

        var title = dataset.ToString();
        var request = new HistoryExportRequest(
            HistoryExportScope.FullHistory, null, includePreciseLocation: false, format,
            redactVin: true, generatedAt: DateTimeOffset.UtcNow);
        return new HistoryExporter(request).Export(
            new HistoryDataset(title, columns, rows));
    }

    private static readonly HashSet<string> ExcludedDatasetKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "vin", "latitude", "longitude", "lat", "lon", "address",
        "startLatitude", "startLongitude", "endLatitude", "endLongitude"
    };

    private static bool IsExcludedDatasetKey(string key) => ExcludedDatasetKeys.Contains(key);

    private static string DatasetCell(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };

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
                        // Erasing a vehicle's settings is a reader-requested erase: crash
                        // dumps beside the logs can carry process memory, so they go too
                        // even though the log files stay (only Everything erases those).
                        fileLog?.EraseCrashDumps();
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
            ["automation-occurrences.sqlite3"] = Path.Combine(DataDirectory, "automation-occurrences.sqlite3"),
            ["notification-claims.sqlite3"] = Path.Combine(DataDirectory, "notification-claims.sqlite3")
        };

        try
        {
            var signature = args.Action is SettingsBackupAction.ImportMacHistory
                or SettingsBackupAction.RestoreLocalBackup
                    ? await ReadFileSignatureAsync(args.Path)
                    : string.Empty;
            switch (args.Action)
            {
                case SettingsBackupAction.ExportLocalBackup:
                    var existing = stores.Where(pair => File.Exists(pair.Value))
                        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                    if (existing.Count == 0)
                    {
                        return SettingsActionResult.Fail(AppStrings.Get("Parity.ThereIsNoLocalDatabaseToBackUpYet", AppStrings.Get("Parity.ThereIsNoLocalDatabaseToBackUpYet2", "There is no local database to back up yet.")));
                    }

                    var manifest = await Task.Run(() => LocalDataBackup.Export(args.Path, existing));
                    return SettingsActionResult.Ok(string.Format(CultureInfo.CurrentCulture,
                        Localized("Parity.BackedUp", "Backed up {0} local databases."),
                        manifest.Files.Count));

                case SettingsBackupAction.RestoreLocalBackup:
                    if (!signature.StartsWith("PK", StringComparison.Ordinal))
                    {
                        return SettingsActionResult.Fail(
                            signature.StartsWith("SQLite format 3", StringComparison.Ordinal)
                                ? Localized("Settings.LocalData.RestoreSqliteRefused",
                                    "This is a raw SQLite database, not a Windows backup. Use the backup archive written by Export database backup.")
                                : signature.TrimStart().StartsWith("{", StringComparison.Ordinal)
                                    ? Localized("Settings.LocalData.RestoreMacRefused",
                                        "This is a macOS history export. Use Import a macOS history backup instead.")
                                    : Localized("Settings.LocalData.RestoreNotArchive",
                                        "The selected file is not a Windows database backup."));
                    }

                    // Refuse an oversized pick by its on-disk length before opening it as an
                    // archive; LocalDataBackup.Restore re-checks the same ceiling.
                    if (new FileInfo(args.Path).Length > LocalDataBackup.MaximumArchiveBytes)
                    {
                        return SettingsActionResult.Fail(Localized(
                            "Settings.LocalData.RestoreTooLarge",
                            "The selected file is too large to restore. Export the database backup again and restore that file."));
                    }

                    var restored = await Task.Run(() => LocalDataBackup.Restore(args.Path, stores));
                    lastReadingByVin.Clear();
                    refresh?.InvalidateAll();
                    await Task.Run(RefreshHistoryAndPresent);
                    OnRefreshRequested();
                    return SettingsActionResult.Ok(string.Format(CultureInfo.CurrentCulture,
                        Localized("Parity.Restored", "Restored {0} local databases."), restored));

                case SettingsBackupAction.ImportMacHistory:
                    if (signature.StartsWith("SQLite format 3", StringComparison.Ordinal))
                    {
                        return SettingsActionResult.Fail(Localized(
                            "Settings.LocalData.MacSqliteUnsupported",
                            "macOS SQLite database files are not imported. In the macOS app, export the JSON history backup and import that file."));
                    }

                    if (signature.StartsWith("PK", StringComparison.Ordinal))
                    {
                        return SettingsActionResult.Fail(Localized(
                            "Settings.LocalData.ImportMacArchiveRefused",
                            "This is a Windows backup archive. Use Restore database backup instead."));
                    }

                    if (history is not { } historyStore || trips is not { } tripStore
                        || session?.SelectedScope() is not { } scope)
                    {
                        return SettingsActionResult.Fail(AppStrings.Get("Parity.SelectAVehicleBeforeImportingHistory", AppStrings.Get("Parity.SelectAVehicleBeforeImportingHistory2", "Select a vehicle before importing history.")));
                    }

                    // Refuse an oversized pick by its on-disk length before allocating the whole
                    // file as text; the validator's string-length cap would only bite after that.
                    if (new FileInfo(args.Path).Length > HistoryBackupValidator.MaximumBackupBytes)
                    {
                        return SettingsActionResult.Fail(Localized(
                            "Settings.LocalData.ImportMacTooLarge",
                            "The selected file is too large to import. Export the macOS history backup again and import that file."));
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

                case SettingsBackupAction.Vacuum:
                    var compacted = await Task.Run(() => RunDatabaseMaintenance(vacuum: true));
                    return MaintenanceResult(compacted, SettingsBackupAction.Vacuum);

                case SettingsBackupAction.Checkpoint:
                    var checkpoints = await Task.Run(() => RunDatabaseMaintenance(vacuum: false));
                    return MaintenanceResult(checkpoints, SettingsBackupAction.Checkpoint);

                default:
                    return SettingsActionResult.Fail(AppStrings.Get("Parity.ThatBackupActionIsNotSupported", AppStrings.Get("Parity.ThatBackupActionIsNotSupported2", "That backup action is not supported.")));
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or UnauthorizedAccessException or JsonException
            or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            StartupLog.Write("settings-backup", exception);
            return SettingsActionResult.Fail(
                args.Action switch
                {
                    SettingsBackupAction.ExportLocalBackup => AppStrings.Get("Parity.TheBackupCouldNotBeWritten", "The backup could not be written."),
                    SettingsBackupAction.Vacuum or SettingsBackupAction.Checkpoint =>
                        AppStrings.Get("Parity.DatabaseMaintenanceCouldNotBeCompleted", "Database maintenance could not be completed."),
                    _ => AppStrings.Get("Parity.TheSelectedFileIsNotAValidHisingenBackupNothingW", "The selected file is not a valid Hisingen backup. Nothing was changed.")
                });
        }
    }

    private static async Task<string> ReadFileSignatureAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        var buffer = new byte[16];
        var read = await stream.ReadAsync(buffer);
        return System.Text.Encoding.ASCII.GetString(buffer, 0, read);
    }

    private IReadOnlyList<(string Name, string? Error)> RunDatabaseMaintenance(bool vacuum)
    {
        var results = new List<(string Name, string? Error)>();
        if (history is { } historyStore)
        {
            results.Add(Maintenance("history.sqlite3", () =>
            {
                if (vacuum)
                {
                    historyStore.Vacuum();
                }
                else
                {
                    historyStore.Checkpoint();
                }
            }));
        }

        if (trips is { } tripStore)
        {
            results.Add(Maintenance("trips.sqlite3", () =>
            {
                if (vacuum)
                {
                    tripStore.Vacuum();
                }
                else
                {
                    tripStore.Checkpoint();
                }
            }));
        }

        foreach (var (name, path) in LocalDatabasePaths())
        {
            if ((name == "history.sqlite3" && history is not null)
                || (name == "trips.sqlite3" && trips is not null)
                || !File.Exists(path))
            {
                continue;
            }

            results.Add(Maintenance(name, () =>
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    {
                        DataSource = path,
                        Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
                        DefaultTimeout = 5,
                        Pooling = false
                    }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                if (vacuum)
                {
                    command.CommandText = "VACUUM";
                    command.ExecuteNonQuery();
                }

                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                if ((long)command.ExecuteScalar()! != 0)
                {
                    throw new IOException("The SQLite journal could not be truncated.");
                }
            }));
        }

        return results;

        (string Name, string? Error) Maintenance(string name, Action action)
        {
            try
            {
                action();
                return (name, null);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException)
            {
                StartupLog.Write("settings-maintenance", exception);
                return (name, Localized("Settings.LocalData.DatabaseBusy",
                    "The database is in use and could not be maintained."));
            }
        }
    }

    private SettingsActionResult MaintenanceResult(
        IReadOnlyList<(string Name, string? Error)> results, SettingsBackupAction action)
    {
        var succeeded = results.Count(result => result.Error is null);
        var failed = results.Where(result => result.Error is not null).ToArray();
        var verb = action == SettingsBackupAction.Vacuum ? AppStrings.Get("Parity.Compacted", "Compacted") : AppStrings.Get("Parity.Checkpointed", "Checkpointed");
        if (failed.Length == 0)
        {
            return SettingsActionResult.Ok(string.Format(CultureInfo.CurrentCulture,
                Localized("Parity.MaintenanceDone", "{0} {1} local databases."), verb, succeeded));
        }

        return SettingsActionResult.Fail(string.Format(CultureInfo.CurrentCulture,
                Localized("Parity.MaintenancePartial", "{0} {1} of {2} local databases. "),
                verb, succeeded, results.Count)
            + string.Join(" ", failed.Select(result => result.Name + ": " + result.Error)));
    }

    private Dictionary<string, string> LocalDatabasePaths() => new(StringComparer.Ordinal)
    {
        ["history.sqlite3"] = Path.Combine(DataDirectory, "history.sqlite3"),
        ["trips.sqlite3"] = Path.Combine(DataDirectory, "trips.sqlite3"),
        ["preferences.sqlite3"] = Path.Combine(DataDirectory, "preferences.sqlite3"),
        ["receipts.sqlite3"] = Path.Combine(DataDirectory, "receipts.sqlite3"),
        ["automation.sqlite3"] = Path.Combine(DataDirectory, "automation.sqlite3"),
        ["automation-occurrences.sqlite3"] = Path.Combine(DataDirectory, "automation-occurrences.sqlite3"),
        ["notification-claims.sqlite3"] = Path.Combine(DataDirectory, "notification-claims.sqlite3")
    };

    /// <summary>
    /// Real file, page and row figures for every local database. History and trip counts come from
    /// their stores; the other files are counted through their own tables, so the panel agrees with
    /// what is actually on disk.
    /// </summary>
    private IReadOnlyList<string> ReadLocalDatabaseStatistics()
    {
        var lines = new List<string>();
        foreach (var (name, path) in LocalDatabasePaths())
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var counts = name switch
                {
                    "history.sqlite3" when history is { } historyStore => historyStore.GetStatistics(),
                    "trips.sqlite3" when trips is { } tripStore => tripStore.GetStatistics(),
                    _ => LocalDatabaseStatistics.Read(path, CountTables(path))
                };
                var label = name switch
                {
                    "history.sqlite3" => Localized("Settings.LocalData.Database.History", "History"),
                    "trips.sqlite3" => Localized("Settings.LocalData.Database.Trips", "Trips"),
                    "preferences.sqlite3" => Localized("Settings.LocalData.Database.Preferences", "Preferences"),
                    "receipts.sqlite3" => Localized("Settings.LocalData.Database.Receipts", "Command receipts"),
                    "automation.sqlite3" => Localized("Settings.LocalData.Database.Automation", "Automation rules"),
                    "automation-occurrences.sqlite3" => Localized(
                        "Settings.LocalData.Database.Occurrences", "Automation occurrences"),
                    _ => Localized("Settings.LocalData.Database.NotificationClaims", "Notification claims")
                };
                lines.Add(FormatStatisticsLine(label, counts));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException)
            {
                StartupLog.Write("settings-statistics", exception);
                lines.Add(string.Format(CultureInfo.CurrentCulture,
                    Localized("Settings.LocalData.StatsUnreadable", "{0}: statistics could not be read."),
                    name));
            }
        }

        if (lines.Count == 0)
        {
            lines.Add(Localized("Settings.LocalData.NoStats",
                "Database statistics are not available in this build."));
        }

        return lines;
    }

    private static IReadOnlyDictionary<string, long> CountTables(string path)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
                DefaultTimeout = 5,
                Pooling = false
            }.ToString());
        connection.Open();
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var names = new List<string>();
        using (var tables = connection.CreateCommand())
        {
            tables.CommandText =
                "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
            using var reader = tables.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names)
        {
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM \"" + name.Replace("\"", "\"\"") + "\"";
            counts[name] = (long)count.ExecuteScalar()!;
        }

        return counts;
    }

    private static string FormatStatisticsLine(string name, LocalDatabaseStatistics statistics)
    {
        var size = FormatBytes(statistics.FileBytes);
        var free = statistics.PageBytes > 0
            ? 100d * statistics.FreeBytes / statistics.PageBytes
            : 0;
        var journal = statistics.JournalBytes > 0
            ? string.Format(CultureInfo.CurrentCulture,
                AppStrings.Get("Parity.JournalSuffix", " · journal {0}"),
                FormatBytes(statistics.JournalBytes))
            : string.Empty;
        return string.Format(CultureInfo.CurrentCulture,
            AppStrings.Get("Parity.DatabaseStats", "{0}: {1} · {2:N0} rows · {3:0}% free{4}"),
            name, size, statistics.TotalRows, free, journal);
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_048_576 => (bytes / 1_048_576d).ToString("0.0", CultureInfo.CurrentCulture) + " MB",
        >= 1_024 => (bytes / 1_024d).ToString("0", CultureInfo.CurrentCulture) + " KB",
        _ => bytes.ToString(CultureInfo.CurrentCulture) + " B"
    };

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
    private async Task<SettingsActionResult> HandleAutomationRun(AutomationRunArgs args)
    {
        var snapshot = AutomationSnapshot();
        if (automation is null || automationRules is null || snapshot is null
            || session?.SelectedScope() is not { } scope || automationScope != scope)
        {
            return SettingsActionResult.Fail(
                "This rule cannot run for the selected car right now.");
        }

        var saved = automationRules.List()
            .FirstOrDefault(rule => string.Equals(rule.Id, args.Rule.Id, StringComparison.Ordinal));
        if (saved is null)
        {
            return SettingsActionResult.Fail(AppStrings.Get("Parity.ThisRuleIsNoLongerSaved", AppStrings.Get("Parity.ThisRuleIsNoLongerSaved2", "This rule is no longer saved.")));
        }

        if (!saved.Enabled)
        {
            return SettingsActionResult.Fail(AppStrings.Get("Parity.ThisRuleIsTurnedOff", AppStrings.Get("Parity.ThisRuleIsTurnedOff2", "This rule is turned off.")));
        }

        try
        {
            var at = DateTimeOffset.Now;
            var context = AutomationContextFor(snapshot);
            if (!snapshot.Authorized)
            {
                return SettingsActionResult.Fail(
                    AppStrings.Get("Parity.AllowAutomationsAndRemoteConsentMustBeOnWithACur", "Allow automations and remote consent must be on, with a current vehicle snapshot."));
            }

            if (saved.Kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport)
            {
                return saved.Kind == AutomationRuleKind.Broadcast
                    ? await RunBroadcastAsync(saved, context, at)
                    : RunRecurringReportCheck(saved, context, scope, at);
            }

            if (!SelectedAutomationSession.TargetsSelected(saved, scope))
            {
                return SettingsActionResult.Fail(
                    AppStrings.Get("Parity.SelectThisRuleSVehicleBeforeRunningIt", "Select this rule's vehicle before running it."));
            }

            // Run now is a genuine forced dispatch: it ignores only the trigger. Capability,
            // grant, consent, confirmation and command risk are still checked, and a refusal
            // names that real gate instead of claiming the trigger was not due.
            var result = await automation.RunNowAsync(saved, context, at);
            if (result.Sent)
            {
                return SettingsActionResult.Ok(AppStrings.Get("Parity.TheRuleRanNow", AppStrings.Get("Parity.TheRuleRanNow2", "The rule ran now.")));
            }

            var reason = string.IsNullOrWhiteSpace(result.Reason)
                ? AutomationHost.ReadinessReason(result.Readiness)
                : result.Reason;
            return SettingsActionResult.Fail(AppStrings.Get("Parity.TheRuleWasNotSent", "The rule was not sent: ") + reason);
        }
        catch (Exception exception)
        {
            StartupLog.Write("automation-run", exception);
            return SettingsActionResult.Fail("The rule could not be run.");
        }
    }

    private async Task<SettingsActionResult> RunBroadcastAsync(
        AutomationRule rule, AutomationContext context, DateTimeOffset at)
    {
        // Only cars the reader can see. Detached or hidden cars must not be contacted, and the
        // per-vehicle capability/grant entries in the snapshot decide each remaining target.
        var targets = providers?.Fleet.VisibleVehicles
            .Select(vehicle => AutomationTarget.Create(
                vehicle.Provider, vehicle.AccountId, vehicle.Vin))
            .ToArray() ?? [];
        if (targets.Length == 0)
        {
            return SettingsActionResult.Fail(AppStrings.Get("Parity.NoConnectedVehiclesAreAvailableForABroadcast", AppStrings.Get("Parity.NoConnectedVehiclesAreAvailableForABroadcast2", "No connected vehicles are available for a broadcast.")));
        }

        if (automation is null)
        {
            return SettingsActionResult.Fail(AppStrings.Get("Parity.BroadcastIsNotAvailableInThisBuild", AppStrings.Get("Parity.BroadcastIsNotAvailableInThisBuild2", "Broadcast is not available in this build.")));
        }

        var report = await automation.BroadcastAsync(rule, targets, context, at);
        var skipped = report.Skipped
            .Select(skip => AutomationHost.DescribeSkip(skip, PrivacyRedactionEnabled))
            .ToArray();
        if (report.SentCount > 0)
        {
            return SettingsActionResult.Ok(
                string.Format(CultureInfo.CurrentCulture,
                    Localized("Parity.BroadcastSent", "Broadcast sent to {0} of {1} vehicles."),
                    report.SentCount, targets.Length)
                + (skipped.Length > 0
                    ? string.Format(CultureInfo.CurrentCulture,
                        Localized("Parity.BroadcastSkipped", " Skipped: {0}"),
                        string.Join("; ", skipped))
                    : string.Empty));
        }

        var failed = report.Outcomes.FirstOrDefault(outcome => !outcome.Sent);
        var reason = report.Skipped.FirstOrDefault().Reason;
        if (string.IsNullOrWhiteSpace(reason))
        {
            reason = string.IsNullOrWhiteSpace(failed.Reason)
                ? failed.Status.ToString()
                : failed.Reason;
        }

        return SettingsActionResult.Fail(
            AppStrings.Get("Parity.TheBroadcastWasNotSent", "The broadcast was not sent.")
            + (reason is { Length: > 0 } ? " " + reason : string.Empty));
    }

    private SettingsActionResult RunRecurringReportCheck(
        AutomationRule rule, AutomationContext context, TripHistoryScope scope, DateTimeOffset at)
    {
        if (!rule.Target.IsEmpty
            && !string.Equals(rule.Target.Vin, scope.Vin, StringComparison.OrdinalIgnoreCase))
        {
            return SettingsActionResult.Fail(
                AppStrings.Get("Parity.SelectThisRuleSVehicleBeforeCheckingItsRecurring", "Select this rule's vehicle before checking its recurring report."));
        }

        if (!rule.AllowsVehicle(scope.Vin))
        {
            return SettingsActionResult.Fail(
                AppStrings.Get("Parity.ThisVehicleIsNotOptedInToThisRecurringReport", "This vehicle is not opted in to this recurring report."));
        }

        if (!PreferenceFlag(SettingsPreferences.MasterNotifications)
            || !PreferenceFlag(SettingsPreferences.NotifyDailySummary))
        {
            return SettingsActionResult.Fail(Localized("Parity.ReportNeedsNotifications",
                "Report banners use the Daily summary notification switch. Turn on notifications and the daily summary before checking this report."));
        }

        var due = RecurringReports.Due((AutomationRule[])[rule], context, at);
        if (due.Count == 0)
        {
            var today = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(at, context.HomeTimeZone ?? TimeZoneInfo.Local).DateTime);
            var end = RecurringReports.Window(today, rule.ReportCadence).End;
            return SettingsActionResult.Ok(string.Format(CultureInfo.CurrentCulture,
                Localized("Parity.ReportNotDue",
                    "The report is not due yet. The current {0} window ends {1}."),
                rule.ReportCadence.ToString().ToLowerInvariant(),
                end.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)));
        }

        if (notifications is null)
        {
            return SettingsActionResult.Fail(AppStrings.Get("Parity.NotificationsAreNotAvailableInThisBuild", AppStrings.Get("Parity.NotificationsAreNotAvailableInThisBuild2", "Notifications are not available in this build.")));
        }

        var occurrence = due[0];
        var report = BuildRecurringReportInput(scope, occurrence, at);
        var draft = RecurringReportNotice.Evaluate(occurrence, report, AppStrings.Get);
        if (draft is not { } notice)
        {
            return SettingsActionResult.Fail(string.Format(CultureInfo.CurrentCulture,
                Localized("Parity.ReportEmpty",
                    "The {0} report for {1} to {2} has no trips or charging sessions."),
                occurrence.Cadence.ToString().ToLowerInvariant(),
                occurrence.WindowStart.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture),
                occurrence.WindowEnd.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)));
        }

        var decision = notifications.Publish(notice);
        switch (RecurringReportNotice.DispositionOf(decision.Status))
        {
            case RecurringReportDisposition.Queued:
                // The publisher retries a quiet-hours banner on its own timer. The period is not
                // fired and this result must not claim the report was sent.
                return SettingsActionResult.Ok(string.Format(CultureInfo.CurrentCulture,
                    Localized("Parity.ReportQueued",
                        "Quiet hours are active. The {0} report for {1} to {2} is queued and is not marked as sent yet."),
                    occurrence.Cadence.ToString().ToLowerInvariant(),
                    occurrence.WindowStart.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture),
                    occurrence.WindowEnd.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)));
            case RecurringReportDisposition.Suppressed:
                return SettingsActionResult.Fail(
                    AppStrings.Get("Parity.TheReportWasSuppressedByTheNotificationSettingsF", "The report was suppressed by the notification settings for this vehicle."));
        }

        automationRules?.MarkFired(rule.Id, DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(at, context.HomeTimeZone ?? TimeZoneInfo.Local).DateTime));
        lastDailySummaryAttemptDay = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(at, context.HomeTimeZone ?? TimeZoneInfo.Local).DateTime);
        return SettingsActionResult.Ok(string.Format(CultureInfo.CurrentCulture,
            Localized("Parity.ReportSent", "The {0} report for {1} to {2} was sent."),
            occurrence.Cadence.ToString().ToLowerInvariant(),
            occurrence.WindowStart.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture),
            occurrence.WindowEnd.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)));
    }
}
