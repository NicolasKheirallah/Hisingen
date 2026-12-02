using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    private bool trayLocationDialogOpen;

    internal IReadOnlyList<TrayAccessibilityActionDescriptor> BuildTrayAccessibilityActions(App app, Action refresh)
    {
        var actions = new List<TrayAccessibilityActionDescriptor>
        {
            new(nameof(RefreshRequested), Localized("RefreshHisingen", "Refresh"), refresh)
        };
        if (session?.SelectedScope() is not { } scope || lastNowSnapshot?.IsSignedIn != true
            || lastNowSnapshot.SelectedCarId != VehicleId(scope))
        {
            return actions;
        }

        var rows = BuildTrayCommandModel().AllCommands.ToArray();
        foreach (var row in rows.Where(row => row.Command is
            CommandCase.Lock or CommandCase.Unlock or CommandCase.StartClimate or CommandCase.StopClimate))
        {
            actions.Add(TrayCommandAction(row, scope, row.Command.ToString()));
        }

        if (surfaceTabs.ContainsKey(ViewSurface.Plan))
        {
            actions.Add(new(nameof(ViewSurface.Plan), Localized("PlanSchedulesHeading.Text", "Schedules"),
                () => OpenTraySchedules(app, scope)));
            actions.AddRange(app.TrayTimerActions(scope));
        }

        foreach (var row in rows.Where(row => row.Command is
            CommandCase.ScheduleOta or CommandCase.InstallOtaNow or CommandCase.CancelOta))
        {
            var id = row.Command + row.Parameters.GetValueOrDefault("minutes", string.Empty);
            actions.Add(TrayCommandAction(row, scope, id));
        }

        var locationName = Localized("TraySaveCurrentLocation", "Save Current Location…");
        var location = TrayLocationRequest(scope, nameof(TrayLocationRequest), locationName);
        actions.Add(new(nameof(CommandCase.CreateChargeLocationAtCar), locationName,
            location.IsEnabled ? () => OpenTrayLocationEditor(app, scope, locationName) : null,
            location.DisabledReason));
        return actions;
    }

    private TrayAccessibilityActionDescriptor TrayCommandAction(TrayCommandRequest row, TripHistoryScope scope, string id) =>
        new(id, row.Name, row.IsEnabled ? () =>
        {
            if (session?.SelectedScope() == scope)
            {
                var current = BuildTrayCommandModel().AllCommands.FirstOrDefault(candidate =>
                    candidate.Command == row.Command && candidate.VehicleId == row.VehicleId
                    && candidate.Parameters.Count == row.Parameters.Count
                    && row.Parameters.All(pair => candidate.Parameters.GetValueOrDefault(pair.Key) == pair.Value));
                if (current is { IsEnabled: true })
                {
                    OnTrayCommandRequested(current);
                }
                else if (current?.DisabledReason is { } reason)
                {
                    ShowCommandNotice(new CommandMessage(reason));
                }
            }
        }
    : null, row.DisabledReason ?? row.HelpText);

    private void OpenTraySchedules(App app, TripHistoryScope scope)
    {
        if (session?.SelectedScope() != scope || !surfaceTabs.ContainsKey(ViewSurface.Plan))
        {
            return;
        }

        app.ShowExpanded();
        DispatcherQueue.TryEnqueue(() => SelectTraySchedulePage()?.FocusSchedules());
    }

    internal PlanPage? SelectTraySchedulePage()
    {
        if (!surfaceTabs.ContainsKey(ViewSurface.Plan))
        {
            return null;
        }

        SelectSurface(ViewSurface.Plan);
        return FindPage<PlanPage>();
    }

    private TrayCommandRequest TrayLocationRequest(TripHistoryScope scope, string alias, string label)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal) { ["alias"] = alias };
        var row = TrayCommandCatalog.Create(TrayCommandCatalog.SaveCurrentLocation, VehicleId(scope), label,
            overrides: parameters);
        var unavailable = Localized("QuickControlUnavailable", "Remote commands aren't connected in this session. Nothing was sent.");
        var reason = unavailable;
        if (commandRouter is { } router && ownerVerifier is not null && commandSink is not null
            && CommandFeature.For(row.Command) is { } feature)
        {
            try
            {
                var availability = router.Describe(new CommandRequest(
                    row.Command, scope, row.Parameters, AppFeatures.Id(feature), row.Command.ToString(), false));
                reason = commandSink?.Supports(row.Command, scope) != true
                    ? Localized("QuickControlProviderUnavailable",
                        "The selected car service cannot send this command in this build. Nothing will be sent.")
                    : availability.Blocked ? availability.Reason ?? unavailable : row.DisabledReason;
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-location-availability", exception);
            }
        }

        return new TrayCommandRequest(row.Command, row.VehicleId, row.Label, row.Parameters, reason);
    }

    private void OpenTrayLocationEditor(App app, TripHistoryScope scope, string label)
    {
        if (session?.SelectedScope() != scope || trayLocationDialogOpen
            || !TrayLocationRequest(scope, nameof(TrayLocationRequest), label).IsEnabled)
        {
            return;
        }

        app.ShowExpanded();
        DispatcherQueue.TryEnqueue(async () => await EditTrayLocationAsync(scope, label));
    }

    private async Task EditTrayLocationAsync(TripHistoryScope scope, string label)
    {
        if (trayLocationDialogOpen || session?.SelectedScope() != scope || RootPanel.XamlRoot is not { } root)
        {
            return;
        }

        trayLocationDialogOpen = true;
        try
        {
            var name = new TextBox { Header = Localized("TrayLocationName", "Location name"), MaxLength = 64 };
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = label,
                Content = name,
                PrimaryButtonText = Localized("Save", "Save"),
                CloseButtonText = Localized("Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false
            };
            name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && session?.SelectedScope() == scope)
            {
                var request = TrayLocationRequest(scope, name.Text.Trim(), label);
                if (request.IsEnabled)
                {
                    OnTrayCommandRequested(request);
                }
                else
                {
                    ShowCommandNotice(new CommandMessage(request.DisabledReason!));
                }
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-location", exception);
            ShowCommandNotice(new CommandMessage(Localized("QuickControlFailed", "The command failed.")));
        }
        finally
        {
            trayLocationDialogOpen = false;
        }
    }
}
