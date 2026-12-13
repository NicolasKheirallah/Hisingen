using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using AutomationReportCadence = Hisingen.Persistence.Automation.ReportCadence;

namespace Hisingen.App.Views.Settings;

/// <summary>Rule authoring on top of AutomationRuleStore and AutomationEngine. The editor writes
/// rules through the store, never dispatches a command itself, and "Run now" is a host request
/// with a reported outcome. A store or host that cannot answer leaves the rule saved but silent.
/// Every rule type is authored here: plain triggers, calendar preconditioning, planner auto-start,
/// fleet broadcasts and recurring reports, each with its target, consent and validation reason.
/// </summary>
internal sealed class AutomationSection
{
    private static readonly CommandCase[] Commands = Enum.GetValues<CommandCase>()
        .Where(command => !CommandRisk.RequiresConfirmation(command))
        .ToArray();

    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly AutomationRuleStore store;
    private readonly StackPanel rules;
    private readonly StackPanel editor;
    private readonly TextBlock status;
    private readonly ComboBox ruleKind;
    private readonly ComboBox target;
    private readonly ComboBox triggerKind;
    private readonly ComboBox command;
    private readonly ComboBox reportCadence;
    private readonly StackPanel commandFields;
    private readonly StackPanel triggerFields;
    private readonly StackPanel fleetFields;
    private readonly ToggleSwitch fleetOptIn;
    private readonly ToggleSwitch enabled;
    private readonly CheckBox confirmed;
    private readonly Dictionary<string, TextBox> fields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextBox> parameters = new(StringComparer.Ordinal);
    private readonly Dictionary<DayOfWeek, CheckBox> weekdays = [];
    private readonly Dictionary<string, CheckBox> vehicleOptIns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> calendarChecks = new(StringComparer.Ordinal);
    private StackPanel? calendarPanel;
    private TextBox? calendarIdsBox;
    private FrameworkElement? reportCadenceRow;
    private IReadOnlyList<(string Id, string Name)> calendars = [];
    private string lastSavedSignature = string.Empty;
    private long lastSavedAt;
    private StackPanel? triggerSection;
    private StackPanel? commandSection;

    public AutomationSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;
        store = context.AutomationRules ?? CreateDefaultStore();

