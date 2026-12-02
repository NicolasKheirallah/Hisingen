using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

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

    public LocalDataSection(PreferencesStore preferences, SettingsServiceContext context, Func<nint> windowHandle)
    {
        this.preferences = preferences;
        this.context = context;
        this.windowHandle = windowHandle;
        status = Status();
        context.Changed += Refresh;

        Content = SettingsUi.Rows(
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.Stats", "Database"), "HisBodyTextStyle"),
            Statistics(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.ExportRecentTrips", "Export recent trips"), "HisBodyTextStyle"),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.ExportRecentTripsNote", "Uses up to 12,000 recent readings and 3,000 trips for the selected vehicle; older trips may be missing. Precise locations are excluded."), "HisLabelTextStyle", muted: true),
            ExportButtons(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.ApiLog", "API log inspector"), "HisBodyTextStyle"),
            ApiLog(),
            SettingsUi.Label(SettingsUi.Loc("Settings.LocalData.Wipe", "Erase data"), "HisBodyTextStyle"),
            WipeButtons(),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.StoreCharging", "Store charging history"),
                Toggle(SettingsPreferences.StoreChargingHistory,
                    SettingsUi.Loc("Settings.LocalData.StoreCharging", "Store charging history")),
                SettingsUi.Loc("Settings.LocalData.StoreChargingNote",
                    "Off means new sessions are not added to the local database.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.EraseOnSignOut", "Erase local data on sign-out"),
                Toggle(SettingsPreferences.EraseOnSignOut,
                    SettingsUi.Loc("Settings.LocalData.EraseOnSignOut", "Erase local data on sign-out")),
                SettingsUi.Loc("Settings.LocalData.EraseOnSignOutNote",
                    "Also erase the saved history of the account you sign out of.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.LocalData.Retention", "Keep history for"),
                Retention(),
                SettingsUi.Loc("Settings.Note.TakesEffectOnStart", "Takes effect the next time Hisingen starts.")),
            status);
    }

    public event EventHandler<DataWipeArgs>? WipeRequested;

    public event EventHandler<HistoryExportArgs>? ExportRequested;

    public UIElement Content { get; }

    public void Dispose() => context.Changed -= Refresh;

    private static TextBlock Status()
    {
        var block = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(block, AutomationLiveSetting.Polite);
        return block;
    }

    private void Refresh() => status.Text = string.Empty;

    private UIElement Statistics()
    {
        var panel = new StackPanel { Spacing = 6 };
        if (context.DatabaseStatistics.Count == 0)
        {
            panel.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.LocalData.NoStats",
                    "Database statistics are not available in this build."),
                "HisLabelTextStyle", muted: true));
            return panel;
        }

        foreach (var line in context.DatabaseStatistics)
        {
            panel.Children.Add(SettingsUi.Label(line, "HisLabelTextStyle"));
        }

        return panel;
    }

    private UIElement ApiLog()
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.LocalData.ApiLogNote",
                "Only redacted lines are shown. Tokens, addresses and coordinates never appear here."),
            "HisLabelTextStyle", muted: true));
        if (context.ApiLogEntries.Count == 0)
        {
            panel.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.LocalData.NoApiLog", "No API log entries are available."),
                "HisLabelTextStyle", muted: true));
            return panel;
        }

        foreach (var line in context.ApiLogEntries.TakeLast(50))
        {
            panel.Children.Add(SettingsUi.Label(line, "HisLabelTextStyle"));
        }

        return panel;
    }

    private UIElement ExportButtons()
    {
        var csv = SettingsUi.Button("CSV…", SettingsUi.Loc("Settings.LocalData.ExportCsvHelp",
            "Export the available history rows as CSV."));
        var json = SettingsUi.Button("JSON…", SettingsUi.Loc("Settings.LocalData.ExportJsonHelp",
            "Export the available history rows as JSON."));
        Button[] actions = [csv, json];
        csv.Click += (_, _) => _ = ExportAsync(HistoryExportFormat.Csv, actions);
        json.Click += (_, _) => _ = ExportAsync(HistoryExportFormat.Json, actions);
        var buttons = new NowWrapPanel();
        buttons.Children.Add(csv);
        buttons.Children.Add(json);
        return buttons;
    }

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

        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var action in actions)
        {
            action.IsEnabled = false;
        }

        try
        {
            ExportRequested.Invoke(this, new HistoryExportArgs
            {
                Format = format,
                IncludePreciseLocation = false,
                Scope = scope,
                Completion = completion
            });
            var content = await SettingsUi.AwaitNullable(
                completion, message => status.Text = message);
            if (content is null)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.ExportNoData",
                    "No history was available to export.");
                return;
            }

            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "hisingen-history" };
                picker.FileTypeChoices.Add(format == HistoryExportFormat.Csv ? "CSV" : "JSON",
                    new List<string> { format == HistoryExportFormat.Csv ? ".csv" : ".json" });
                InitializeWithWindow.Initialize(picker, windowHandle());
                var file = await picker.PickSaveFileAsync();
                if (file is not null)
                {
                    await Windows.Storage.FileIO.WriteTextAsync(file, content);
                    status.Text = SettingsUi.Loc("Settings.LocalData.ExportDone", "History exported.");
                }
            }
            catch (Exception)
            {
                status.Text = SettingsUi.Loc("Settings.LocalData.ExportFailed", "History could not be exported.");
            }
        }
        finally
        {
            foreach (var action in actions)
            {
                action.IsEnabled = true;
            }
        }
    }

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
        return panel;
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

        button.Click += async (_, _) =>
        {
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
            WipeRequested.Invoke(this, new DataWipeArgs
            {
                Scope = scope,
                Vin = selected?.Vin ?? string.Empty,
                Provider = selected?.Provider ?? string.Empty,
                AccountId = selected?.AccountId ?? string.Empty,
                Completion = completion
            });
            button.IsEnabled = false;
            try
            {
                status.Text = (await SettingsUi.AwaitResult(
                    completion, message => status.Text = message)).Message;
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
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
                _ => string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    SettingsUi.Loc("Settings.LocalData.WipeHistoryConfirm", "Erase saved history for the vehicle ending {0}? This cannot be undone."),
                    vin.Length > 4 ? vin[^4..] : vin)
            };
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                Title = caption,
                Content = SettingsUi.Label(message),
                PrimaryButtonText = SettingsUi.Loc("Settings.LocalData.Erase", "Erase"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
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
        toggle.Toggled += (_, _) => preferences.Set(descriptor, toggle.IsOn);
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
            }
        };
        return combo;
    }
}
