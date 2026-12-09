using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>One routine row as the Plan list binds it. The command labels come from the host.</summary>
public sealed class PlanRoutineRow
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string StepsText { get; init; } = string.Empty;
    public string AutomationName { get; init; } = string.Empty;
    public string RunLabel { get; init; } = string.Empty;
    public string RunAutomationName { get; init; } = string.Empty;
    public bool RunEnabled { get; init; }
}

/// <summary>One charger timer as the Plan list binds it.</summary>
public sealed class PlanChargerScheduleRow
{
    public string Name { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public string AutomationName { get; init; } = string.Empty;
}

public sealed partial class PlanPage
{
    private readonly PlanCalendarSync planCalendarSync = new(new WindowsCalendarWriteBack());

    private CancellationTokenSource? planCalendarSyncCancellation;
    private string? lastPlanCalendarSignature;
    private bool planCalendarWriteBackEnabled;
    private string? planCalendarVehicleKey;
    private string planCalendarVehicleName = "My car";
    private bool applyingPlanCalendarToggle;
    private bool refreshingPlanParity;
    private string planCalendarStatus = string.Empty;
    private IReadOnlyList<PlanRoutineSummary> planRoutines = [];
    private PlanChargerSchedule? planChargerSchedule;
    private PlanLiveCharging? planLiveCharging;
    private bool planRoutineBusy;

    private void WirePlanParityControls()
    {
        CalendarWriteBackToggle.Content = Localized(
            "PlanCalendarWriteBack", "Add upcoming schedules to my calendar");
        CalendarWriteBackCaption.Text = Localized(
            "PlanCalendarWriteBackCaption",
            "Hisingen writes an event for each active schedule while this is on. It does not delete events.");
        CalendarWriteBackToggle.Checked += OnPlanCalendarWriteBackChanged;
        CalendarWriteBackToggle.Unchecked += OnPlanCalendarWriteBackChanged;
        Unloaded += (_, _) => CancelPlanCalendarSync();
        Loaded += (_, _) => RefreshPlanParityFromHost();
    }

    /// <summary>
    /// Pulls the host data once per page refresh. The app owns the preference, routines and live
    /// readings; the page never reads preferences or SQLite directly.
    /// </summary>
    private void RefreshPlanParityFromHost()
    {
        if (refreshingPlanParity)
        {
            return;
        }

        refreshingPlanParity = true;
        try
        {
            (Application.Current as App)?.RefreshPlanParity(this);
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-parity", exception);
        }
        finally
        {
            refreshingPlanParity = false;
        }
    }

    private void RefreshPlanParityState()
    {
        RefreshPlanTimerSync();
        RefreshPlanCalendarWriteBack();
        if (planCalendarWriteBackEnabled)
        {
            QueuePlanCalendarSync();
        }
    }

    internal void ApplyLiveCharging(PlanLiveCharging? value)
    {
        planLiveCharging = value;
        BuildRuler();
    }

    internal void ApplyRoutines(IReadOnlyList<PlanRoutineSummary>? value)
    {
        planRoutines = value ?? [];
        RefreshPlanRoutines();
    }

    internal void ApplyRoutineBusy(bool value)
    {
        planRoutineBusy = value;
        RefreshPlanRoutines();
    }

    internal void ApplyRoutineFeedback(string message, bool sent) =>
        ShowFeedback(
            sent
                ? Localized("PlanRoutineFinished", "Routine finished")
                : Localized("PlanRoutineNotStarted", "Routine not started"),
            message,
            sent ? "\uE73E" : "\uE7BA");

    internal void ApplyChargerSchedule(PlanChargerSchedule? value)
    {
        planChargerSchedule = value;
        RefreshPlanChargerSchedule();
    }