        rules = new StackPanel { Spacing = 8 };
        status = Status();
        ruleKind = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Automation.RuleKind", "Rule type"),
            Enum.GetValues<AutomationRuleKind>()
                .Select(kind => (KindName(kind), kind)).ToList(),
            AutomationRuleKind.Trigger);
        target = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Automation.Target", "Vehicle"),
            TargetOptions(),
            AutomationTarget.Empty);
        triggerKind = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Automation.Trigger", "Trigger"),
            new[]
            {
                (SettingsUi.Loc("Settings.Automation.Schedule", "Schedule"), "schedule"),
                (SettingsUi.Loc("Settings.Automation.Geofence", "Arrival / departure"), "geofence"),
                (SettingsUi.Loc("Settings.Automation.Calendar", "Calendar event"), "calendar"),
                (SettingsUi.Loc("Settings.Automation.Price", "Price threshold"), "price")
            },
            "schedule");
        command = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Automation.Command", "Command"),
            Commands.Select(value => (SplitName(value.ToString()), (object)value)).ToList(),
            (object)CommandCase.StartClimate);
        reportCadence = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Automation.ReportCadence", "Report period"),
            new[]
            {
                (SettingsUi.Loc("Settings.Automation.Weekly", "Weekly"), AutomationReportCadence.Weekly),
                (SettingsUi.Loc("Settings.Automation.Monthly", "Monthly"), AutomationReportCadence.Monthly)
            },
            AutomationReportCadence.Weekly);
        triggerFields = new StackPanel { Spacing = 8 };
        commandFields = new StackPanel { Spacing = 8 };
        fleetFields = new StackPanel { Spacing = 8 };
        fleetOptIn = SettingsUi.Toggle(
            SettingsUi.Loc("Settings.Automation.FleetOptIn", "Send to the fleet"),
            false,
            SettingsUi.Loc("Settings.Automation.FleetOptInHelp",
                "A fleet rule also needs at least one vehicle opted in below."));
        enabled = SettingsUi.Toggle(
            SettingsUi.Loc("Settings.Automation.RuleEnabled", "Enabled"), true);
        confirmed = new CheckBox
        {
            Content = SettingsUi.Loc("Settings.Automation.ConfirmOnce",
                "I confirm this rule may run without asking me each time")
        };
        AutomationProperties.SetName(
            confirmed, SettingsUi.Loc("Settings.Automation.ConfirmOnce",
                "I confirm this rule may run without asking me each time"));

        BuildFleetFields();
        editor = BuildEditor();
        RefreshRules();

        Content = SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Automation.Enable", "Allow automations"),
                MasterToggle(),
                SettingsUi.Loc("Settings.Automation.Note",
                    "Off by default. No rule runs until this is on.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Automation.CalendarPrecondition", "Calendar preconditioning"),
                PreferenceToggle(SettingsPreferences.CalendarPreconditioning,
                    SettingsUi.Loc("Settings.Automation.CalendarPrecondition", "Calendar preconditioning")),
                SettingsUi.Loc("Settings.Automation.CalendarPreconditionNote",
                    "Saved. A calendar reader must be wired for a rule to fire.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Automation.PlannerAutoStart", "Planner auto-start"),
                PreferenceToggle(SettingsPreferences.PlannerAutoStart,
                    SettingsUi.Loc("Settings.Automation.PlannerAutoStart", "Planner auto-start")),
                SettingsUi.Loc("Settings.Automation.PlannerAutoStartNote",
                    "Consent for the planner to start charging. The host applies it.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Automation.KeepAwake", "Keep the machine awake"),
                PreferenceToggle(SettingsPreferences.PlannerKeepAwake,
                    SettingsUi.Loc("Settings.Automation.KeepAwake", "Keep the machine awake")),
                SettingsUi.Loc("Settings.Automation.KeepAwakeNote",
                    "Only meaningful while planner auto-start is on.")),
            SettingsUi.Label(SettingsUi.Loc("Settings.Automation.Rules", "Rules"), "HisBodyTextStyle"),
            rules,
            editor,
            status);
        AsyncFaults.FireAndForget("load-calendars", () => LoadCalendarsAsync());
    }

    public event EventHandler<AutomationRunArgs>? RunRequested;

    public UIElement Content { get; }

    private static TextBlock Status()
    {
        var block = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(block, AutomationLiveSetting.Polite);
        return block;
    }

    private static AutomationRuleStore CreateDefaultStore()
    {
        var directory = AppDataDirectory.Current;
        Directory.CreateDirectory(directory);
        // Same file the composition root opens, so authored rules reach the engine.
        return new AutomationRuleStore(Path.Combine(directory, "automation.sqlite3"));
    }

    private ToggleSwitch MasterToggle()
    {
        var toggle = PreferenceToggle(PreferenceKeys.AutomationEnabled,
            SettingsUi.Loc("Settings.Automation.Enable", "Allow automations"));
        toggle.Toggled += (_, _) => RefreshRules();
        return toggle;
    }

    private ToggleSwitch PreferenceToggle(PreferenceDescriptor<bool> descriptor, string label)
    {
        var toggle = SettingsUi.Toggle(label, preferences.Get(descriptor));
        toggle.Toggled += (_, _) => preferences.Set(descriptor, toggle.IsOn);
        return toggle;
    }

    private StackPanel BuildEditor()
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.Automation.NewRule", "New rule"), "HisBodyTextStyle"));
        panel.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.RuleKind", "Rule type"), ruleKind,
            SettingsUi.Loc("Settings.Automation.RuleKindNote",
                "Broadcasts and reports use the fleet opt-in below instead of a trigger.")));
        panel.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.Target", "Vehicle"), target,
            SettingsUi.Loc("Settings.Automation.TargetNote",
                "Selected car follows the garage; a named car only runs while it is selected.")));

        triggerSection = new StackPanel { Spacing = 8 };
        triggerSection.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.Trigger", "Trigger"), triggerKind));
        triggerSection.Children.Add(triggerFields);
        panel.Children.Add(triggerSection);

        commandSection = new StackPanel { Spacing = 8 };
        commandSection.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.Command", "Command"), command,
            SettingsUi.Loc("Settings.Automation.CommandNote",
                "Only routine commands are listed. Commands that need an interactive confirmation cannot run unattended.")));
        commandSection.Children.Add(commandFields);
        panel.Children.Add(commandSection);

        panel.Children.Add(fleetFields);
        panel.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.Confirm", "Confirmation"),
            confirmed,
            SettingsUi.Loc("Settings.Automation.ConfirmNote",
                "Required for planner auto-start, broadcasts and recurring reports.")));
        panel.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.RuleEnabled", "Enabled"), enabled));
        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Automation.SaveRule", "Save rule"),
            SettingsUi.Loc("Settings.Automation.SaveRuleHelp",
                "Validate and store this rule in the local rule database."));
        save.Click += (_, _) => SaveRule();
        panel.Children.Add(save);

        ruleKind.SelectionChanged += (_, _) => UpdateEditorForKind();
        triggerKind.SelectionChanged += (_, _) => BuildTriggerFields();
        command.SelectionChanged += (_, _) => BuildCommandFields();
        BuildTriggerFields();
        BuildCommandFields();
        UpdateEditorForKind();
        return panel;
    }

    private void BuildFleetFields()
    {
        fleetFields.Children.Clear();
        vehicleOptIns.Clear();
        fleetFields.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.Automation.Fleet", "Fleet delivery"),
            "HisBodyTextStyle"));
        fleetFields.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.FleetOptIn", "Send to the fleet"),
            fleetOptIn,
            SettingsUi.Loc("Settings.Automation.FleetOptInHelp",
                "A fleet rule also needs at least one vehicle opted in below.")));
        reportCadenceRow = SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.ReportCadence", "Report period"),
            reportCadence,
            SettingsUi.Loc("Settings.Automation.ReportCadenceNote",
                "Weekly reports start on Monday; monthly reports cover the calendar month. "
                + "Report banners use the Daily summary notification switch."));
        fleetFields.Children.Add(reportCadenceRow);
        fleetFields.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.Automation.FleetVehicles", "Vehicles that opt in"),
            "HisLabelTextStyle", muted: true));
        if (context.Vehicles.Count == 0)
        {
            fleetFields.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Automation.NoVehicles",
                    "No connected vehicles are available. A fleet rule stays invalid until one opts in."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var vehicle in context.Vehicles)
        {
            var label = VehicleLabel(vehicle.Label, vehicle.Provider, vehicle.Vin);
            var check = new CheckBox { Content = label };
            AutomationProperties.SetName(check, label);
            vehicleOptIns[vehicle.Vin] = check;
            fleetFields.Children.Add(check);
        }
    }

    private void UpdateEditorForKind()
    {
        var kind = SettingsUi.Selected<AutomationRuleKind>(ruleKind);
        var usesTrigger = kind is not (AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport);
        if (triggerSection is not null)
        {
            triggerSection.Visibility = usesTrigger ? Visibility.Visible : Visibility.Collapsed;
        }

        if (commandSection is not null)
        {
            commandSection.Visibility = kind == AutomationRuleKind.RecurringReport
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        fleetFields.Visibility = kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (reportCadenceRow is not null)
        {
            reportCadenceRow.Visibility = kind == AutomationRuleKind.RecurringReport
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        triggerKind.IsEnabled = kind != AutomationRuleKind.CalendarPreconditioning;
        if (kind == AutomationRuleKind.CalendarPreconditioning)
        {
            SelectTrigger("calendar");
        }
        else if (kind == AutomationRuleKind.PlannerAutoStart
            && SettingsUi.Selected<string>(triggerKind) is "geofence" or "calendar")
        {
            SelectTrigger("schedule");
        }
    }

    private void SelectTrigger(string value)
    {
        for (var index = 0; index < triggerKind.Items.Count; index++)
        {
            if (triggerKind.Items[index] is ComboBoxItem { Tag: string candidate }
                && string.Equals(candidate, value, StringComparison.Ordinal))
            {
                if (triggerKind.SelectedIndex != index)
                {
                    triggerKind.SelectedIndex = index;
                }

                return;
            }
        }
    }

    private void BuildTriggerFields()
    {
        triggerFields.Children.Clear();
        fields.Clear();
        weekdays.Clear();
        calendarChecks.Clear();
        calendarPanel = null;
        calendarIdsBox = null;
        var kind = SettingsUi.Selected<string>(triggerKind) ?? "schedule";
        switch (kind)
        {
            case "schedule":
                AddField("hour", SettingsUi.Loc("Settings.Automation.Hour", "Hour (0–23)"), "8");
                AddField("minute", SettingsUi.Loc("Settings.Automation.Minute", "Minute (0–59)"), "0");
                var chips = new StackPanel { Spacing = 4 };
                var dayFormat = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat;
                foreach (var day in OrderedWeekdays(dayFormat))
                {
                    var chip = new CheckBox { Content = dayFormat.GetDayName(day) };
                    AutomationProperties.SetName(chip, chip.Content?.ToString() ?? day.ToString());
                    weekdays[day] = chip;
                    chips.Children.Add(chip);
                }

                triggerFields.Children.Add(SettingsUi.Label(
                    SettingsUi.Loc("Settings.Automation.Weekdays", "Weekdays (none means every day)"),
                    "HisLabelTextStyle", muted: true));
                triggerFields.Children.Add(chips);
                break;
            case "geofence":
                // No default coordinates: 0, 0 is a real place in the Atlantic, not "unknown", so
                // a geofence is saved only from values the reader typed.
                AddField("latitude", SettingsUi.Loc("Settings.Automation.Latitude", "Latitude"), string.Empty);
                AddField("longitude", SettingsUi.Loc("Settings.Automation.Longitude", "Longitude"), string.Empty);
                AddField("radius", SettingsUi.Loc("Settings.Automation.Radius", "Radius (m)"), "500");
                var geofenceEvent = SettingsUi.Choice(
                    SettingsUi.Loc("Settings.Automation.Event", "Crossing"),
                    new[]
                    {
                        (SettingsUi.Loc("Settings.Automation.Arrival", "Arrival"), GeofenceEvent.Entry),
                        (SettingsUi.Loc("Settings.Automation.Departure", "Departure"), GeofenceEvent.Exit)
                    },
                    GeofenceEvent.Entry);
                fields["event"] = new TextBox { Text = "Entry" };
                geofenceEvent.SelectionChanged += (_, _) =>
                    fields["event"].Text = SettingsUi.Selected<GeofenceEvent>(geofenceEvent).ToString();
                triggerFields.Children.Add(SettingsUi.Row(
                    SettingsUi.Loc("Settings.Automation.Event", "Crossing"), geofenceEvent));
                break;
            case "calendar":
                AddField("lead", SettingsUi.Loc("Settings.Automation.Lead", "Minutes before event"), "15");
                calendarPanel = new StackPanel { Spacing = 4 };
                calendarIdsBox = SettingsUi.TextBox(
                    SettingsUi.Loc("Settings.Automation.CalendarIds", "Calendar IDs"), string.Empty);
                fields["calendarIds"] = calendarIdsBox;
                triggerFields.Children.Add(SettingsUi.Label(
                    SettingsUi.Loc("Settings.Automation.Calendars", "Calendars (none means every readable calendar)"),
                    "HisLabelTextStyle", muted: true));
                triggerFields.Children.Add(calendarPanel);
                triggerFields.Children.Add(SettingsUi.Row(
                    SettingsUi.Loc("Settings.Automation.CalendarIds", "Calendar IDs"), calendarIdsBox,
                    SettingsUi.Loc("Settings.Automation.CalendarIdsNote",
                        "Optional comma-separated IDs. Leave empty to watch every calendar the reader can read.")));
                PopulateCalendarChoices();
                break;
            case "price":
                AddField("threshold", SettingsUi.Loc("Settings.Automation.PriceLevel", "Price level"), string.Empty);
                var basis = SettingsUi.Choice(
                    SettingsUi.Loc("Settings.Automation.Basis", "Price basis"),
                    new[]
                    {
                        (SettingsUi.Loc("Settings.Automation.Retail", "Retail"), PriceBasis.Retail),
                        (SettingsUi.Loc("Settings.Automation.AllIn", "All-in"), PriceBasis.AllIn)
                    },
                    PriceBasis.Retail);
                fields["basis"] = new TextBox { Text = "Retail" };
                basis.SelectionChanged += (_, _) =>
                    fields["basis"].Text = SettingsUi.Selected<PriceBasis>(basis).ToString();
                triggerFields.Children.Add(SettingsUi.Row(
                    SettingsUi.Loc("Settings.Automation.Basis", "Price basis"), basis));
                break;
        }
    }

    private void PopulateCalendarChoices()
    {
        if (calendarPanel is null || calendarIdsBox is null)
        {
            return;
        }

        calendarPanel.Children.Clear();
        calendarChecks.Clear();
        if (calendars.Count == 0)
        {
            calendarPanel.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Automation.NoCalendars",
                    "Windows returned no calendars. Leave the IDs empty to use whatever the reader supplies."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var (id, name) in calendars)
        {
            var check = new CheckBox
            {
                Content = name,
                IsChecked = ParseCalendarIds().Contains(id, StringComparer.Ordinal)
            };
            AutomationProperties.SetName(check, name);
            check.Checked += (_, _) => SyncCalendarBox();
            check.Unchecked += (_, _) => SyncCalendarBox();
            calendarChecks[id] = check;
            calendarPanel.Children.Add(check);
        }
    }

    private void SyncCalendarBox()
    {
        if (calendarIdsBox is null)
        {
            return;
        }

        calendarIdsBox.Text = string.Join(", ", calendarChecks
            .Where(entry => entry.Value.IsChecked == true)
            .Select(entry => entry.Key));
    }

    private void BuildCommandFields()
    {
        commandFields.Children.Clear();
        parameters.Clear();
        if (command.SelectedItem is null)
        {
            return;
        }

        var commandCase = SettingsUi.Selected<CommandCase>(command);

        var specs = CommandParameters.For(commandCase);
        if (specs.Count == 0)
        {
            return;
        }

        commandFields.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.Automation.Parameters", "Command parameters"),
            "HisLabelTextStyle", muted: true));
        foreach (var spec in specs)
        {
            var value = spec.Example ?? string.Empty;
            var box = SettingsUi.TextBox(spec.Description, value);
            parameters[spec.Name] = box;
            commandFields.Children.Add(SettingsUi.Row(
                spec.Name, box, spec.Description));
        }
    }

    private void AddField(string key, string label, string value)
    {
        var box = SettingsUi.TextBox(label, value);
        fields[key] = box;
        triggerFields.Children.Add(SettingsUi.Row(label, box));
    }

    private void SaveRule()
    {
        if (ruleKind.SelectedItem is null || command.SelectedItem is null)
        {
            status.Text = SettingsUi.Loc("Settings.Automation.InvalidRule",
                "Check the rule values and try again.");
            return;
        }

        var kind = SettingsUi.Selected<AutomationRuleKind>(ruleKind);
        var commandCase = kind == AutomationRuleKind.RecurringReport
            ? CommandCase.Lock
            : SettingsUi.Selected<CommandCase>(command);

        AutomationTrigger trigger;
        try
        {
            trigger = kind switch
            {
                AutomationRuleKind.CalendarPreconditioning =>
                    CalendarEventTrigger.Create(Whole("lead", 1, 1_440)),
                AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport =>
                    new ScheduleTrigger(0, 0, new HashSet<DayOfWeek>()),
                _ => SelectedTrigger()
            };
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            status.Text = SettingsUi.Loc("Settings.Automation.InvalidRule",
                "Check the trigger values and try again.");
            return;
        }
        catch (KeyNotFoundException)
        {
            status.Text = SettingsUi.Loc("Settings.Automation.InvalidRule",
                "Check the trigger values and try again.");
            return;
        }

        if (kind == AutomationRuleKind.PlannerAutoStart
            && trigger is not (ScheduleTrigger or PriceThresholdTrigger))
        {
            status.Text = SettingsUi.Loc("Settings.Automation.PlannerNeedsSchedule",
                "Planner auto-start needs a schedule or price trigger.");
            return;
        }

        var resolution = kind == AutomationRuleKind.RecurringReport
            ? AutomationParameters.Resolve(CommandCase.Lock, null)
            : AutomationParameters.Resolve(commandCase, CollectedParameters());
        if (!resolution.IsValid)
        {
            status.Text = resolution.Reason;
            return;
        }

        var lead = kind == AutomationRuleKind.CalendarPreconditioning
            ? Whole("lead", 1, 1_440)
            : 0;
        var rule = new AutomationRule
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = kind,
            Target = SettingsUi.Selected<AutomationTarget>(target),
            Trigger = trigger,
            Command = commandCase,
            Parameters = resolution.Values,
            LeadMinutes = lead,
            ConfirmedByOwner = confirmed.IsChecked == true,
            CalendarIds = trigger is CalendarEventTrigger ? ParseCalendarIds() : [],
            ReportCadence = SettingsUi.Selected<AutomationReportCadence>(reportCadence),
            FleetOptIn = fleetOptIn.IsOn,
            VehicleOptIns = CollectedOptIns(),
            Enabled = enabled.IsOn
        };
        if (!AutomationRuleValidator.TryValidate(rule, out var reason))
        {
            status.Text = Explain(reason);
            return;
        }

        // A second press on an unchanged form is a double-submit, not a second rule.
        var signature = string.Join("|", DescribeRule(rule), rule.Enabled, rule.ConfirmedByOwner,
            rule.LeadMinutes, string.Join(",", rule.CalendarIds),
            string.Join(",", rule.Parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + "=" + pair.Value)),
            string.Join(",", rule.VehicleOptIns.Keys.OrderBy(key => key, StringComparer.Ordinal)),
            rule.FleetOptIn);
        var now = Environment.TickCount64;
        if (string.Equals(signature, lastSavedSignature, StringComparison.Ordinal)
            && now - lastSavedAt < 3_000)
        {
            return;
        }

        try
        {
            var saved = store.Upsert(rule);
            status.Text = saved
                ? SettingsUi.Loc("Settings.Automation.RuleSaved", "Rule saved.")
                : SettingsUi.Loc("Settings.Automation.RuleRejected",
                    "The rule was rejected and nothing was saved.");
            if (saved)
            {
                lastSavedSignature = signature;
                lastSavedAt = now;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("automation-rule-save", exception);
            status.Text = SettingsUi.Loc("Settings.Automation.RuleRejected",
                "The rule was rejected and nothing was saved.");
        }

        RefreshRules();
    }

    private AutomationTrigger SelectedTrigger()
    {
        var kind = SettingsUi.Selected<string>(triggerKind) ?? "schedule";
        return kind switch
        {
            "schedule" => ScheduleTrigger.Create(
                Whole("hour", 0, 23), Whole("minute", 0, 59),
                weekdays.Where(entry => entry.Value.IsChecked == true).Select(entry => entry.Key)),
            "geofence" => GeofenceTrigger.Create(
                Decimal("latitude", -90, 90), Decimal("longitude", -180, 180),
                Decimal("radius", 1, 100_000),
                string.Equals(fields["event"].Text, "Exit", StringComparison.Ordinal)
                    ? GeofenceEvent.Exit : GeofenceEvent.Entry),
            "calendar" => CalendarEventTrigger.Create(Whole("lead", 1, 1_440)),
            "price" => new PriceThresholdTrigger(
                Decimal("threshold", 0, 1_000),
                string.Equals(fields["basis"].Text, "AllIn", StringComparison.Ordinal)
                    ? PriceBasis.AllIn : PriceBasis.Retail),
            _ => throw new InvalidOperationException("Unknown trigger kind")
        };
    }

    private IReadOnlyDictionary<string, string> CollectedParameters()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, box) in parameters)
        {
            if (!string.IsNullOrWhiteSpace(box.Text))
            {
                values[name] = box.Text.Trim();
            }
        }

        return values;
    }

    private IReadOnlyDictionary<string, bool> CollectedOptIns()
    {
        var values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (vin, check) in vehicleOptIns)
        {
            if (check.IsChecked == true)
            {
                values[vin.ToUpperInvariant()] = true;
            }
        }

        return values;
    }

    private IReadOnlyList<string> ParseCalendarIds()
    {
        if (!fields.TryGetValue("calendarIds", out var box) || string.IsNullOrWhiteSpace(box.Text))
        {
            return [];
        }

        return box.Text.Split(
                new[] { ',', ';' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private int Whole(string key, int min, int max)
    {
        if (!fields.TryGetValue(key, out var box) || !TryWhole(box.Text, min, max, out var value))
        {
            throw new FormatException();
        }

        return value;
    }

    /// <summary>
    /// Reads a whole number typed as plain digits. A sign, a decimal mark or a grouping mark is
    /// rejected rather than interpreted, so the result never depends on the Windows region.
    /// </summary>
    internal static bool TryWhole(string? text, int min, int max, out int value)
    {
        value = 0;
        if (!int.TryParse(
                text?.Trim(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed)
            || parsed < min || parsed > max)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    /// <summary>The seven weekdays starting at the reader's first day of the week.</summary>
    internal static IReadOnlyList<DayOfWeek> OrderedWeekdays(System.Globalization.DateTimeFormatInfo format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var first = (int)format.FirstDayOfWeek;
        return Enumerable.Range(0, 7).Select(offset => (DayOfWeek)((first + offset) % 7)).ToArray();
    }

    private double Decimal(string key, double min, double max)
    {
        if (!fields.TryGetValue(key, out var box) || !SettingsUi.TryDecimal(box.Text, out var value)
            || value < min || value > max)
        {
            throw new FormatException();
        }

        return value;
    }

    private void RefreshRules()
    {
        rules.Children.Clear();
        IReadOnlyList<AutomationRule> saved;
        try
        {
            saved = store.ReadAll();
        }
        catch (Exception)
        {
            saved = [];
            status.Text = SettingsUi.Loc("Settings.Automation.StoreUnreadable",
                "The rule database could not be read.");
        }

        if (saved.Count == 0)
        {
            rules.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Automation.NoRules", "No rules saved yet."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var rule in saved)
        {
            var toggle = SettingsUi.Toggle(
                SettingsUi.Loc("Settings.Automation.RuleEnabled", "Enabled"), rule.Enabled);
            var described = DescribeRule(rule);
            AutomationProperties.SetName(toggle, SettingsUi.Loc("Settings.Automation.RuleEnabled", "Enabled")
                + ": " + described);
            toggle.Toggled += (_, _) =>
            {
                if (toggle.IsOn != rule.Enabled)
                {
                    GuardedStore("automation-rule-enable", () => store.SetEnabled(rule.Id, toggle.IsOn));
                    RefreshRules();
                }
            };

            var delete = SettingsUi.Button(
                SettingsUi.Loc("Settings.Automation.DeleteRule", "Delete"),
                SettingsUi.Loc("Settings.Automation.DeleteRuleHelp", "Remove this rule."));
            AutomationProperties.SetName(delete, SettingsUi.Loc("Settings.Automation.DeleteRule", "Delete")
                + ": " + described);
            delete.Click += (_, _) => AsyncFaults.FireAndForget(
                "automation-rule-delete", () => DeleteAsync(rule, described, delete));

            var run = SettingsUi.Button(
                SettingsUi.Loc("Settings.Automation.RunNow", "Run now…"),
                SettingsUi.Loc("Settings.Automation.RunNowHelp",
                    "Dispatch this rule once now, even outside its schedule."));
            AutomationProperties.SetName(run, SettingsUi.Loc("Settings.Automation.RunNow", "Run now…")
                + ": " + described);
            run.Click += (_, _) => AsyncFaults.FireAndForget("run-automation-rule", () => RunAsync(rule, run));

            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(SettingsUi.Label(described));
            var disabled = DisabledReason(rule);
            if (disabled.Length > 0)
            {
                row.Children.Add(SettingsUi.Label(disabled, "HisLabelTextStyle", muted: true));
            }

            row.Children.Add(new NowWrapPanel { Children = { toggle, run, delete } });
            rules.Children.Add(SettingsUi.Rows(row));
        }
    }

    /// <summary>
    /// A rule removes itself from the database and cannot be recovered, so deletion asks first. The
    /// dialog defaults to Cancel, and a dialog that cannot open deletes nothing.
    /// </summary>
    private async Task DeleteAsync(AutomationRule rule, string described, Button button)
    {
        button.IsEnabled = false;
        try
        {
            if (!await ConfirmDeleteAsync(described, button.XamlRoot))
            {
                return;
            }

            GuardedStore("automation-rule-delete", () => store.Delete(rule.Id));
            RefreshRules();
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private static async Task<bool> ConfirmDeleteAsync(string described, XamlRoot? root)
    {
        if (root is null)
        {
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = SettingsUi.Loc("Settings.Automation.DeleteRuleTitle", "Delete this rule?"),
                Content = SettingsUi.Label(
                    described + Environment.NewLine
                    + SettingsUi.Loc("Settings.Automation.DeleteRuleBody",
                        "The rule is removed from the local rule database. This cannot be undone.")),
                PrimaryButtonText = SettingsUi.Loc("Settings.Automation.DeleteRule", "Delete"),
                CloseButtonText = SettingsUi.Loc("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception exception)
        {
            StartupLog.Write("automation-rule-delete-dialog", exception);
            return false;
        }
    }

    /// <summary>A rule-store failure is logged and reported, never thrown into the UI thread.</summary>
    private void GuardedStore(string stage, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            StartupLog.Write(stage, exception);
            status.Text = SettingsUi.Loc("Settings.Automation.StoreUnreadable",
                "The rule database could not be read.");
        }
    }

    private string DescribeRule(AutomationRule rule)
    {
        var targetText = rule.Target.IsEmpty
            ? SettingsUi.Loc("Settings.Automation.SelectedVehicle", "Selected car")
            : VehicleLabel(null, rule.Target.Provider, rule.Target.Vin);
        var kind = KindName(rule.Kind);
        if (rule.Kind == AutomationRuleKind.RecurringReport)
        {
            return $"{kind} · {targetText} · {ReportName(rule.ReportCadence)}";
        }

        if (rule.Kind == AutomationRuleKind.Broadcast)
        {
            return $"{kind} · {targetText} · {SplitName(rule.Command.ToString())}";
        }

        return $"{kind} · {targetText} · {Describe(rule.Trigger)}"
            + $" → {SplitName(rule.Command.ToString())}";
    }

    private string DisabledReason(AutomationRule rule)
    {
        if (!rule.Enabled)
        {
            return SettingsUi.Loc("Settings.Automation.RuleIsOff",
                "Off. Turn the rule on to run it.");
        }

        if (!preferences.Get(PreferenceKeys.AutomationEnabled))
        {
            return SettingsUi.Loc("Settings.Automation.AutomationsOff",
                "Allow automations is off.");
        }

        if (!preferences.Get(PreferenceKeys.RemoteControlsConsent))
        {
            return SettingsUi.Loc("Settings.Automation.ConsentOff",
                "Remote controls consent is off.");
        }

        if (!AutomationRuleValidator.TryValidate(rule, out var reason))
        {
            return SettingsUi.Loc("Settings.Automation.CannotRun", "Cannot run: ") + Explain(reason);
        }

        if (!rule.Target.IsEmpty && !context.Vehicles.Any(vehicle =>
                string.Equals(vehicle.Provider, rule.Target.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(vehicle.AccountId, rule.Target.AccountId, StringComparison.Ordinal)
                && string.Equals(vehicle.Vin, rule.Target.Vin, StringComparison.OrdinalIgnoreCase)))
        {
            return SettingsUi.Loc("Settings.Automation.TargetMissing",
                "The target vehicle is not connected.");
        }

        if (rule.Kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport)
        {
            if (!context.Vehicles.Any(vehicle => rule.AllowsVehicle(vehicle.Vin)))
            {
                return SettingsUi.Loc("Settings.Automation.NoOptedInVehicle",
                    "No opted-in vehicle is connected.");
            }

            if (rule.Kind == AutomationRuleKind.RecurringReport)
            {
                if (context.SelectedScope?.Invoke() is not { } selected)
                {
                    return SettingsUi.Loc("Settings.Automation.NoSelectedVehicle",
                        "Select a vehicle first.");
                }

                if (!rule.Target.IsEmpty
                    && (!string.Equals(rule.Target.Provider, selected.Provider, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(rule.Target.AccountId, selected.AccountId, StringComparison.Ordinal)
                        || !string.Equals(rule.Target.Vin, selected.Vin, StringComparison.OrdinalIgnoreCase)))
                {
                    return SettingsUi.Loc("Settings.Automation.SelectTarget",
                        "Select this rule's vehicle before running it.");
                }

                if (!preferences.Get(SettingsPreferences.NotifyDailySummary))
                {
                    return SettingsUi.Loc("Settings.Automation.ReportNotificationOff",
                        "Report banners use the Daily summary notification switch, which is off.");
                }
            }

            return string.Empty;
        }

        if (context.AutomationReadiness?.Invoke(rule) is { CanRun: false } readiness)
        {
            var liveReason = readiness.Block switch
            {
                AutomationRuleBlock.NoSelectedVehicle => SettingsUi.Loc(
                    "Settings.Automation.NoSelectedVehicle", "Select a vehicle first."),
                AutomationRuleBlock.TargetNotSelected => SettingsUi.Loc(
                    "Settings.Automation.SelectTarget", "Select this rule's vehicle before running it."),
                AutomationRuleBlock.MissingCapability => SettingsUi.Loc(
                    "Settings.Automation.MissingCapability",
                    "The selected car does not report this command."),
                AutomationRuleBlock.MissingGrant => SettingsUi.Loc(
                    "Settings.Automation.MissingWriteGrant",
                    "The account has no write grant for this command."),
                AutomationRuleBlock.NotAuthorized => SettingsUi.Loc(
                    "Settings.Automation.NotAuthorized",
                    "The live command sign-in or grant is unavailable."),
                AutomationRuleBlock.OwnerConfirmationRequired => SettingsUi.Loc(
                    "Settings.Automation.NeedsConfirmation",
                    "This rule needs the one-time confirmation."),
                AutomationRuleBlock.InteractiveCommand => SettingsUi.Loc(
                    "Settings.Automation.ReasonInteractive",
                    "This command needs a confirmation an unattended rule cannot answer."),
                AutomationRuleBlock.FleetOptInMissing => SettingsUi.Loc(
                    "Settings.Automation.ReasonFleetOptIn",
                    "Turn on the fleet opt-in and select at least one vehicle."),
                _ => string.Empty
            };
            if (liveReason.Length > 0)
            {
                return liveReason;
            }
        }

        return string.Empty;
    }

    private async Task RunAsync(AutomationRule rule, Button button)
    {
        var disabled = DisabledReason(rule);
        if (disabled.Length > 0)
        {
            status.Text = disabled;
            return;
        }

        if (RunRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.Automation.RunUnavailable",
                "Running a rule is not available in this build.");
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        button.IsEnabled = false;
        try
        {
            RunRequested.Invoke(this, new AutomationRunArgs { Rule = rule, Completion = completion });
            status.Text = (await SettingsUi.AwaitResult(
                completion, message => status.Text = message)).Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private static string Explain(string reason) => reason switch
    {
        "fleet opt-in" => SettingsUi.Loc("Settings.Automation.ReasonFleetOptIn",
            "Turn on the fleet opt-in and select at least one vehicle."),
        "calendar preconditioning lead time" => SettingsUi.Loc(
            "Settings.Automation.ReasonCalendarLead",
            "The calendar lead must be between 1 and 1,440 minutes."),
        "planner auto-start confirmation" => SettingsUi.Loc(
            "Settings.Automation.ReasonPlannerConfirmation",
            "Planner auto-start needs a schedule or price trigger and the one-time confirmation."),
        "broadcast confirmation" => SettingsUi.Loc(
            "Settings.Automation.ReasonBroadcastConfirmation",
            "A broadcast needs the one-time confirmation."),
        "report confirmation" => SettingsUi.Loc(
            "Settings.Automation.ReasonReportConfirmation",
            "A recurring report needs the one-time confirmation."),
        "interactive confirmation required" => SettingsUi.Loc(
            "Settings.Automation.ReasonInteractive",
            "This command needs a confirmation an unattended rule cannot answer."),
        "target" => SettingsUi.Loc("Settings.Automation.ReasonTarget",
            "Choose the selected car or a complete vehicle target."),
        "command payload" => SettingsUi.Loc("Settings.Automation.ReasonPayload",
            "The command parameters are incomplete or out of range."),
        "trigger" => SettingsUi.Loc("Settings.Automation.ReasonTrigger",
            "The trigger values are incomplete or out of range."),
        "id" => SettingsUi.Loc("Settings.Automation.ReasonId",
            "The rule needs a valid identifier."),
        _ => SettingsUi.Loc("Settings.Automation.ReasonInvalid",
            "The rule is not valid for unattended use.")
    };

    private async Task LoadCalendarsAsync()
    {
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        try
        {
            calendars = await WindowsCalendarEventSource.ReadCalendarsAsync();
        }
        catch (Exception)
        {
            calendars = [];
        }

        if (calendarPanel is null || calendarIdsBox is null)
        {
            return;
        }

        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(PopulateCalendarChoices);
        }
        else
        {
            PopulateCalendarChoices();
        }
    }

    private IReadOnlyList<(string Label, AutomationTarget Value)> TargetOptions()
    {
        var options = new List<(string Label, AutomationTarget Value)>
        {
            (SettingsUi.Loc("Settings.Automation.SelectedVehicle", "Selected car"),
                AutomationTarget.Empty)
        };
        foreach (var vehicle in context.Vehicles)
        {
            options.Add((
                VehicleLabel(vehicle.Label, vehicle.Provider, vehicle.Vin),
                AutomationTarget.Create(vehicle.Provider, vehicle.AccountId, vehicle.Vin)));
        }

        return options;
    }

    private string VehicleLabel(string? label, string provider, string vin)
    {
        var suffix = vin.Length > 4 ? vin[^4..] : vin;
        var name = string.IsNullOrWhiteSpace(label)
            ? SettingsUi.Loc("Settings.Automation.VehicleSuffix", "Vehicle ending {0}")
                .Replace("{0}", suffix, StringComparison.Ordinal)
            : label.Trim();
        return preferences.Get(PreferenceKeys.PrivacyRedactionEnabled)
            ? name
            : name + " · " + provider + " · " + suffix;
    }

    private static string KindName(AutomationRuleKind kind) => kind switch
    {
        AutomationRuleKind.CalendarPreconditioning =>
            SettingsUi.Loc("Settings.Automation.KindCalendar", "Calendar preconditioning"),
        AutomationRuleKind.PlannerAutoStart =>
            SettingsUi.Loc("Settings.Automation.KindPlanner", "Planner auto-start"),
        AutomationRuleKind.Broadcast =>
            SettingsUi.Loc("Settings.Automation.KindBroadcast", "Fleet broadcast"),
        AutomationRuleKind.RecurringReport =>
            SettingsUi.Loc("Settings.Automation.KindReport", "Recurring report"),
        _ => SettingsUi.Loc("Settings.Automation.KindTrigger", "Trigger")
    };

    private static string ReportName(AutomationReportCadence cadence) => cadence switch
    {
        AutomationReportCadence.Monthly => SettingsUi.Loc("Settings.Automation.Monthly", "Monthly"),
        _ => SettingsUi.Loc("Settings.Automation.Weekly", "Weekly")
    };

    private static string Describe(AutomationTrigger trigger) => trigger switch
    {
        ScheduleTrigger schedule =>
            $"{SettingsUi.Loc("Settings.Automation.At", "At")} {schedule.Hour:00}:{schedule.Minute:00}",
        GeofenceTrigger geofence =>
            $"{SettingsUi.Loc("Settings.Automation.Geofence", "Geofence")} {geofence.Event}",
        CalendarEventTrigger calendar =>
            string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Automation.CalendarLead", "{0} min before event"),
                calendar.LeadMinutes),
        PriceThresholdTrigger price =>
            $"{SettingsUi.Loc("Settings.Automation.Price", "Price")} ≥ {SettingsUi.Format(price.ThresholdSekPerKwh)}",
        _ => SettingsUi.Loc("Settings.Automation.UnknownTrigger", "Unknown trigger")
    };

    private static string SplitName(string value) =>
        string.Concat(value.Select((letter, index) =>
            index > 0 && char.IsUpper(letter) ? " " + letter : letter.ToString()));
}
