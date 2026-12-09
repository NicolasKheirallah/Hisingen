using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;
using Microsoft.UI.Xaml.Controls;

using Microsoft.UI.Xaml;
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
            try
            {
                if (store.Delete(scope, removed))
                {
                    PresentSettingsChange();
                    page.ApplyCommandFeedback(
                        Localized("PlanScheduleDeleted", "The saved departure was deleted."), true);
                }
                else
                {
                    page.ApplyError(Localized("PlanScheduleDeleteFailed",
                        "The saved departure could not be deleted. It is still on this device."));
                }
            }
            catch (Exception exception) when (exception is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                StartupLog.Write("departure-schedule-delete", exception);
                page.ApplyError(Localized("PlanScheduleDeleteFailed",
                    "The saved departure could not be deleted. It is still on this device."));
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
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = Localized("PlanDetailsAction", "Details"),
                Content = Localized("PlanOnboardScheduleNote", "This schedule is stored on the vehicle."),
                CloseButtonText = Localized("Close", "Close")
            };
            DialogTheme.Apply(detail);
            await detail.ShowAsync();
            return;
        }

        if (!(command == PlanCommand.AddSchedule
            || (command == PlanCommand.EditSchedule && schedule is { } edit && MayChangePlanSchedule(edit, false))))
        {
            return;
        }

        var kind = schedule?.Kind ?? ScheduleKind.Departure;
        if (command == PlanCommand.AddSchedule && schedule is null)
        {
            var picker = new ComboBox
            {
                Header = Localized("PlanScheduleType", "Schedule type"),
                ItemsSource = new[]
                {
                    Localized("PlanScheduleTypeDeparture", "Local departure"),
                    Localized("PlanScheduleTypeCharging", "Charging timer"),
                    Localized("PlanScheduleTypeClimate", "Climate timer")
                },
                SelectedIndex = 0
            };
            var choice = new ContentDialog
            {
                XamlRoot = page.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = Localized("PlanAddScheduleTitle", "Add a schedule"),
                Content = picker,
                PrimaryButtonText = Localized("Continue", "Continue"),
                CloseButtonText = Localized("Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            DialogTheme.Apply(choice);
            if (await choice.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            kind = picker.SelectedIndex switch
            {
                1 => ScheduleKind.GlobalCharging,
                2 => ScheduleKind.Climate,
                _ => ScheduleKind.Departure
            };
        }

        var global = kind == ScheduleKind.GlobalCharging;
        var time = new TimePicker
        {
            Header = global ? Localized("PlanChargingStartTime", "Charging start")
                : kind == ScheduleKind.Climate ? Localized("PlanClimateStartTime", "Climate start")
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
                ? selected.Contains(day) : kind is ScheduleKind.Departure or ScheduleKind.Climate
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
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = kind == ScheduleKind.Departure
                ? Localized("PlanLocalDepartureTitle", "Local departure")
                : schedule is null
                    ? Localized("PlanNewOnboardSchedule", "New onboard schedule")
                    : Localized("PlanEditOnboardSchedule", "Edit onboard schedule"),
            Content = panel,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        DialogTheme.Apply(dialog);
        void RequireDay() => dialog.IsPrimaryButtonEnabled =
            kind == ScheduleKind.GlobalCharging || days.Any(day => day.Toggle.IsChecked == true);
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

        if (global && time.Time == stopTime.Time)
        {
            page.ApplyError(Localized("PlanChargingWindowEmpty",
                "Start and end time cannot be the same."));
            return;
        }

        var weekdays = days.Where(day => day.Toggle.IsChecked == true).Select(day => day.Day).ToArray();
        var updated = new PlanSchedule(kind, schedule?.BackendId, schedule?.Index,
            time.Time.Hours, time.Time.Minutes, global ? stopTime.Time.Hours : null,
            global ? stopTime.Time.Minutes : null, weekdays, active.IsChecked == true);
        if (kind != ScheduleKind.Departure)
        {
            await SendOnboardScheduleAsync(page, scope, updated, schedule, delete: false);
        }
        else
        {
            try
            {
                if (store.Save(scope, updated))
                {
                    PresentSettingsChange();
                    page.ApplyCommandFeedback(
                        Localized("PlanScheduleSaved", "The departure was saved on this device."), true);
                }
                else
                {
                    page.ApplyError(Localized("PlanScheduleSaveFailed",
                        "The departure could not be saved. Nothing was changed."));
                }
            }
            catch (Exception exception) when (exception is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                StartupLog.Write("departure-schedule-save", exception);
                page.ApplyError(Localized("PlanScheduleSaveFailed",
                    "The departure could not be saved. Nothing was changed."));
            }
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

    private async Task<CommandStatus?> SendOnboardScheduleAsync(
        PlanPage page, TripHistoryScope scope, PlanSchedule schedule,
        PlanSchedule? expected, bool delete)
    {
        var unchanged = expected is not { } original
            || (MayChangePlanSchedule(original, delete)
                && PlanScheduleCommand.IsCurrent(original, CarDataOf(scope), DateTimeOffset.UtcNow));
        if (session?.SelectedScope() != scope || commandRouter is not { } router
            || ownerVerifier is not { } verifier || commandSink is not { } sink
            || !unchanged || ScheduleRequest(scope, schedule, delete) is not { } request)
        {
            page.ApplyError(Localized("PlanOnboardScheduleUnavailable", "This onboard schedule is no longer available."));
            return null;
        }

        // The authority has admitted the write; keep the queued note until the car reports this
        // exact schedule (or the tracker's bounded lifetime expires).
        page.NoteTimerUpdateQueued(schedule, delete);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        page.ApplyBusy(true);
        page.SetCommandSending(request.Case);
        CommandResult result;
        try
        {
            result = await router.DispatchAsync(
                request, verifier, sink, cancellationToken: timeout.Token);
        }
        catch (OperationCanceledException)
        {
            var timedOut = Localized(
                "PlanScheduleTimedOut",
                "The schedule request did not receive a final reply. Check the car before trying again.");
            page.ApplyError(timedOut);
            page.ApplyCommandFeedback(timedOut, false);
            // A deadline may still have reached the car, so the note stays until it is reported
            // or the tracker expires rather than claiming the write never left.
            return null;
        }
        catch (Exception)
        {
            page.ClearTimerUpdateQueued();
            throw;
        }
        finally
        {
            page.ApplyBusy(false);
        }

        FileNowCommand(scope, result, request);
        if (result.Status is not (CommandStatus.Delivered or CommandStatus.UnknownOutcome))
        {
            page.ClearTimerUpdateQueued();
        }

        if (session?.SelectedScope() != scope)
        {
            return result.Status;
        }

        var message = result.Status switch
        {
            CommandStatus.Delivered => Localized(
                "PlanScheduleAccepted", "The car accepted the schedule change."),
            CommandStatus.UnknownOutcome => Localized(
                "PlanScheduleMayHaveReachedCar", "The change may have reached the car."),
            _ => Localized("PlanOnboardScheduleRefused", "The change could not be confirmed.")
        };
        page.ApplyError(result.Status == CommandStatus.Delivered ? null : message);
        page.ApplyCommandFeedback(message, result.Status == CommandStatus.Delivered);
        if (result.Status is CommandStatus.Delivered or CommandStatus.UnknownOutcome)
        {
            OnRefreshRequested();
        }

        return result.Status;
    }

    private static CommandRequest? ScheduleRequest(TripHistoryScope scope, PlanSchedule schedule, bool delete) =>
        PlanScheduleCommand.Create(scope, schedule, delete);
}
