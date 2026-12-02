using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

/// <summary>Rule authoring on top of AutomationRuleStore and AutomationEngine. The editor writes
/// rules through the store, never dispatches a command itself, and "Run now" is a host request
/// with a reported outcome. A store or host that cannot answer leaves the rule saved but silent.
/// </summary>
internal sealed class AutomationSection
{
    private static readonly CommandCase[] Commands = Enum.GetValues<CommandCase>();

    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly AutomationRuleStore store;
    private readonly StackPanel rules;
    private readonly StackPanel editor;
    private readonly TextBlock status;
    private readonly ComboBox triggerKind;
    private readonly ComboBox command;
    private readonly StackPanel triggerFields;
    private readonly Dictionary<string, TextBox> fields = new(StringComparer.Ordinal);
    private readonly Dictionary<DayOfWeek, CheckBox> weekdays = [];
    private readonly ToggleSwitch enabled;

    public AutomationSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;
        store = context.AutomationRules ?? CreateDefaultStore();

        rules = new StackPanel { Spacing = 8 };
        status = Status();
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
        triggerFields = new StackPanel { Spacing = 8 };
        enabled = SettingsUi.Toggle(
            SettingsUi.Loc("Settings.Automation.RuleEnabled", "Enabled"), true);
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
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hisingen");
        Directory.CreateDirectory(directory);
        // Same file the composition root opens, so authored rules reach the engine.
        return new AutomationRuleStore(Path.Combine(directory, "automation.sqlite3"));
    }

    private ToggleSwitch MasterToggle() => PreferenceToggle(PreferenceKeys.AutomationEnabled,
        SettingsUi.Loc("Settings.Automation.Enable", "Allow automations"));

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
            SettingsUi.Loc("Settings.Automation.Trigger", "Trigger"), triggerKind));
        panel.Children.Add(triggerFields);
        panel.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.Command", "Command"), command));
        panel.Children.Add(SettingsUi.Row(
            SettingsUi.Loc("Settings.Automation.RuleEnabled", "Enabled"), enabled));
        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Automation.SaveRule", "Save rule"),
            SettingsUi.Loc("Settings.Automation.SaveRuleHelp", "Store this rule in the local rule database."));
        save.Click += (_, _) => SaveRule();
        panel.Children.Add(save);

        triggerKind.SelectionChanged += (_, _) => BuildTriggerFields();
        BuildTriggerFields();
        return panel;
    }

    private void BuildTriggerFields()
    {
        triggerFields.Children.Clear();
        fields.Clear();
        weekdays.Clear();
        var kind = SettingsUi.Selected<string>(triggerKind) ?? "schedule";
        switch (kind)
        {
            case "schedule":
                AddField("hour", SettingsUi.Loc("Settings.Automation.Hour", "Hour (0–23)"), "8");
                AddField("minute", SettingsUi.Loc("Settings.Automation.Minute", "Minute (0–59)"), "0");
                var chips = new StackPanel { Spacing = 4 };
                foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
                {
                    var chip = new CheckBox
                    {
                        Content = new System.Globalization.CultureInfo(System.Globalization.CultureInfo.CurrentCulture.Name)
                            .DateTimeFormat.GetDayName(day)
                    };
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
                AddField("latitude", SettingsUi.Loc("Settings.Automation.Latitude", "Latitude"), "0");
                AddField("longitude", SettingsUi.Loc("Settings.Automation.Longitude", "Longitude"), "0");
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
                break;
            case "price":
                AddField("threshold", SettingsUi.Loc("Settings.Automation.PriceLevel", "Price level"), "2");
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

    private void AddField(string key, string label, string value)
    {
        var box = SettingsUi.TextBox(label, value);
        fields[key] = box;
        triggerFields.Children.Add(SettingsUi.Row(label, box));
    }

    private void SaveRule()
    {
        var kind = SettingsUi.Selected<string>(triggerKind) ?? "schedule";
        AutomationTrigger trigger;
        try
        {
            trigger = kind switch
            {
                "schedule" => ScheduleTrigger.Create(
                    Whole("hour", 0, 23), Whole("minute", 0, 59),
                    weekdays.Where(entry => entry.Value.IsChecked == true).Select(entry => entry.Key)),
                "geofence" => GeofenceTrigger.Create(
                    Decimal("latitude", -90, 90), Decimal("longitude", -180, 180),
                    Decimal("radius", 0, 100_000),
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
        catch (FormatException)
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

        if (command.SelectedItem is null)
        {
            status.Text = SettingsUi.Loc("Settings.Automation.InvalidRule",
                "Check the trigger values and try again.");
            return;
        }

        var commandCase = SettingsUi.Selected<CommandCase>(command);
        var rule = new AutomationRule
        {
            Id = Guid.NewGuid().ToString("N"),
            Trigger = trigger,
            Command = commandCase,
            Enabled = enabled.IsOn
        };
        status.Text = store.Upsert(rule)
            ? SettingsUi.Loc("Settings.Automation.RuleSaved", "Rule saved.")
            : SettingsUi.Loc("Settings.Automation.RuleRejected", "The rule was rejected and nothing was saved.");
        RefreshRules();
    }

    private int Whole(string key, int fallback, int max)
    {
        if (!fields.TryGetValue(key, out var box) || !int.TryParse(box.Text.Trim(), out var value)
            || value < (key == "lead" ? 1 : 0) || value > max)
        {
            throw new FormatException();
        }

        return value;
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
            toggle.Toggled += (_, _) => store.SetEnabled(rule.Id, toggle.IsOn);

            var delete = SettingsUi.Button(
                SettingsUi.Loc("Settings.Automation.DeleteRule", "Delete"),
                SettingsUi.Loc("Settings.Automation.DeleteRuleHelp", "Remove this rule."));
            delete.Click += (_, _) =>
            {
                store.Delete(rule.Id);
                RefreshRules();
            };

            var run = SettingsUi.Button(
                SettingsUi.Loc("Settings.Automation.RunNow", "Run now…"),
                SettingsUi.Loc("Settings.Automation.RunNowHelp", "Ask the host to dispatch this rule once."));
            run.Click += (_, _) => _ = RunAsync(rule, run);

            rules.Children.Add(SettingsUi.Rows(
                SettingsUi.Label($"{Describe(rule.Trigger)} → {SplitName(rule.Command.ToString())}"),
                new NowWrapPanel
                {
                    Children = { toggle, run, delete }
                }));
        }
    }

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

    private async Task RunAsync(AutomationRule rule, Button button)
    {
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

    private static string SplitName(string value) =>
        string.Concat(value.Select((letter, index) =>
            index > 0 && char.IsUpper(letter) ? " " + letter : letter.ToString()));
}
