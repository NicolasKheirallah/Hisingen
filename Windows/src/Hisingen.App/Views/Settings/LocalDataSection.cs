using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

using Hisingen.App.Platform;
namespace Hisingen.App.Views.Settings;

/// <summary>
/// Local data controls. Database statistics and API-log rows are host-supplied and rendered as
/// unavailable when absent. Exports are produced by the host through HistoryExporter and written
/// here; every wipe needs a confirmation and a reported outcome, so no destructive action can be
/// triggered by a single tap or by a store that cannot answer.
/// </summary>
internal sealed class LocalDataSection : IDisposable
{
    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly Func<nint> windowHandle;
    private readonly TextBlock status;
    private readonly ComboBox exportDataset;
    private StackPanel? statisticsPanel;
    private StackPanel? apiLogPanel;
    private Button? cancelExport;
    private CancellationTokenSource? exportCancellation;

    public LocalDataSection(PreferencesStore preferences, SettingsServiceContext context, Func<nint> windowHandle)
    {
        this.preferences = preferences;
        this.context = context;
        this.windowHandle = windowHandle;
        status = Status();
        exportDataset = SettingsUi.Choice(
            SettingsUi.Loc("Settings.LocalData.ExportDataset", "Dataset"),
            DatasetOptions(),
            SettingsHistoryDataset.Trips);
        context.Changed += Refresh;

        Content = SettingsUi.Rows(
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.Stats", "Database"), "HisBodyTextStyle"),
            Statistics(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.ExportHistory", "Export history"), "HisBodyTextStyle"),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.ExportRecentTripsNote",
                "Choose one dataset. Recent trips use up to 3,000 rows; other datasets include every stored row for the selected vehicle. Precise locations are excluded."), "HisLabelTextStyle", muted: true),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.ExportDataset", "Dataset"), exportDataset),
            ExportButtons(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.Currency", "Ambiguous currencies"), "HisBodyTextStyle"),
            CurrencyRepair(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.ApiLog", "API log inspector"), "HisBodyTextStyle"),
            ApiLog(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.Wipe", "Erase data"), "HisBodyTextStyle"),
            WipeButtons(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.BackupHeading", "Backup"), "HisBodyTextStyle"),
            BackupButtons(),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.StoreCharging", "Store charging history"),
                Toggle(SettingsPreferences.StoreChargingHistory,
                    SettingsUi.Loc("Settings.LocalData.StoreCharging", "Store charging history")),
                SettingsUi.Loc("Settings.LocalData.StoreChargingNote",
                    "Off means new sessions are not added to the local database.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.StoreLocation", "Store trip locations"),
                Toggle(SettingsPreferences.PersistLocationHistory,
                    SettingsUi.Loc("Settings.LocalData.StoreLocation", "Store trip locations")),
                SettingsUi.Loc("Settings.LocalData.StoreLocationNote",
                    "Off by default. Turning this on saves where trips and parking readings happened; clearing the location data below also turns it off.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.EraseOnSignOut", "Erase local data on sign-out"),
                EraseOnSignOutToggle(),
                SettingsUi.Loc("Settings.LocalData.EraseOnSignOutNote",
                    "Also erase the saved history of the account you sign out of.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.Retention", "Keep history for"),
                Retention(),
                SettingsUi.Loc("Settings.LocalData.RetentionNote",
                    "Applies immediately. Samples outside the new window are pruned on the next pass.")),
            status);
    }

    public event EventHandler<DataWipeArgs>? WipeRequested;
    public event EventHandler<BackupActionArgs>? BackupActionRequested;

    /// <summary>Raised after a privacy switch changes so the host can re-project live state.</summary>
    public event Action? Saved;

    public event EventHandler<HistoryExportArgs>? ExportRequested;

    public UIElement Content { get; }

    public void Dispose() => context.Changed -= Refresh;

    private static TextBlock Status()
    {
        var block = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(block, AutomationLiveSetting.Polite);
        return block;
    }

    private void Refresh()
    {
        status.Text = string.Empty;
        RenderStatistics();
        RenderApiLog();
    }

    private UIElement Statistics()
    {
        var panel = new StackPanel { Spacing = 8 };
        statisticsPanel = new StackPanel { Spacing = 4 };
        panel.Children.Add(statisticsPanel);

        var refresh = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.RefreshStats", "Refresh statistics"),
            SettingsUi.Loc("Settings.LocalData.RefreshStatsHelp",
                "Re-reads row counts, file sizes and free space from each local database."));
        var vacuum = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.Vacuum", "Compact databases…"),
            SettingsUi.Loc("Settings.LocalData.VacuumHelp",
                "Rebuilds every local SQLite file and truncates its journal. No history is deleted."));
        var checkpoint = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.Checkpoint", "Checkpoint journals…"),
            SettingsUi.Loc("Settings.LocalData.CheckpointHelp",
                "Moves write-ahead journal rows into the main database files and truncates the journals."));
        Button[] actions = [refresh, vacuum, checkpoint];
        refresh.Click += (_, _) =>
        {
            RenderStatistics();
            status.Text = SettingsUi.Loc("Settings.LocalData.StatsRefreshed",
                "Database statistics refreshed.");
        };
        vacuum.Click += (_, _) => AsyncFaults.FireAndForget("run-maintenance", () => RunMaintenanceAsync(
            SettingsBackupAction.Vacuum, actions));
        checkpoint.Click += (_, _) => AsyncFaults.FireAndForget("run-maintenance", () => RunMaintenanceAsync(
            SettingsBackupAction.Checkpoint, actions));