    internal void ApplyCalendarWriteBack(
        bool enabled, string? vehicleKey, string? vehicleName)
    {
        planCalendarWriteBackEnabled = enabled;
        planCalendarVehicleKey = vehicleKey;
        planCalendarVehicleName = string.IsNullOrWhiteSpace(vehicleName)
            ? Localized("PlanCalendarVehicleFallback", "My car")
            : vehicleName.Trim();
        applyingPlanCalendarToggle = true;
        try
        {
            CalendarWriteBackToggle.IsChecked = enabled;
        }
        finally
        {
            applyingPlanCalendarToggle = false;
        }

        if (!enabled)
        {
            CancelPlanCalendarSync();
            lastPlanCalendarSignature = null;
            planCalendarStatus = string.Empty;
        }
        else
        {
            QueuePlanCalendarSync();
        }

        RefreshPlanCalendarWriteBack();
    }

    private void OnPlanCalendarWriteBackChanged(object sender, RoutedEventArgs e)
    {
        if (applyingPlanCalendarToggle)
        {
            return;
        }

        planCalendarWriteBackEnabled = CalendarWriteBackToggle.IsChecked == true;
        (Application.Current as App)?.SetPlanCalendarWriteBack(planCalendarWriteBackEnabled);
        if (planCalendarWriteBackEnabled)
        {
            lastPlanCalendarSignature = null;
            planCalendarStatus = Localized(
                "PlanCalendarWriteBackAdding", "Adding upcoming schedules to your calendar…");
            QueuePlanCalendarSync();
        }
        else
        {
            CancelPlanCalendarSync();
            lastPlanCalendarSignature = null;
            planCalendarStatus = string.Empty;
        }

        RefreshPlanCalendarWriteBack();
    }

    private void RefreshPlanTimerSync()
    {
        var plan = new PlanTimerSyncPlan(
            departureOverride,
            figures?.CheapestWindowStart?.Value,
            figures?.CheapestWindowEnd?.Value);
        var status = PlanTimerSync.Evaluate(
            schedulesUnavailable ? null : schedules,
            timerUpdateQueued,
            plan,
            referenceNow,
            format.HomeZone);
        var next = status.NextTimer is { } timer ? format.FormatTime(timer) : null;
        var text = status.State switch
        {
            PlanTimerSyncState.Matches when next is not null => Localized(
                "PlanTimerSyncMatchesAt", "The car's timers match the plan · next {0}", next),
            PlanTimerSyncState.Matches => Localized(
                "PlanTimerSyncMatches", "The car's timers match the plan."),
            PlanTimerSyncState.UpdateQueued => Localized(
                "PlanTimerSyncQueued",
                "Timer update queued · applies when the car wakes."),
            PlanTimerSyncState.NoTimers => Localized(
                "PlanTimerSyncNoTimers",
                "No departure or charging timer on the car matches this plan."),
            PlanTimerSyncState.Differs => Localized(
                "PlanTimerSyncDiffers",
                "The car's timers differ from this plan."),
            _ => Localized("PlanTimerSyncUnknown", "Timer sync is unavailable.")
        };
        TimerSyncText.Text = text;
        TimerSyncText.Visibility = Visibility.Visible;
        AutomationProperties.SetName(TimerSyncText, text);
    }

    private void RefreshPlanCalendarWriteBack()
    {
        CalendarWriteBackToggle.IsEnabled = !isLoading;
        CalendarWriteBackCaption.Visibility = Visibility.Visible;
        CalendarWriteBackStatus.Text = planCalendarStatus;
        CalendarWriteBackStatus.Visibility = planCalendarWriteBackEnabled
            && planCalendarStatus.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(CalendarWriteBackToggle,
            Localized("PlanCalendarWriteBackHelp",
                "Calendar events are written only while this is on. Hisingen keeps a key in each event so it never adds the same schedule twice."));
    }

    private void SetPlanCalendarStatus(string value)
    {
        planCalendarStatus = value;
        RefreshPlanCalendarWriteBack();
    }

