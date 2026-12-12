using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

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
    public string EditLabel { get; init; } = string.Empty;
    public string EditAutomationName { get; init; } = string.Empty;
    public string DuplicateLabel { get; init; } = string.Empty;
    public string DuplicateAutomationName { get; init; } = string.Empty;
    public bool CanEdit { get; init; }
}

/// <summary>One charger timer as the Plan list binds it.</summary>
public sealed class PlanChargerScheduleRow
{
    public string Name { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public string AutomationName { get; init; } = string.Empty;
    public string RepeatText { get; init; } = string.Empty;
}

/// <summary>One timer the reader previewed and asked the charger to save.</summary>
public sealed record PlanChargerTimerDraft(
    int StartHour,
    int StartMinute,
    int EndHour,
    int EndMinute,
    IReadOnlyList<int> RepeatDays,
    bool Enabled,
    int ScheduleIndex);

public sealed partial class PlanPage
{
    private readonly PlanCalendarSync planCalendarSync = new(new WindowsCalendarWriteBack());

    private CancellationTokenSource? planCalendarSyncCancellation;
    private string? lastPlanCalendarSignature;
    private bool planCalendarWriteBackEnabled;
    private string? planCalendarVehicleKey;
    private string planCalendarVehicleName = AppStrings.Get("Parity.MyCar", AppStrings.Get("Parity.MyCar", "My car"));
    private bool applyingPlanCalendarToggle;
    private bool refreshingPlanParity;
    private string planCalendarStatus = string.Empty;
    private IReadOnlyList<PlanRoutineSummary> planRoutines = [];
    private PlanChargerSchedule? planChargerSchedule;
    private PlanLiveCharging? planLiveCharging;
    private bool planRoutineBusy;
    private bool chargerTimerWritable;
    private bool chargerTimerEditorOpen;
    private bool chargerTimerBusy;
    private readonly List<ToggleButton> chargerTimerDayButtons = [];

    /// <summary>A timer the reader previewed; the host validates, writes and reloads the list.</summary>
    public event EventHandler<PlanChargerTimerDraft>? ChargerTimerSaveRequested;

    private void WirePlanParityControls()
    {
        CalendarWriteBackToggle.Content = Localized(
            "PlanCalendarWriteBack", "Add upcoming schedules to my calendar");
        CalendarWriteBackCaption.Text = Localized(
            "PlanCalendarWriteBackCaption",
            "Hisingen writes an event for each active schedule while this is on. It does not delete events.");
        CalendarWriteBackToggle.Checked += OnPlanCalendarWriteBackChanged;
        CalendarWriteBackToggle.Unchecked += OnPlanCalendarWriteBackChanged;
        WireChargerTimerEditor();
        Unloaded += (_, _) => CancelPlanCalendarSync();
        Loaded += (_, _) => RefreshPlanParityFromHost();
    }

