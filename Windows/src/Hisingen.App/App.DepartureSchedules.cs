using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App;

public sealed partial class App
{
    private IReadOnlyList<PlanSchedule>? SchedulesOf(PolestarCarData? data, TripHistoryScope? scope)
    {
        var reported = data?.Schedules;
        if (scope is null || preferences is not { } store)
        {
            return reported;
        }

        try
        {
            var local = new DepartureScheduleStore(store).Read(scope);
            return reported is null ? local : (PlanSchedule[])[.. reported, .. local];
        }
        catch (Exception exception) when (exception is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            StartupLog.Write("departure-schedules-read", exception);
            return reported;
        }
    }

    internal async Task EditDepartureScheduleAsync(
        PlanPage page, string renderedVehicle, PlanCommand command, PlanSchedule? schedule)
    {
        if (session?.SelectedScope() is not { } scope || VehicleIdForCharger(scope) != renderedVehicle
            || preferences is not { } preferencesStore)
        {
            return;
        }

        if (command == PlanCommand.Retry)
        {
            OnRefreshRequested();
            return;
        }

        var store = new DepartureScheduleStore(preferencesStore);
        if (command == PlanCommand.DeleteSchedule && schedule is { } removed && DepartureScheduleStore.IsLocal(removed))
        {
            if (store.Delete(scope, removed))
            {
                PresentSettingsChange();
            }

            return;
        }

        if (command == PlanCommand.DeleteSchedule && schedule is { } onboard)
        {
            await SendOnboardScheduleAsync(page, scope, onboard, onboard, delete: true);
            return;
        }

        if (command == PlanCommand.ViewDetails && schedule is not null)
        {
            var detail = new ContentDialog
            {
                XamlRoot = page.XamlRoot,
                Title = Localized("PlanDetailsAction", "Details"),
                Content = Localized("PlanOnboardScheduleNote", "This schedule is stored on the vehicle."),
                CloseButtonText = Localized("Close", "Close")
            };
            await detail.ShowAsync();
            return;
        }

        if (!(command == PlanCommand.AddSchedule
            || (command == PlanCommand.EditSchedule && schedule is { } edit && MayChangePlanSchedule(edit, false))))
        {
            return;
        }

        var kind = schedule?.Kind ?? ScheduleKind.Departure;
        var global = kind == ScheduleKind.GlobalCharging;
        var time = new TimePicker
        {
            Header = global ? Localized("PlanChargingStartTime", "Charging start")
                : Localized("PlanLocalDepartureTime", "Departure time"),
            Time = new TimeSpan(schedule?.StartHour ?? 7, schedule?.StartMinute ?? 0, 0)
        };
        var stopTime = new TimePicker
        {
            Header = Localized("PlanChargingEndTime", "Charging end"),
            Time = new TimeSpan(schedule?.EndHour ?? 6, schedule?.EndMinute ?? 0, 0)
        };
        var active = new CheckBox
        {
            Content = Localized("PlanLocalDepartureEnabled", "Enabled"),
            IsChecked = schedule?.IsActive ?? true
        };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(time);
        if (global)
        {
            panel.Children.Add(stopTime);
        }
        panel.Children.Add(active);
        var days = Enum.GetValues<PlanWeekday>().Select(day => (Day: day, Toggle: new CheckBox
        {
            Content = Localized("PlanWeekday." + day, day.ToString()),
            IsChecked = schedule?.Weekdays is { Count: > 0 } selected
                ? selected.Contains(day) : kind == ScheduleKind.Departure
        })).ToArray();
        if (!global)
        {
            foreach (var day in days)
            {
                panel.Children.Add(day.Toggle);
            }
        }

        var dialog = new ContentDialog
        {
            XamlRoot = page.XamlRoot,
            Title = kind == ScheduleKind.Departure ? Localized("PlanLocalDepartureTitle", "Local departure")
                : Localized("PlanEditOnboardSchedule", "Edit onboard schedule"),
            Content = panel,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        void RequireDay() => dialog.IsPrimaryButtonEnabled = kind != ScheduleKind.Departure
            || days.Any(day => day.Toggle.IsChecked == true);
        foreach (var day in days)
        {
            day.Toggle.Checked += (_, _) => RequireDay();
            day.Toggle.Unchecked += (_, _) => RequireDay();
        }
        RequireDay();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || session?.SelectedScope() != scope)
        {
            return;
        }

        var weekdays = days.Where(day => day.Toggle.IsChecked == true).Select(day => day.Day).ToArray();
        var updated = new PlanSchedule(kind, schedule?.BackendId, schedule?.Index,
            time.Time.Hours, time.Time.Minutes, global ? stopTime.Time.Hours : null,
            global ? stopTime.Time.Minutes : null, weekdays, active.IsChecked == true);
        if (kind != ScheduleKind.Departure && schedule is { } original)
        {
            await SendOnboardScheduleAsync(page, scope, updated, original, delete: false);
        }
        else if (kind == ScheduleKind.Departure && store.Save(scope, updated))
        {
            PresentSettingsChange();
        }
    }

    internal bool MayChangePlanSchedule(PlanSchedule schedule, bool delete)
    {
        if (DepartureScheduleStore.IsLocal(schedule))
        {
            return true;
        }

        return session?.SelectedScope() is { } scope
            && PlanScheduleCommand.IsCurrent(schedule, CarDataOf(scope), DateTimeOffset.UtcNow)
            && ScheduleRequest(scope, schedule, delete) is { } request
            && commandSink?.Supports(request.Case, scope) == true
            && commandRouter?.Describe(request).Blocked == false;
    }

    private async Task SendOnboardScheduleAsync(PlanPage page, TripHistoryScope scope, PlanSchedule schedule,
        PlanSchedule expected, bool delete)
    {
        if (session?.SelectedScope() != scope || commandRouter is not { } router
            || ownerVerifier is not { } verifier || commandSink is not { } sink
            || !MayChangePlanSchedule(expected, delete) || ScheduleRequest(scope, schedule, delete) is not { } request
            || !PlanScheduleCommand.IsCurrent(expected, CarDataOf(scope), DateTimeOffset.UtcNow))
        {
            page.ApplyError(Localized("PlanOnboardScheduleUnavailable", "This onboard schedule is no longer available."));
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        CommandResult result;
        try
        {
            result = await router.DispatchAsync(
                request, verifier, sink, cancellationToken: timeout.Token);
        }
        catch (OperationCanceledException)
        {
            page.ApplyError(Localized(
                "PlanScheduleTimedOut",
                "The schedule request did not receive a final reply. Check the car before trying again."));
            return;
        }

        FileNowCommand(scope, result, request);
        if (session?.SelectedScope() != scope)
        {
            return;
        }

        page.ApplyError(result.Status switch
        {
            CommandStatus.Delivered => null,
            CommandStatus.UnknownOutcome => Localized("PlanScheduleMayHaveReachedCar", "The change may have reached the car."),
            _ => Localized("PlanOnboardScheduleRefused", "The change could not be confirmed.")
        });
        if (result.Status is CommandStatus.Delivered or CommandStatus.UnknownOutcome)
        {
            OnRefreshRequested();
        }
    }

    private static CommandRequest? ScheduleRequest(TripHistoryScope scope, PlanSchedule schedule, bool delete) =>
        PlanScheduleCommand.Create(scope, schedule, delete);
}