        var buttons = new NowWrapPanel { Children = { refresh, vacuum, checkpoint } };
        panel.Children.Add(buttons);
        RenderStatistics();
        return panel;
    }

    private void RenderStatistics()
    {
        if (statisticsPanel is null)
        {
            return;
        }

        statisticsPanel.Children.Clear();
        IReadOnlyList<string> lines;
        try
        {
            lines = context.DatabaseStatisticsSource?.Invoke() ?? context.DatabaseStatistics;
        }
        catch (Exception)
        {
            lines = [];
        }

        if (lines.Count == 0)
        {
            statisticsPanel.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.LocalData.NoStats",
                    "Database statistics are not available in this build."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var line in lines)
        {
            statisticsPanel.Children.Add(SettingsUi.Label(line, "HisLabelTextStyle"));
        }
    }

    private async Task RunMaintenanceAsync(
        SettingsBackupAction action, IReadOnlyList<Button> actions)
    {
        if (BackupActionRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.LocalData.MaintenanceUnavailable",
                "Database maintenance is not available in this build.");
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var button in actions)
        {
            button.IsEnabled = false;
        }

        try
        {
            BackupActionRequested.Invoke(this, new BackupActionArgs
            {
                Action = action,
                Path = string.Empty,
                Completion = completion
            });
            var result = await SettingsUi.AwaitResult(completion, message => status.Text = message);
            status.Text = result.Message;
            if (result.Succeeded)
            {
                RenderStatistics();
            }
        }
        finally
        {
            foreach (var button in actions)
            {
                button.IsEnabled = true;
            }
        }
    }

    /// <summary>
    /// The redacted request ring. A line carries method, path, status and duration only; the
    /// per-vehicle erase matches the opaque tags recorded beside it, never a VIN on screen.
    /// </summary>
    private UIElement ApiLog()
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.LocalData.ApiLogNote",
                "Only redacted lines are shown. Tokens, addresses and coordinates never appear here."),
            "HisLabelTextStyle", muted: true));
        apiLogPanel = new StackPanel { Spacing = 2 };
        panel.Children.Add(apiLogPanel);

        var clear = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.ClearApiLog", "Clear API log"),
            SettingsUi.Loc("Settings.LocalData.ClearApiLogHelp",
                "Removes every recorded request line from this session."));
        clear.Click += (_, _) =>
        {
            if (ApiRequestLog.Current is not { } log)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.ApiLogUnavailable",
                    "The API log is not available in this build.");
                return;
            }

            log.Clear();
            RenderApiLog();
            status.Text = SettingsUi.Loc("Settings.LocalData.ApiLogCleared", "API log cleared.");
        };

        var eraseVehicle = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.EraseVehicleApiLog", "Erase this vehicle's API log"),
            SettingsUi.Loc("Settings.LocalData.EraseVehicleApiLogHelp",
                "Removes only the request lines that named the selected vehicle."));
        eraseVehicle.Click += (_, _) =>
        {
            if (context.SelectedScope?.Invoke() is not { } selected)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.SelectVehicle", "Select a vehicle first.");
                return;
            }

            if (ApiRequestLog.Current is not { } log)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.ApiLogUnavailable",
                    "The API log is not available in this build.");
                return;
            }

            var removed = log.EraseVehicle(selected.Vin);
            RenderApiLog();
            status.Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.LocalData.EraseVehicleApiLogDone",
                    "Removed {0} API log entries for this vehicle."),
                removed);
        };

        var refresh = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.RefreshApiLog", "Refresh API log"),
            SettingsUi.Loc("Settings.LocalData.RefreshApiLogHelp",
                "Shows the request lines recorded since this panel opened."));
        refresh.Click += (_, _) => RenderApiLog();

        var buttons = new NowWrapPanel();
        buttons.Children.Add(refresh);
        buttons.Children.Add(clear);
        buttons.Children.Add(eraseVehicle);
        panel.Children.Add(buttons);
        RenderApiLog();
        return panel;
    }

    private void RenderApiLog()
    {
        if (apiLogPanel is null)
        {
            return;
        }

        apiLogPanel.Children.Clear();
        var lines = ApiRequestLog.Current?.Lines ?? context.ApiLogEntries;
        if (lines.Count == 0)
        {
            apiLogPanel.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.LocalData.NoApiLog", "No API log entries are available."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var line in lines.TakeLast(50))
        {
            apiLogPanel.Children.Add(SettingsUi.Label(line, "HisLabelTextStyle"));
        }
    }

    private UIElement CurrencyRepair()
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.LocalData.CurrencyNote",
                "Older charging sessions may only say “kr”. Choose the months and the currency they were paid in. Amounts are not changed."),
            "HisLabelTextStyle", muted: true));
        var months = new StackPanel { Spacing = 2 };
        var currency = new ComboBox
        {
            PlaceholderText = SettingsUi.Loc("Settings.LocalData.CurrencyChoose", "Choose a currency"),
            ItemsSource = VehicleHistoryStore.KronaCurrencies
        };
        AutomationProperties.SetName(currency,
            SettingsUi.Loc("Settings.LocalData.CurrencyChoose", "Choose a currency"));
        var preview = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.CurrencyPreview", "Find “kr” sessions"),
            SettingsUi.Loc("Settings.LocalData.CurrencyPreviewHelp", "Lists the affected months without changing anything."));
        var apply = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.CurrencyApply", "Set currency"),
            SettingsUi.Loc("Settings.LocalData.CurrencyApplyHelp", "Sets the chosen currency on the selected months."));
        var undo = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.CurrencyUndo", "Undo last repair"),
            SettingsUi.Loc("Settings.LocalData.CurrencyUndoHelp", "Restores “kr” on the sessions from the latest repair."));
        apply.IsEnabled = false;
        undo.IsEnabled = false;
        // The preview belongs to one vehicle; a later selection must preview again.
        TripHistoryScope? previewed = null;

        string[] Selected() => months.Children.OfType<CheckBox>()
            .Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToArray();
        void Enable() => apply.IsEnabled = currency.SelectedItem is string && Selected().Length > 0;

        void Render(TripHistoryScope scope)
        {
            months.Children.Clear();
            previewed = scope;
            if (context.CurrencyRepairStore?.Invoke() is not { } store)
            {
                return;
            }

            var result = store.PreviewLegacyCurrency(scope);
            foreach (var period in result.Periods)
            {
                var box = new CheckBox
                {
                    Tag = period.Period,
                    Content = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                        SettingsUi.Loc("Settings.LocalData.CurrencyMonth", "{0}: {1} sessions, {2:N2} kr"),
                        period.Period, period.Sessions, period.Cost)
                };
                box.Checked += (_, _) => Enable();
                box.Unchecked += (_, _) => Enable();
                months.Children.Add(box);
            }

            months.Children.Add(SettingsUi.Label(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.LocalData.CurrencyUnknown",
                    "Sessions with a cost and no currency, left unchanged: {0}"), result.UnknownSessions),
                "HisLabelTextStyle", muted: true));
            undo.IsEnabled = result.CanUndo;
            Enable();
        }

        void Run(Func<VehicleHistoryStore, TripHistoryScope, int?> action)
        {
            if (context.SelectedScope?.Invoke() is not { } scope)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.SelectVehicle", "Select a vehicle first.");
                return;
            }

            if (context.CurrencyRepairStore?.Invoke() is not { } store)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.CurrencyUnavailable",
                    "Saved history is not available.");
                return;
            }

            try
            {
                var changed = action(store, scope);
                Render(scope);
                if (changed is { } count)
                {
                    status.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                        SettingsUi.Loc("Settings.LocalData.CurrencyDone", "Updated {0} sessions."), count);
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("settings-currency-repair", exception);
                status.Text = SettingsUi.Loc("Settings.LocalData.CurrencyFailed",
                    "The currencies could not be updated.");
            }
        }

        currency.SelectionChanged += (_, _) => Enable();
        preview.Click += (_, _) => Run((_, _) => null);
        apply.Click += (_, _) => Run((store, scope) =>
            scope == previewed && currency.SelectedItem is string code
                ? store.RepairLegacyCurrency(scope, Selected(), code)
                : null);
        undo.Click += (_, _) => Run((store, scope) =>
            scope == previewed ? store.UndoLegacyCurrencyRepair(scope) : null);

        var buttons = new NowWrapPanel { Children = { preview, currency, apply, undo } };
        panel.Children.Add(months);
        panel.Children.Add(buttons);
        return panel;
    }

    private UIElement ExportButtons()
    {
        var csv = SettingsUi.Button("CSV…", SettingsUi.Loc("Settings.LocalData.ExportCsvHelp",
            "Export the selected dataset as CSV."));
        var json = SettingsUi.Button("JSON…", SettingsUi.Loc("Settings.LocalData.ExportJsonHelp",
            "Export the selected dataset as JSON."));
        Button[] actions = [csv, json];
        csv.Click += (_, _) => AsyncFaults.FireAndForget("export", () => ExportAsync(HistoryExportFormat.Csv, actions));
        json.Click += (_, _) => AsyncFaults.FireAndForget("export", () => ExportAsync(HistoryExportFormat.Json, actions));
        cancelExport = SettingsUi.Button(
            SettingsUi.Loc("Settings.LocalData.CancelExport", "Cancel export"),
            SettingsUi.Loc("Settings.LocalData.CancelExportHelp",
                "Stops the running export and removes the unfinished file."));
        cancelExport.Visibility = Visibility.Collapsed;
        cancelExport.Click += (_, _) => exportCancellation?.Cancel();
        var buttons = new NowWrapPanel();
        buttons.Children.Add(csv);
        buttons.Children.Add(json);
        buttons.Children.Add(cancelExport);
        return buttons;
    }

    private static (string Label, SettingsHistoryDataset Value)[] DatasetOptions() =>
    [
        (SettingsUi.Loc("Settings.LocalData.Dataset.Trips", "Recent trips"), SettingsHistoryDataset.Trips),
        (SettingsUi.Loc("Settings.LocalData.Dataset.ChargingSessions", "Charging sessions"), SettingsHistoryDataset.ChargingSessions),
        (SettingsUi.Loc("Settings.LocalData.Dataset.Telemetry", "Telemetry"), SettingsHistoryDataset.Telemetry),
        (SettingsUi.Loc("Settings.LocalData.Dataset.ChargingSamples", "Charging samples"), SettingsHistoryDataset.ChargingSamples),
        (SettingsUi.Loc("Settings.LocalData.Dataset.BatteryHealth", "Battery health"), SettingsHistoryDataset.BatteryHealth),
        (SettingsUi.Loc("Settings.LocalData.Dataset.AirQuality", "Air quality"), SettingsHistoryDataset.AirQuality),
        (SettingsUi.Loc("Settings.LocalData.Dataset.TyrePressure", "Tyre pressure"), SettingsHistoryDataset.TyrePressure),
        (SettingsUi.Loc("Settings.LocalData.Dataset.Warnings", "Warnings"), SettingsHistoryDataset.Warnings),
        (SettingsUi.Loc("Settings.LocalData.Dataset.Connectivity", "Connectivity"), SettingsHistoryDataset.Connectivity),
        (SettingsUi.Loc("Settings.LocalData.Dataset.CabinClimate", "Cabin climate"), SettingsHistoryDataset.CabinClimate),
        (SettingsUi.Loc("Settings.LocalData.Dataset.Fuel", "Fuel"), SettingsHistoryDataset.Fuel),
        (SettingsUi.Loc("Settings.LocalData.Dataset.Maintenance", "Maintenance"), SettingsHistoryDataset.Maintenance),
        (SettingsUi.Loc("Settings.LocalData.Dataset.Activity", "Activity"), SettingsHistoryDataset.Activity)
    ];

    private async Task ExportAsync(
        HistoryExportFormat format,
        IReadOnlyList<Button> actions)
    {
        if (ExportRequested is null || windowHandle() == 0)
        {
            status.Text = SettingsUi.Loc("Settings.LocalData.ExportUnavailable",
                "History export is not available in this build.");
            return;
        }

        var scope = context.SelectedScope?.Invoke();
        if (scope is null)
        {
            status.Text = SettingsUi.Loc("Settings.LocalData.SelectVehicle", "Select a vehicle first.");
            return;
        }

        var dataset = SettingsUi.Selected<SettingsHistoryDataset>(exportDataset);
        foreach (var action in actions)
        {
            action.IsEnabled = false;
        }

        try
        {
            // The file is chosen first so the host can stream into it instead of returning
            // the whole document.
            var picker = new FileSavePicker { SuggestedFileName = DatasetFileStem(dataset) };
            picker.FileTypeChoices.Add(format == HistoryExportFormat.Csv ? "CSV" : "JSON",
                new List<string> { format == HistoryExportFormat.Csv ? ".csv" : ".json" });
            InitializeWithWindow.Initialize(picker, windowHandle());
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            using var cancellation = new CancellationTokenSource();
            var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            exportCancellation = cancellation;
            cancelExport!.Visibility = Visibility.Visible;
            string? written = null;
            try
            {
                ExportRequested.Invoke(this, new HistoryExportArgs
                {
                    Format = format,
                    Dataset = dataset,
                    IncludePreciseLocation = false,
                    Scope = scope,
                    DestinationPath = file.Path,
                    CancellationToken = cancellation.Token,
                    Completion = completion
                });
                written = await SettingsUi.AwaitNullable(completion, message => status.Text = message);
                status.Text = written == file.Path
                    ? SettingsUi.Loc("Settings.LocalData.ExportDone", "History exported.")
                    : cancellation.IsCancellationRequested
                        ? SettingsUi.Loc("Settings.LocalData.ExportCancelled", "The export was cancelled.")
                        : SettingsUi.Loc("Settings.LocalData.ExportNoData",
                            "No history was available to export.");
            }
            finally
            {
                exportCancellation = null;
                cancelExport.Visibility = Visibility.Collapsed;
                // The picker creates an empty file; do not leave it behind when nothing was written.
                if (written != file.Path && new FileInfo(file.Path) is { Exists: true, Length: 0 } empty)
                {
                    empty.Delete();
                }
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-history-export-save", exception);
            status.Text = SettingsUi.Loc("Settings.LocalData.ExportFailed", "History could not be exported.");
        }
        finally
        {
            foreach (var action in actions)
            {
                action.IsEnabled = true;
            }
        }
    }

    private static string DatasetFileStem(SettingsHistoryDataset dataset) => dataset switch
    {
        SettingsHistoryDataset.Trips => "hisingen-trips",
        SettingsHistoryDataset.ChargingSessions => "hisingen-charging-sessions",
        SettingsHistoryDataset.Telemetry => "hisingen-telemetry",
        SettingsHistoryDataset.ChargingSamples => "hisingen-charging-samples",
        SettingsHistoryDataset.BatteryHealth => "hisingen-battery-health",
        SettingsHistoryDataset.AirQuality => "hisingen-air-quality",
        SettingsHistoryDataset.TyrePressure => "hisingen-tyre-pressure",
        SettingsHistoryDataset.Warnings => "hisingen-warnings",
        SettingsHistoryDataset.Connectivity => "hisingen-connectivity",
        SettingsHistoryDataset.CabinClimate => "hisingen-cabin-climate",
        SettingsHistoryDataset.Fuel => "hisingen-fuel",
        SettingsHistoryDataset.Maintenance => "hisingen-maintenance",
        _ => "hisingen-activity"
    };

    private UIElement WipeButtons()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(WipeButton(
            SettingsUi.Loc("Settings.LocalData.EraseVehicleHistory", "Erase this vehicle's history…"),
            SettingsDataWipeScope.Vehicle));
        panel.Children.Add(WipeButton(
            SettingsUi.Loc("Settings.LocalData.EraseSelectedAccount", "Erase this account’s history…"),
            SettingsDataWipeScope.Account));
        panel.Children.Add(WipeButton(
            SettingsUi.Loc("Settings.LocalData.ClearLocations", "Clear all saved locations…"),
            SettingsDataWipeScope.LocationEverywhere));
        panel.Children.Add(WipeButton(
            SettingsUi.Loc("Settings.LocalData.PruneDerived", "Prune derived history…"),
            SettingsDataWipeScope.DerivedOnly));
        panel.Children.Add(WipeButton(
            SettingsUi.Loc("Settings.LocalData.EraseEverything", "Erase all local vehicle data…"),
            SettingsDataWipeScope.Everything));
        return panel;
    }

    private UIElement BackupButtons()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(BackupButton(
            SettingsUi.Loc("Settings.LocalData.ExportBackup", "Export database backup…"),
            SettingsBackupAction.ExportLocalBackup, save: true));
        panel.Children.Add(BackupButton(
            SettingsUi.Loc("Settings.LocalData.RestoreBackup", "Restore database backup…"),
            SettingsBackupAction.RestoreLocalBackup, save: false));
        panel.Children.Add(BackupButton(
            SettingsUi.Loc("Settings.LocalData.ImportMac", "Import a macOS history backup…"),
            SettingsBackupAction.ImportMacHistory, save: false));
        return panel;
    }

    private Button BackupButton(string caption, SettingsBackupAction action, bool save)
    {
        var button = SettingsUi.Button(
            caption,
            SettingsUi.Loc("Settings.LocalData.BackupHelp",
                "Asks for confirmation before replacing any local data."));
        button.Click += (_, _) => AsyncFaults.FireAndForget("backup-action", async () =>
        {
            // Disabled before the picker opens so a second click cannot stack another picker.
            button.IsEnabled = false;
            try
            {
                var path = save ? await PickBackupDestinationAsync(caption) : await PickBackupSourceAsync(caption);
                if (path is null)
                {
                    return;
                }

                if (action != SettingsBackupAction.ExportLocalBackup
                    && !await ConfirmBackupAsync(caption, action))
                {
                    return;
                }

                if (BackupActionRequested is null)
                {
                    status.Text = SettingsUi.Loc("Settings.LocalData.MaintenanceUnavailable",
                        "Database maintenance is not available in this build.");
                    return;
                }

                var completion = new TaskCompletionSource<SettingsActionResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                BackupActionRequested.Invoke(this, new BackupActionArgs
                {
                    Action = action,
                    Path = path,
                    Completion = completion
                });
                var result = await SettingsUi.AwaitResult(completion, message => status.Text = message);
                status.Text = result.Message;
            }
            finally
            {
                button.IsEnabled = true;
            }
        });
        return button;
    }

    private async Task<string?> PickBackupDestinationAsync(string caption)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = "hisingen-local-backup",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add(SettingsUi.Loc("Settings.LocalData.BackupFileType", "Hisingen backup"),
                new List<string> { ".zip" });
            InitializeWithWindow.Initialize(picker, windowHandle());
            var file = await picker.PickSaveFileAsync();
            return string.IsNullOrWhiteSpace(file?.Path) ? null : file.Path;
        }
        catch (Exception)
        {
            status.Text = SettingsUi.Loc("Settings.LocalData.BackupPickerFailed",
                "The file picker could not be opened.");
            return null;
        }
    }

    private async Task<string?> PickBackupSourceAsync(string caption)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".json");
            // Raw macOS SQLite files and SQLite databases are selectable so the host can explain
            // why they are not imported instead of silently refusing the picker.
            picker.FileTypeFilter.Add(".sqlite3");
            picker.FileTypeFilter.Add(".db");
            InitializeWithWindow.Initialize(picker, windowHandle());
            var file = await picker.PickSingleFileAsync();
            return string.IsNullOrWhiteSpace(file?.Path) ? null : file.Path;
        }
        catch (Exception)
        {
            status.Text = SettingsUi.Loc("Settings.LocalData.BackupPickerFailed",
                "The file picker could not be opened.");
            return null;
        }
    }

    private async Task<bool> ConfirmBackupAsync(string caption, SettingsBackupAction action)
    {
        try
        {
            var message = action == SettingsBackupAction.ImportMacHistory
                ? SettingsUi.Loc("Settings.LocalData.ImportMacConfirm",
                    "Import sessions, telemetry and charging samples from a macOS backup? Existing history is kept and duplicate session ids are skipped.")
                : SettingsUi.Loc("Settings.LocalData.RestoreBackupConfirm",
                    "Replace the local databases with the backup? A pre-restore copy of each file is kept beside it.");
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = caption,
                Content = SettingsUi.Label(message),
                PrimaryButtonText = SettingsUi.Loc("Settings.Common.Continue", "Continue"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private Button WipeButton(string caption, SettingsDataWipeScope scope)
    {
        var button = SettingsUi.Button(
            caption, SettingsUi.Loc("Settings.LocalData.WipeHelp", "Asks for confirmation before erasing anything."));
        if (scope == SettingsDataWipeScope.Account
            && context.SelectedScope?.Invoke() is { } account)
        {
            AutomationProperties.SetName(
                button,
                caption + ": " + SettingsUi.AccountDisplayName(
                    preferences, account.Provider, account.AccountId));
        }

        button.Click += (_, _) => AsyncFaults.FireAndForget("wipe-data", async () =>
        {
            if (!button.IsEnabled)
            {
                return;
            }

            var needsSelection = scope is SettingsDataWipeScope.Vehicle or SettingsDataWipeScope.Account;
            var selected = context.SelectedScope?.Invoke();
            if (needsSelection && selected is null)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.SelectVehicle", "Select a vehicle first.");
                return;
            }

            if (!await ConfirmAsync(caption, scope, selected))
            {
                return;
            }

            if (WipeRequested is null)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.WipeUnavailable",
                    "Erasing data is not available in this build.");
                return;
            }

            var completion = new TaskCompletionSource<SettingsActionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (needsSelection && context.SelectedScope?.Invoke() != selected)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.VehicleChanged", "The selected vehicle changed; nothing was erased.");
                return;
            }
            button.IsEnabled = false;
            try
            {
                WipeRequested.Invoke(this, new DataWipeArgs
                {
                    Scope = scope,
                    Vin = selected?.Vin ?? string.Empty,
                    Provider = selected?.Provider ?? string.Empty,
                    AccountId = selected?.AccountId ?? string.Empty,
                    Completion = completion
                });
                status.Text = (await SettingsUi.AwaitResult(
                    completion, message => status.Text = message)).Message;
            }
            finally
            {
                button.IsEnabled = true;
            }
        });
        return button;
    }

    private async Task<bool> ConfirmAsync(string caption, SettingsDataWipeScope scope, TripHistoryScope? selected)
    {
        try
        {
            var vin = selected?.Vin ?? string.Empty;
            var message = scope switch
            {
                SettingsDataWipeScope.Account => string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    SettingsUi.Loc(
                        "Settings.LocalData.AccountConfirm",
                        "Erase local history for all vehicles in {0} ({1})? This cannot be undone."),
                    selected?.Provider,
                    AccountConfirmationDiscriminator(selected)),
                SettingsDataWipeScope.LocationEverywhere => SettingsUi.Loc("Settings.LocalData.LocationsConfirm",
                    "Clear saved location data from all local histories and turn off location history? This cannot be undone."),
                SettingsDataWipeScope.DerivedOnly => SettingsUi.Loc("Settings.LocalData.PruneConfirm",
                    "Delete charging and consumption samples older than your retention setting? This cannot be undone."),
                SettingsDataWipeScope.Everything => SettingsUi.Loc("Settings.LocalData.EverythingConfirm",
                    "Erase saved history, cached car images, command receipts, logs, every per-vehicle setting and the sign-in browser profile on this PC? Connected accounts are kept. This cannot be undone."),
                _ => string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    SettingsUi.Loc("Settings.LocalData.WipeHistoryConfirm", "Erase saved history for the vehicle ending {0}? This cannot be undone."),
                    vin.Length > 4 ? vin[^4..] : vin)
            };
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = caption,
                Content = SettingsUi.Label(message),
                PrimaryButtonText = SettingsUi.Loc("Settings.LocalData.Erase", "Erase"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string AccountConfirmationDiscriminator(TripHistoryScope? scope)
    {
        if (scope is not { } selected)
        {
            return string.Empty;
        }

        return preferences.Get(PreferenceKeys.PrivacyRedactionEnabled)
            ? SettingsUi.Loc("Settings.Account.HiddenIdentifier", "Connected account")
                + " · " + FunctionalUxPresentation.RedactedAccountDiscriminator(
                    selected.Provider, selected.AccountId)
            : selected.AccountId;
    }

    private ToggleSwitch Toggle(PreferenceDescriptor<bool> descriptor, string label)
    {
        var toggle = SettingsUi.Toggle(label, preferences.Get(descriptor));
        toggle.Toggled += (_, _) =>
        {
            preferences.Set(descriptor, toggle.IsOn);
            Saved?.Invoke();
        };
        return toggle;
    }

    /// <summary>The renamed key keeps the legacy spelling in step for host code not yet moved.</summary>
    private ToggleSwitch EraseOnSignOutToggle()
    {
        var label = SettingsUi.Loc("Settings.LocalData.EraseOnSignOut", "Erase local data on sign-out");
        var toggle = SettingsUi.Toggle(
            label, SettingsParityPreferences.ReadEraseHistoryOnSignOut(preferences));
        toggle.Toggled += (_, _) =>
        {
            SettingsParityPreferences.WriteEraseHistoryOnSignOut(preferences, toggle.IsOn);
            Saved?.Invoke();
        };
        return toggle;
    }

    private ComboBox Retention()
    {
        var options = SettingsBindings.RetentionChoices
            .Select(days => (string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.LocalData.RetentionDays", "{0} days"), days), days))
            .ToList();
        var combo = SettingsUi.Choice(
            SettingsUi.Loc("Settings.LocalData.Retention", "Keep history for"), options,
            SettingsBindings.NormalizeRetentionDays(
                preferences.Get(PreferenceKeys.HistorySampleRetentionDays)));
        combo.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<int>(combo) is { } days)
            {
                preferences.Set(PreferenceKeys.HistorySampleRetentionDays, days);
                Saved?.Invoke();
            }
        };
        return combo;
    }
}