    private void WireChargerTimerEditor()
    {
        ChargerTimerAddButton.Content = Localized("PlanChargerTimerAdd", "Add timer");
        ChargerTimerEditorTitle.Text = Localized("PlanChargerTimerEditorTitle", "New charger timer");
        ChargerTimerEditorCaption.Text = Localized("PlanChargerTimerEditorCaption",
            "Preview the timer here, then save it to the charger. The list reloads from the charger after saving.");
        ChargerTimerEnabledSwitch.Header = Localized("PlanChargerTimerEnabled", "Timer on");
        ChargerTimerEnabledSwitch.OnContent = Localized("PlanOn", "On");
        ChargerTimerEnabledSwitch.OffContent = Localized("PlanOff", "Off");
        ChargerTimerSaveButton.Content = Localized("PlanChargerTimerSave", "Save timer");
        ChargerTimerCancelButton.Content = Localized("PlanCancel", "Cancel");
        ChargerTimerStartPicker.SelectedTime = TimeSpan.FromHours(22);
        ChargerTimerEndPicker.SelectedTime = TimeSpan.FromHours(6);
        ChargerTimerStartPicker.SelectedTimeChanged += (_, _) => UpdateChargerTimerPreview();
        ChargerTimerEndPicker.SelectedTimeChanged += (_, _) => UpdateChargerTimerPreview();
        ChargerTimerEnabledSwitch.Toggled += (_, _) => UpdateChargerTimerPreview();
        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        foreach (var day in new[]
                 {
                     DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
                     DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
                 })
        {
            var button = new ToggleButton
            {
                Content = format.GetAbbreviatedDayName(day),
                IsChecked = true,
                MinWidth = 44,
                Tag = ((int)day + 6) % 7 + 1
            };
            var name = format.GetDayName(day);
            AutomationProperties.SetName(button, name);
            button.Checked += (_, _) => UpdateChargerTimerPreview();
            button.Unchecked += (_, _) => UpdateChargerTimerPreview();
            chargerTimerDayButtons.Add(button);
            ChargerTimerDays.Children.Add(button);
        }
        UpdateChargerTimerPreview();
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

    internal void ApplyRoutineFeedback(string message, bool sent)
    {
        RoutineReportText.Text = message;
        RoutineReportText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed : Visibility.Visible;
        if (Application.Current.Resources.TryGetValue(
                sent ? "HisingenGoodBrush" : "HisingenWarningBrush", out var brush)
            && brush is Microsoft.UI.Xaml.Media.Brush color)
        {
            RoutineReportText.Foreground = color;
        }

        ShowFeedback(
            sent
                ? Localized("PlanRoutineFinished", "Routine finished")
                : Localized("PlanRoutineNotStarted", "Routine not started"),
            message,
            sent ? "\uE73E" : "\uE7BA");
    }

    internal void ApplyChargerSchedule(PlanChargerSchedule? value, bool canWrite = false)
    {
        planChargerSchedule = value;
        chargerTimerWritable = canWrite;
        if (!canWrite)
        {
            chargerTimerEditorOpen = false;
        }

        RefreshPlanChargerSchedule();
    }

    internal void ApplyChargerTimerFeedback(string message, bool sent)
    {
        chargerTimerBusy = false;
        ChargerTimerFeedback.Text = message ?? string.Empty;
        ChargerTimerFeedback.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed : Visibility.Visible;
        ChargerTimerSaveButton.IsEnabled = !chargerTimerBusy;
        if (sent)
        {
            chargerTimerEditorOpen = false;
            ChargerTimerEditor.Visibility = Visibility.Collapsed;
        }
        else
        {
            ChargerTimerEditor.Visibility = Visibility.Visible;
        }
    }

    internal void ApplyCalendarWriteBack(
        bool enabled, string? vehicleKey, string? vehicleName)
    {
        planCalendarWriteBackEnabled = enabled;
        planCalendarVehicleKey = vehicleKey;
        planCalendarVehicleName = string.IsNullOrWhiteSpace(vehicleName)
            ? Localized("PlanCalendarVehicleFallback", AppStrings.Get("Parity.MyCar", "My car"))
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
        AsyncFaults.FireAndForget("sync-plan-calendar", () => SyncPlanCalendarAsync(desired, cancellation, signature));
    }

    private async Task SyncPlanCalendarAsync(
        IReadOnlyList<PlanCalendarEvent> desired, CancellationTokenSource cancellation, string signature)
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
            // An unfinished sync must be retried on the next load; only a newer sync that already
            // replaced the signature keeps its own.
            if (string.Equals(lastPlanCalendarSignature, signature, StringComparison.Ordinal))
            {
                lastPlanCalendarSignature = null;
            }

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

    /// <summary>The live power's source: the producer stamps the wallbox's report time on
    /// wallbox power and leaves car power unstamped, so the stamp is the source marker.</summary>
    internal static string LiveBandPowerSource(PlanLiveCharging live) =>
        live.PowerReportedAt is null
            ? Localized("PlanLiveBandCarSource", "Car")
            : Localized("PlanLiveBandWallboxSource", "Wallbox");

    private string LiveChargingBandSuffix()
    {
        var parts = new List<string>();
        if (planLiveCharging is { } live && live.PowerKw is { } power && power > 0)
        {
            parts.Add(power.ToString("0.#", CultureInfo.CurrentCulture) + " kW");
            parts.Add(LiveBandPowerSource(live));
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
        NewRoutineButton.Content = Localized("PlanNewRoutine", "New routine");
        NewRoutineButton.IsEnabled = RoutineStepChoices().Count > 0 && !planRoutineBusy;
        AutomationProperties.SetHelpText(NewRoutineButton,
            RoutineStepChoices().Count > 0
                ? Localized("PlanNewRoutineHelp", "Create a sequence of commands")
                : Localized("PlanRoutineNoChoices",
                    "No supported steps are available for this car right now."));
        var rows = planRoutines.Select(routine => new PlanRoutineRow
        {
            Id = routine.Id,
            Name = routine.Name,
            StepsText = routine.StepsText,
            AutomationName = routine.AutomationName,
            RunLabel = Localized("PlanRunRoutine", "Run"),
            RunAutomationName = Localized("PlanRunRoutineName", "Run {0}", routine.Name),
            RunEnabled = routine.CanRun && !planRoutineBusy,
            EditLabel = Localized("PlanEditRoutine", "Edit"),
            EditAutomationName = Localized("PlanEditRoutineName", "Edit {0}", routine.Name),
            DuplicateLabel = Localized("PlanDuplicateRoutine", "Duplicate"),
            DuplicateAutomationName = Localized("PlanDuplicateRoutineName", "Duplicate {0}", routine.Name),
            CanEdit = !planRoutineBusy
        }).ToArray();
        RoutineList.ItemsSource = rows;
        RoutinesEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RoutinesEmpty.Text = Localized(
            "PlanRoutinesEmpty",
            "Save a sequence of commands to run here. No routines are saved yet.");
    }

    /// <summary>
    /// The routine steps macOS offers: climate, cleaning, locks, windows, tailgate, engine and the
    /// common charge targets. Amperage, OTA, flash/horn, timers and saved locations stay out; they
    /// are one-off actions rather than part of a sequence the owner would repeat.
    /// </summary>
    public static IReadOnlyList<PlanRoutineStepDraft> MacRoutineStepChoices(int engineRuntimeMinutes)
    {
        var minutes = Math.Clamp(engineRuntimeMinutes, 1, 15);
        var result = new List<PlanRoutineStepDraft>();
        void Add(CommandCase command, params (string Key, string Value)[] parameters)
        {
            result.Add(new PlanRoutineStepDraft(command,
                parameters.Length == 0
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : parameters.ToDictionary(pair => pair.Key, pair => pair.Value,
                        StringComparer.Ordinal)));
        }

        Add(CommandCase.StartClimate);
        Add(CommandCase.StopClimate);
        Add(CommandCase.StartPreCleaning);
        Add(CommandCase.StopPreCleaning);
        Add(CommandCase.Lock);
        Add(CommandCase.Unlock);
        Add(CommandCase.OpenWindows);
        Add(CommandCase.CloseWindows);
        Add(CommandCase.OpenTailgate);
        Add(CommandCase.CloseTailgate);
        Add(CommandCase.StartEngine, ("minutes", minutes.ToString(CultureInfo.InvariantCulture)));
        Add(CommandCase.StopEngine);
        for (var percent = 50; percent <= 100; percent += 10)
        {
            Add(CommandCase.SetChargeTarget,
                ("percent", percent.ToString(CultureInfo.InvariantCulture)));
        }

        return result;
    }

    /// <summary>The row label adds the chosen value so two charge-target steps are distinguishable.</summary>
    public static string RoutineStepLabel(PlanRoutineStepDraft step)
    {
        return step.Command switch
        {
            CommandCase.SetChargeTarget
                when step.Parameters.TryGetValue("percent", out var percent)
                    && int.TryParse(percent, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var value) => string.Format(
                            CultureInfo.CurrentCulture,
                            Localized("PlanRoutineSetChargeTarget", "Set charge target to {0}%"),
                            value),
            CommandCase.StartEngine
                when step.Parameters.TryGetValue("minutes", out var minutes)
                    && int.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var value) => string.Format(
                            CultureInfo.CurrentCulture,
                            Localized("PlanRoutineStartEngine", "Start engine ({0} min)"),
                            value),
            CommandCase.StartClimate => Localized(
                "PlanRoutineStartClimate", "Start climate (automatic)"),
            _ => CommandLabel(step.Command)
        };
    }

    private IReadOnlyList<PlanRoutineStepDraft> RoutineStepChoices()
    {
        var known = figures?.RoutineCommands;
        if (known is null)
        {
            return [];
        }

        return MacRoutineStepChoices(engineRuntimeMinutes)
            .Where(step => known.Contains(step.Command))
            .Where(step => step.Command != CommandCase.SetChargeTarget
                || (step.Parameters.TryGetValue("percent", out var percent)
                    && int.TryParse(percent, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var value)
                    && chargeControls.Bounds.AllowsTarget(value)))
            .ToArray();
    }

    private void NewRoutineClick(object sender, RoutedEventArgs e) =>
        AsyncFaults.FireAndForget("open-routine-editor", () => OpenRoutineEditorAsync(null));

    private void RoutineEditClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlanRoutineRow row
            || Application.Current is not App app)
        {
            return;
        }