    private void QueuePlanCalendarSync()
    {
        if (!planCalendarWriteBackEnabled || schedulesUnavailable)
        {
            return;
        }

        var desired = ComposePlanCalendarEvents();
        if (desired.Count == 0)
        {
            SetPlanCalendarStatus(Localized(
                "PlanCalendarWriteBackNothing", "There is no upcoming schedule to add."));
            return;
        }

        var signature = string.Join('|', desired.Select(item =>
            item.DedupeKey + "@" + item.Start.UtcTicks.ToString(CultureInfo.InvariantCulture)));
        if (signature.Length == 0 || string.Equals(signature, lastPlanCalendarSignature, StringComparison.Ordinal))
        {
            return;
        }

        lastPlanCalendarSignature = signature;
        CancelPlanCalendarSync();
        var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        planCalendarSyncCancellation = cancellation;
        _ = SyncPlanCalendarAsync(desired, cancellation);
    }

    private async Task SyncPlanCalendarAsync(
        IReadOnlyList<PlanCalendarEvent> desired, CancellationTokenSource cancellation)
    {
        PlanCalendarSyncResult result;
        try
        {
            result = await planCalendarSync.SyncAsync(desired, cancellation.Token);
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-calendar-sync", exception);
            if (!cancellation.IsCancellationRequested)
            {
                SetPlanCalendarStatus(Localized(
                    "PlanCalendarWriteBackFailed", "The calendar could not be updated."));
            }

            return;
        }
        finally
        {
            if (ReferenceEquals(planCalendarSyncCancellation, cancellation))
            {
                planCalendarSyncCancellation = null;
            }
        }

        var cancelled = cancellation.IsCancellationRequested;
        cancellation.Dispose();
        if (cancelled)
        {
            return;
        }
        if (result.StoreUnavailable)
        {
            SetPlanCalendarStatus(Localized(
                "PlanCalendarWriteBackUnavailable",
                "Calendar access is unavailable. Packaged builds need the appointments capability."));
        }
        else if (result.Cancelled)
        {
            return;
        }
        else if (result.Created > 0)
        {
            SetPlanCalendarStatus(result.Created == 1
                ? Localized("PlanCalendarWriteBackAddedOne",
                    "Added the next schedule to your calendar.")
                : Localized("PlanCalendarWriteBackAdded",
                    "Added {0} schedules to your calendar.", result.Created));
        }
        else if (result.Existing > 0)
        {
            SetPlanCalendarStatus(Localized(
                "PlanCalendarWriteBackExisting", "The next schedule is already on your calendar."));
        }
        else if (result.SaveFailed > 0)
        {
            SetPlanCalendarStatus(Localized(
                "PlanCalendarWriteBackFailed", "The calendar could not be updated."));
        }
    }

    private IReadOnlyList<PlanCalendarEvent> ComposePlanCalendarEvents()
    {
        var events = new List<PlanCalendarEvent>();
        foreach (var schedule in schedules)
        {
            var next = PlanTimeline.NextStart(schedule, referenceNow, format.HomeZone);
            var key = PlanCalendarEvents.DedupeKey(planCalendarVehicleKey, schedule);
            var item = PlanCalendarEvents.Compose(
                schedule, next, KindText(schedule.Kind), planCalendarVehicleName, key,
                referenceNow, format.HomeZone);
            if (item is not null)
            {
                events.Add(item);
            }
        }

        return events;
    }

    private void CancelPlanCalendarSync()
    {
        var cancellation = planCalendarSyncCancellation;
        planCalendarSyncCancellation = null;
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
    }

    private bool IsLiveChargingWindow(double from, double to) =>
        (isCharging || planLiveCharging?.IsCharging == true) && from <= 0 && 0 < to;