        var draft = app.ReadPlanRoutine(row.Id);
        if (draft is null)
        {
            ApplyRoutineFeedback(
                Localized("PlanRoutineUnavailable", "This routine is no longer available."), false);
            return;
        }

        AsyncFaults.FireAndForget("open-routine-editor", () => OpenRoutineEditorAsync(draft));
    }

    private void RoutineDuplicateClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlanRoutineRow row
            || Application.Current is not App app)
        {
            return;
        }

        if (!app.DuplicatePlanRoutine(this, row.Id))
        {
            ApplyRoutineFeedback(
                Localized("PlanRoutineDuplicateFailed", "The routine could not be duplicated."), false);
        }
    }

    private async Task OpenRoutineEditorAsync(PlanRoutineDraft? initial)
    {
        if (XamlRoot is not { } root)
        {
            return;
        }

        var choices = RoutineStepChoices();
        var name = new TextBox
        {
            Header = Localized("PlanRoutineName", "Routine name"),
            Text = initial?.Name ?? string.Empty,
            MaxLength = 80
        };
        var steps = (initial?.Steps ?? Array.Empty<PlanRoutineStepDraft>()).ToList();
        var stepPanel = new StackPanel { Spacing = 6 };
        var addChoice = new ComboBox
        {
            Header = Localized("PlanRoutineAddStep", "Add a step"),
            MinWidth = 240
        };
        foreach (var choice in choices)
        {
            addChoice.Items.Add(new ComboBoxItem
            {
                Content = RoutineStepLabel(choice),
                Tag = choice
            });
        }

        addChoice.IsEnabled = choices.Count > 0;

        var validation = new TextBlock
        {
            Style = StyleFor("HisLabelTextStyle"),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = initial is null
                ? Localized("PlanNewRoutineTitle", "New routine")
                : Localized("PlanEditRoutineTitle", "Edit routine"),
            Content = new StackPanel { Spacing = 10, MinWidth = 360 },
            PrimaryButtonText = Localized("PlanSaveRoutine", "Save routine"),
            SecondaryButtonText = initial is null
                ? string.Empty
                : Localized("PlanDeleteRoutine", "Delete routine"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        var content = (StackPanel)dialog.Content;
        content.Children.Add(name);
        content.Children.Add(stepPanel);
        content.Children.Add(addChoice);
        var addButton = new Button
        {
            Content = Localized("PlanAddStep", "Add step"),
            Style = StyleFor("HisOutlinedButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        content.Children.Add(addButton);
        if (choices.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = Localized("PlanRoutineNoChoices",
                    "No supported steps are available for this car right now."),
                Style = StyleFor("HisLabelTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        content.Children.Add(validation);

        static PlanRoutineStepDraft WithParameter(
            PlanRoutineStepDraft step, string key, string value)
        {
            var parameters = step.Parameters.ToDictionary(
                pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            parameters[key] = value;
            return step with { Parameters = parameters };
        }

        void RebuildSteps()
        {
            stepPanel.Children.Clear();
            if (steps.Count == 0)
            {
                stepPanel.Children.Add(new TextBlock
                {
                    Text = Localized("PlanRoutineNoSteps",
                        "No steps yet. Add a step to send it in order."),
                    Style = StyleFor("HisLabelTextStyle"),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            for (var index = 0; index < steps.Count; index++)
            {
                var step = steps[index];
                var position = index;
                var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(new TextBlock
                {
                    Text = (index + 1).ToString(CultureInfo.CurrentCulture) + ". "
                        + RoutineStepLabel(step),
                    Style = StyleFor("HisBodyTextStyle"),
                    TextWrapping = TextWrapping.Wrap
                });
                if (step.Command == CommandCase.SetChargeTarget)
                {
                    var picker = new ComboBox
                    {
                        Header = Localized("PlanRoutineTargetValue", "Charge target"),
                        MinWidth = 140
                    };
                    foreach (var value in Enumerable.Range(5, 6).Select(step => step * 10)
                                 .Where(value => chargeControls.Bounds.AllowsTarget(value)))
                    {
                        picker.Items.Add(new ComboBoxItem
                        {
                            Content = value.ToString(CultureInfo.InvariantCulture) + "%",
                            Tag = value
                        });
                    }

                    var selected = step.Parameters.TryGetValue("percent", out var percent)
                        && int.TryParse(percent, NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var currentPercent)
                            ? currentPercent : (int?)null;
                    if (selected is { } chosen)
                    {
                        picker.SelectedIndex = picker.Items
                            .OfType<ComboBoxItem>()
                            .Select((item, itemIndex) => (item, itemIndex))
                            .Where(entry => entry.item.Tag is int value && value == chosen)
                            .Select(entry => entry.itemIndex)
                            .DefaultIfEmpty(-1)
                            .First();
                    }

                    var priming = true;
                    picker.SelectionChanged += (_, _) =>
                    {
                        if (priming
                            || picker.SelectedItem is not ComboBoxItem { Tag: int value })
                        {
                            return;
                        }

                        steps[position] = WithParameter(steps[position], "percent",
                            value.ToString(CultureInfo.InvariantCulture));
                        Validate();
                    };
                    priming = false;
                    picker.IsEnabled = picker.Items.Count > 0;
                    labels.Children.Add(picker);
                }
                else if (step.Command == CommandCase.StartEngine)
                {
                    var minutes = step.Parameters.TryGetValue("minutes", out var raw)
                        && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var parsed) ? Math.Clamp(parsed, 1, 15) : 15;
                    var picker = new NumberBox
                    {
                        Header = Localized("PlanRoutineEngineMinutes", "Engine run time (minutes)"),
                        Minimum = 1,
                        Maximum = 15,
                        Value = minutes,
                        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                        MinWidth = 160
                    };
                    picker.ValueChanged += (_, _) =>
                    {
                        if (!double.IsFinite(picker.Value))
                        {
                            return;
                        }

                        var value = Math.Clamp(
                            (int)Math.Round(picker.Value, MidpointRounding.AwayFromZero), 1, 15);
                        steps[position] = WithParameter(steps[position], "minutes",
                            value.ToString(CultureInfo.InvariantCulture));
                        Validate();
                    };
                    labels.Children.Add(picker);
                }

                grid.Children.Add(labels);
                var actions = new NowWrapPanel
                {
                    HorizontalSpacing = 4,
                    VerticalSpacing = 4,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                var up = new Button
                {
                    Content = "\u2191",
                    Style = StyleFor("HisTextButtonStyle"),
                    IsEnabled = position > 0
                };
                var down = new Button
                {
                    Content = "\u2193",
                    Style = StyleFor("HisTextButtonStyle"),
                    IsEnabled = position < steps.Count - 1
                };
                var remove = new Button
                {
                    Content = "−",
                    Style = StyleFor("HisTextButtonStyle")
                };
                up.Click += (_, _) =>
                {
                    (steps[position - 1], steps[position]) = (steps[position], steps[position - 1]);
                    RebuildSteps();
                    Validate();
                };
                down.Click += (_, _) =>
                {
                    (steps[position + 1], steps[position]) = (steps[position], steps[position + 1]);
                    RebuildSteps();
                    Validate();
                };
                remove.Click += (_, _) =>
                {
                    steps.RemoveAt(position);
                    RebuildSteps();
                    Validate();
                };
                AutomationProperties.SetName(up, Localized("PlanMoveStepUp", "Move step up"));
                AutomationProperties.SetName(down, Localized("PlanMoveStepDown", "Move step down"));
                AutomationProperties.SetName(remove, Localized("PlanRemoveStep", "Remove step"));
                actions.Children.Add(up);
                actions.Children.Add(down);
                actions.Children.Add(remove);
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
                stepPanel.Children.Add(grid);
            }

            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text)
                && steps.Count is >= 1 and <= 16;
        }

        void Validate()
        {
            var trimmed = name.Text.Trim();
            string? error = null;
            if (trimmed.Length == 0)
            {
                error = Localized("PlanRoutineNameRequired", "Enter a routine name.");
            }
            else if (steps.Count == 0)
            {
                error = Localized("PlanRoutineStepsRequired", "Add at least one step.");
            }
            else if (steps.Count > 16)
            {
                error = Localized("PlanRoutineTooManySteps", "A routine can hold at most 16 steps.");
            }
            else
            {
                foreach (var step in steps)
                {
                    if (!CommandParameters.Validate(step.Command, step.Parameters, out var reason))
                    {
                        error = reason;
                        break;
                    }

                    if (step.Command != CommandCase.SetChargeTarget
                        || !step.Parameters.TryGetValue("percent", out var percent)
                        || !int.TryParse(percent, NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var value))
                    {
                        continue;
                    }

                    if (!chargeControls.Bounds.AllowsTarget(value) || value % 10 != 0)
                    {
                        error = string.Format(
                            CultureInfo.CurrentCulture,
                            Localized("PlanRoutineTargetOutOfRange",
                                "The charge target must be between {0} and {1} percent on this vehicle, in steps of 10."),
                            chargeControls.Bounds.TargetRange.Lower,
                            chargeControls.Bounds.TargetRange.Upper);
                        break;
                    }
                }
            }

            validation.Text = error ?? string.Empty;
            validation.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = error is null;
        }

        addButton.IsEnabled = choices.Count > 0;
        addButton.Click += (_, _) =>
        {
            if (addChoice.SelectedItem is not ComboBoxItem { Tag: PlanRoutineStepDraft choice })
            {
                return;
            }

            steps.Add(new PlanRoutineStepDraft(choice.Command,
                choice.Parameters.ToDictionary(
                    pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)));
            addChoice.SelectedIndex = -1;
            RebuildSteps();
            Validate();
        };
        name.TextChanged += (_, _) => Validate();
        RebuildSteps();
        Validate();

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-editor", exception);
            return;
        }

        if (result == ContentDialogResult.Secondary && initial is not null
            && Application.Current is App deleteApp)
        {
            var confirm = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = ActualTheme,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = Localized("PlanDeleteRoutineTitle", "Delete this routine?"),
                Content = initial.Name,
                PrimaryButtonText = Localized("PlanDeleteRoutine", "Delete routine"),
                CloseButtonText = Localized("Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            if (!deleteApp.DeletePlanRoutine(this, initial.Id))
            {
                ApplyRoutineFeedback(
                    Localized("PlanRoutineDeleteFailed", "The routine could not be deleted."), false);
            }

            return;
        }

        if (result != ContentDialogResult.Primary || Application.Current is not App app)
        {
            return;
        }

        var draft = new PlanRoutineDraft(
            initial?.Id ?? Guid.NewGuid().ToString("N"),
            name.Text.Trim(),
            steps.ToArray());
        if (!app.SavePlanRoutine(this, draft))
        {
            ApplyRoutineFeedback(
                Localized("PlanRoutineSaveFailed", "The routine could not be saved."), false);
        }
    }

    private async void RoutineRunClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RoutineRunClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("routine-run-click", exception,
                () => ApplyCommandFeedback(Localized("PlanActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log."), false));
        }
    }

    private async Task RoutineRunClickCoreAsync(object sender, RoutedEventArgs e)
    {
        if (planRoutineBusy
            || (sender as FrameworkElement)?.DataContext is not PlanRoutineRow row
            || XamlRoot is not { } root)
        {
            return;
        }

        var draft = (Application.Current as App)?.ReadPlanRoutine(row.Id);
        var body = new StackPanel { Spacing = 6, MinWidth = 300 };
        body.Children.Add(new TextBlock
        {
            Text = Localized("PlanRunRoutineSteps",
                "These steps are sent to the vehicle in order:"),
            Style = StyleFor("HisBodyTextStyle"),
            TextWrapping = TextWrapping.Wrap
        });
        if (draft is not null)
        {
            foreach (var (step, index) in draft.Steps.Select((step, index) => (step, index)))
            {
                body.Children.Add(new TextBlock
                {
                    Text = (index + 1).ToString(CultureInfo.CurrentCulture) + ". "
                        + RoutineStepLabel(step),
                    Style = StyleFor("HisLabelTextStyle"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        body.Children.Add(new TextBlock
        {
            Text = Localized("PlanRunRoutineApproval",
                "A step that unlocks the car, opens windows or the tailgate, or starts the engine asks for approval when its turn comes. A failed step stops the rest."),
            Style = StyleFor("HisLabelTextStyle"),
            TextWrapping = TextWrapping.Wrap
        });
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ActualTheme,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Localized("PlanRunRoutineTitle", "Run {0}?", row.Name),
            Content = body,
            PrimaryButtonText = Localized("PlanRunRoutineConfirm", "Run routine"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-routine-confirm", exception);
            return;
        }

        if (Application.Current is App app)
        {
            AsyncFaults.FireAndForget("run-plan-routine", () => app.RunPlanRoutineAsync(this, row.Id));
        }
        else
        {
            ApplyRoutineFeedback(
                Localized("PlanRoutineUnavailable", "This routine is no longer available."), false);
        }
    }

    private void RefreshPlanChargerSchedule()
    {
        var placed = Composed(TabItemId.ControlsCharging);
        var hasTimers = planChargerSchedule is { Items.Count: > 0 };
        var show = placed && (hasTimers || chargerTimerWritable);
        ChargerScheduleSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ChargerScheduleList.ItemsSource = null;
        ChargerScheduleEmpty.Visibility = Visibility.Collapsed;
        ChargerTimerAddButton.Visibility = placed && chargerTimerWritable && !chargerTimerEditorOpen
            ? Visibility.Visible : Visibility.Collapsed;
        ChargerTimerEditor.Visibility = ChargerTimerVisible();
        if (!show)
        {
            return;
        }

        ChargerScheduleCaption.Text = planChargerSchedule is { } schedule
            ? Localized("PlanChargerScheduleCaption", "Timers reported by {0}.", schedule.Source)
            : Localized("PlanChargerScheduleWritableCaption",
                "This charger accepts a one-time timer from Hisingen.");
        ChargerScheduleHeading.Text = Localized("PlanChargerScheduleHeading", "Charger timers");
        if (planChargerSchedule is { Items.Count: > 0 } loaded)
        {
            ChargerScheduleList.ItemsSource = loaded.Items
                .Select((item, index) => new PlanChargerScheduleRow
                {
                    Name = Localized("PlanChargerTimer", "Timer {0}", index + 1),
                    DetailText = item.TimeRangeText + " · " + RepeatDaysText(item.RepeatDays)
                        + " · " + (item.Enabled
                            ? Localized("PlanChargerTimerOn", "On")
                            : Localized("PlanChargerTimerOff", "Off")),
                    RepeatText = RepeatDaysText(item.RepeatDays),
                    AutomationName = string.Format(
                        CultureInfo.CurrentCulture,
                        Localized("PlanChargerTimerName", "Timer {0}, {1}, {2}, {3}"),
                        index + 1,
                        item.TimeRangeText,
                        item.Enabled
                            ? Localized("PlanChargerTimerOn", "On")
                            : Localized("PlanChargerTimerOff", "Off"),
                        RepeatDaysText(item.RepeatDays))
                })
                .ToArray();
        }
        else
        {
            ChargerScheduleEmpty.Text = Localized("PlanChargerScheduleEmpty",
                "No timers are saved on this charger.");
            ChargerScheduleEmpty.Visibility = Visibility.Visible;
        }

        UpdateChargerTimerPreview();
    }

    private Visibility ChargerTimerVisible() =>
        chargerTimerWritable && chargerTimerEditorOpen ? Visibility.Visible : Visibility.Collapsed;

    private string RepeatDaysText(IReadOnlyList<int>? days)
    {
        if (days is not { Count: > 0 } || days.Count == 7)
        {
            return Localized("PlanChargerEveryDay", "Every day");
        }

        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        return string.Join(", ", days
            .Where(day => day is >= 1 and <= 7)
            .OrderBy(day => day)
            .Select(day => format.GetAbbreviatedDayName((DayOfWeek)(day % 7))));
    }

    private void ChargerTimerAddClick(object sender, RoutedEventArgs e)
    {
        chargerTimerEditorOpen = true;
        ChargerTimerFeedback.Visibility = Visibility.Collapsed;
        RefreshPlanChargerSchedule();
        ChargerTimerStartPicker.Focus(FocusState.Programmatic);
    }

    private void ChargerTimerCancelClick(object sender, RoutedEventArgs e)
    {
        chargerTimerEditorOpen = false;
        ChargerTimerFeedback.Visibility = Visibility.Collapsed;
        RefreshPlanChargerSchedule();
    }

    private void ChargerTimerSaveClick(object sender, RoutedEventArgs e)
    {
        if (chargerTimerBusy)
        {
            return;
        }

        if (BuildChargerTimerDraft() is not { } draft)
        {
            ChargerTimerFeedback.Text = Localized("PlanChargerTimerInvalid",
                "Choose a start and an end that are not the same time.");
            ChargerTimerFeedback.Visibility = Visibility.Visible;
            return;
        }

        if (ChargerTimerSaveRequested is not { } handler)
        {
            // Nothing is listening, so no answer would ever clear the busy state.
            ChargerTimerFeedback.Text = Localized("PlanChargerTimerUnavailable",
                "Saving a timer is not available right now.");
            ChargerTimerFeedback.Visibility = Visibility.Visible;
            return;
        }

        chargerTimerBusy = true;
        ChargerTimerSaveButton.IsEnabled = false;
        ChargerTimerFeedback.Text = Localized("PlanChargerTimerSaving", "Saving the timer to the charger…");
        ChargerTimerFeedback.Visibility = Visibility.Visible;
        handler(this, draft);
    }

    private PlanChargerTimerDraft? BuildChargerTimerDraft()
    {
        var start = ChargerTimerStartPicker.SelectedTime ?? TimeSpan.FromHours(22);
        var end = ChargerTimerEndPicker.SelectedTime ?? TimeSpan.FromHours(6);
        if (start == end)
        {
            return null;
        }

        var days = chargerTimerDayButtons
            .Where(button => button.IsChecked == true && button.Tag is int)
            .Select(button => (int)button.Tag)
            .Distinct()
            .OrderBy(day => day)
            .ToArray();
        return new PlanChargerTimerDraft(
            start.Hours,
            start.Minutes,
            end.Hours,
            end.Minutes,
            days,
            ChargerTimerEnabledSwitch.IsOn,
            planChargerSchedule?.Items.Count ?? 0);
    }

    private void UpdateChargerTimerPreview()
    {
        var start = ChargerTimerStartPicker.SelectedTime ?? TimeSpan.FromHours(22);
        var end = ChargerTimerEndPicker.SelectedTime ?? TimeSpan.FromHours(6);
        var days = chargerTimerDayButtons
            .Where(button => button.IsChecked == true && button.Tag is int)
            .Select(button => (int)button.Tag)
            .OrderBy(day => day)
            .ToArray();
        var dayText = days.Length == 7
            ? Localized("PlanChargerEveryDay", "Every day")
            : days.Length == 0
                ? Localized("PlanChargerEveryDay", "Every day")
                : string.Join(", ", days.Select(day =>
                    CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(
                        (DayOfWeek)(day % 7))));
        ChargerTimerPreview.Text = string.Format(
            CultureInfo.CurrentCulture,
            Localized("PlanChargerTimerPreview",
                "{0} · {1:00}:{2:00}–{3:00}:{4:00} · {5}"),
            dayText,
            start.Hours,
            start.Minutes,
            end.Hours,
            end.Minutes,
            ChargerTimerEnabledSwitch.IsOn
                ? Localized("PlanChargerTimerOn", "On")
                : Localized("PlanChargerTimerOff", "Off"));
        AutomationProperties.SetName(ChargerTimerPreview, ChargerTimerPreview.Text);
    }
}

/// <summary>
/// The feature gate the schedule editor and both authoring buttons share with
/// <see cref="CommandFeature"/>. A kind is offered only when the command it would send is enabled,
/// so the page never authors a timer the command authority will refuse.
/// </summary>
public static class PlanScheduleGate
{
    public static bool Allows(ScheduleKind kind, IReadOnlySet<string> enabledFeatures)
    {
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        var command = kind switch
        {
            ScheduleKind.GlobalCharging => CommandCase.SetGlobalChargeTimer,
            ScheduleKind.Climate => CommandCase.SetClimateTimer,
            _ => (CommandCase?)null
        };
        return command is not { } value
            || CommandFeature.For(value) is not { } feature
            || enabledFeatures.Contains(AppFeatures.Id(feature));
    }

    public static IReadOnlySet<ScheduleKind> Filter(
        IEnumerable<ScheduleKind> kinds, IReadOnlySet<string> enabledFeatures)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.Where(kind => Allows(kind, enabledFeatures)).ToHashSet();
    }
}

/// <summary>
/// A timer write stays queued at the car service until the car reports the timer back. The page
/// records the schedule it sent, keeps the note through refreshes, and clears it only when a
/// matching schedule arrives or a bounded lifetime expires. A null schedule list cannot prove the
/// write landed, so the note stays until a reading arrives or the lifetime runs out.
/// </summary>
public sealed class PlanTimerUpdateState
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private Pending? pending;

    public bool IsQueued(DateTimeOffset now) =>
        pending is { } value && now >= value.RecordedAt && now - value.RecordedAt < Lifetime;

    public void Record(PlanSchedule schedule, bool delete, DateTimeOffset now) =>
        pending = new Pending(schedule, delete, now);

    public void Clear() => pending = null;

    /// <summary>Returns true while the write is still queued after observing a reported list.</summary>
    public bool Observe(IReadOnlyList<PlanSchedule>? reported, DateTimeOffset now)
    {
        if (pending is not { } value)
        {
            return false;
        }

        if (!IsQueued(now))
        {
            pending = null;
            return false;
        }

        if (reported is null)
        {
            return true;
        }

        var present = reported.Any(schedule => Matches(value.Schedule, schedule));
        if (value.Delete ? !present : present)
        {
            pending = null;
            return false;
        }

        return true;
    }

    private static bool Matches(PlanSchedule expected, PlanSchedule reported)
    {
        if (expected.Kind != reported.Kind)
        {
            return false;
        }

        if (expected.Kind == ScheduleKind.GlobalCharging)
        {
            return expected.StartHour == reported.StartHour
                && expected.StartMinute == reported.StartMinute
                && expected.EndHour == reported.EndHour
                && expected.EndMinute == reported.EndMinute
                && expected.IsActive == reported.IsActive;
        }

        // An edit keeps the backend id; a new timer gets one from the service. Match a new timer
        // by its wall time, weekdays and enabled state instead of requiring an id it never had.
        if (expected.BackendId is { Length: > 0 } id
            && !string.Equals(id, reported.BackendId, StringComparison.Ordinal))
        {
            return false;
        }

        if (expected.Index is { } index && reported.Index != index)
        {
            return false;
        }

        return expected.StartHour == reported.StartHour
            && expected.StartMinute == reported.StartMinute
            && expected.IsActive == reported.IsActive
            && WeekdaysEqual(expected.Weekdays, reported.Weekdays);
    }

    private static bool WeekdaysEqual(
        IReadOnlyList<PlanWeekday>? left, IReadOnlyList<PlanWeekday>? right)
    {
        var first = left ?? [];
        var second = right ?? [];
        return first.Count == second.Count
            && first.OrderBy(day => (int)day).SequenceEqual(second.OrderBy(day => (int)day));
    }

    private sealed record Pending(PlanSchedule Schedule, bool Delete, DateTimeOffset RecordedAt);
}