    /// <summary>
    /// The charging window that already started and has not ended. <see cref="PlanTimeline.NextStart"/>
    /// looks forward only, so an active overnight window would otherwise never draw a live band.
    /// </summary>
    private (PlanSchedule Schedule, DateTimeOffset Start)? ActiveChargingWindow()
    {
        if (planLiveCharging?.IsCharging != true && !isCharging)
        {
            return null;
        }

        foreach (var schedule in schedules)
        {
            if (schedule.Kind is not (ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging))
            {
                continue;
            }

            var candidate = PlanTimeline.NextStart(
                schedule, referenceNow.AddHours(-24), format.HomeZone);
            if (candidate is not { } start || start > referenceNow)
            {
                continue;
            }

            if (PlanTimerSync.WindowEnd(schedule, start, format.HomeZone) is { } end
                && end > referenceNow)
            {
                return (schedule, start);
            }
        }

        return null;
    }

    private string LiveChargingBandSuffix()
    {
        var parts = new List<string>();
        if (planLiveCharging?.PowerKw is { } power && power > 0)
        {
            parts.Add(power.ToString("0.#", CultureInfo.CurrentCulture) + " kW");
        }

        if (planLiveCharging?.SessionEnergyKwh is { } energy && energy > 0)
        {
            parts.Add(energy.ToString("0.##", CultureInfo.CurrentCulture) + " kWh");
        }

        return parts.Count == 0 ? string.Empty : " · " + string.Join(" · ", parts);
    }

    private void RefreshPlanRoutines()
    {
        var show = Composed(TabItemId.ControlsRoutines);
        RoutinesSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            RoutineList.ItemsSource = null;
            return;
        }

        RoutinesHeading.Text = Localized("PlanRoutinesHeading", "Routines");
        var rows = planRoutines.Select(routine => new PlanRoutineRow
        {
            Id = routine.Id,
            Name = routine.Name,
            StepsText = routine.StepsText,
            AutomationName = routine.AutomationName,
            RunLabel = Localized("PlanRunRoutine", "Run"),
            RunAutomationName = Localized("PlanRunRoutineName", "Run {0}", routine.Name),
            RunEnabled = routine.CanRun && !planRoutineBusy
        }).ToArray();
        RoutineList.ItemsSource = rows;
        RoutinesEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RoutinesEmpty.Text = Localized(
            "PlanRoutinesEmpty",
            "Save a sequence of commands in Settings to run it here.");
    }

    private void RoutineRunClick(object sender, RoutedEventArgs e)
    {
        if (planRoutineBusy
            || (sender as FrameworkElement)?.DataContext is not PlanRoutineRow row)
        {
            return;
        }

        if (Application.Current is App app)
        {
            _ = app.RunPlanRoutineAsync(this, row.Id);
        }
        else
        {
            ApplyRoutineFeedback(
                Localized("PlanRoutineUnavailable", "This routine is no longer available."), false);
        }
    }

    private void RefreshPlanChargerSchedule()
    {
        var show = Composed(TabItemId.ControlsCharging) && planChargerSchedule is { Items.Count: > 0 };
        ChargerScheduleSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            ChargerScheduleList.ItemsSource = null;
            return;
        }

        ChargerScheduleCaption.Text = Localized(
            "PlanChargerScheduleCaption", "Timers reported by {0}.", planChargerSchedule!.Source);
        ChargerScheduleHeading.Text = Localized("PlanChargerScheduleHeading", "Charger timers");
        ChargerScheduleList.ItemsSource = planChargerSchedule.Items
            .Select((item, index) => new PlanChargerScheduleRow
            {
                Name = Localized("PlanChargerTimer", "Timer {0}", index + 1),
                DetailText = item.TimeRangeText + " · " + (item.Enabled
                    ? Localized("PlanChargerTimerOn", "On")
                    : Localized("PlanChargerTimerOff", "Off")),
                AutomationName = string.Format(
                    CultureInfo.CurrentCulture,
                    Localized("PlanChargerTimerName", "Timer {0}, {1}, {2}"),
                    index + 1,
                    item.TimeRangeText,
                    item.Enabled
                        ? Localized("PlanChargerTimerOn", "On")
                        : Localized("PlanChargerTimerOff", "Off"))
            })
            .ToArray();
        ChargerScheduleEmpty.Visibility = Visibility.Collapsed;
    }
}
