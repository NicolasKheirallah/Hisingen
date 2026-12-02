using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Every notification switch the policy understands. The same descriptors are read by
/// <see cref="NotificationPreferences.Snapshot"/>; the native publisher takes that snapshot, so
/// a value written here is the value the activation authority actually sees. A test banner is a
/// host request: a silent host never becomes a successful test.
/// </summary>
internal sealed class NotificationSection
{
    private static readonly (string Label, PreferenceDescriptor<bool> Descriptor)[] EventToggles =
    [
        (SettingsUi.Loc("Settings.Notifications.ChargingStarted", "Charging started"),
            SettingsPreferences.NotifyChargingStarted),
        (SettingsUi.Loc("Settings.Notifications.ChargingComplete", "Charging complete"),
            SettingsPreferences.NotifyChargingComplete),
        (SettingsUi.Loc("Settings.Notifications.ChargingProblem", "Charging problem"),
            SettingsPreferences.NotifyChargingProblem),
        (SettingsUi.Loc("Settings.Notifications.LowBattery", "Low battery"),
            SettingsPreferences.NotifyLowBattery),
        (SettingsUi.Loc("Settings.Notifications.PluginReminder", "Plug-in reminder"),
            SettingsPreferences.NotifyPluginReminder),
        (SettingsUi.Loc("Settings.Notifications.Software", "Vehicle software update"),
            SettingsPreferences.NotifySoftware),
        (SettingsUi.Loc("Settings.Notifications.VehicleWarning", "Vehicle warning"),
            SettingsPreferences.NotifyVehicleWarning),
        (SettingsUi.Loc("Settings.Notifications.Openings", "Doors or windows left open"),
            SettingsPreferences.NotifyOpenings),
        (SettingsUi.Loc("Settings.Notifications.ServiceDue", "Service due"),
            SettingsPreferences.NotifyServiceDue),
        (SettingsUi.Loc("Settings.Notifications.Stale", "Stale vehicle data"),
            SettingsPreferences.NotifyStale),
        (SettingsUi.Loc("Settings.Notifications.SlowCharging", "Slow charging"),
            SettingsPreferences.NotifySlowCharging),
        (SettingsUi.Loc("Settings.Notifications.Rain", "Rain with windows open"),
            SettingsPreferences.NotifyRainWithWindows),
        (SettingsUi.Loc("Settings.Notifications.EveningUnlocked", "Unlocked in the evening"),
            SettingsPreferences.NotifyEveningUnlocked),
        (SettingsUi.Loc("Settings.Notifications.ChargerConnection", "Charger connection"),
            SettingsPreferences.NotifyChargerConnection),
        (SettingsUi.Loc("Settings.Notifications.Climate", "Climate change"),
            SettingsPreferences.NotifyClimate),
        (SettingsUi.Loc("Settings.Notifications.Convenience", "Convenience mode"),
            SettingsPreferences.NotifyConvenience),
        (SettingsUi.Loc("Settings.Notifications.DailySummary", "Daily summary"),
            SettingsPreferences.NotifyDailySummary)
    ];

    private readonly PreferencesStore preferences;
    private readonly TextBlock status;

    public NotificationSection(PreferencesStore preferences)
    {
        this.preferences = preferences;
        status = Status();

        var master = Toggle(
            SettingsUi.Loc("Settings.Notifications.Master", "Notifications"),
            SettingsPreferences.MasterNotifications,
            SettingsUi.Loc("Settings.Notifications.MasterNote",
                "Off turns every banner off without deleting the individual choices."));

        var test = SettingsUi.Button(
            SettingsUi.Loc("Settings.Notifications.Test", "Send test notification…"),
            SettingsUi.Loc("Settings.Notifications.TestHelp", "Ask the native publisher to post a test banner."));
        test.Click += (_, _) => _ = SendTestAsync(test);

        var events = new StackPanel { Spacing = 8 };
        foreach (var (label, descriptor) in EventToggles)
        {
            events.Children.Add(SettingsUi.Row(label, Toggle(label, descriptor)));
        }

        Content = SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.Master", "Notifications"), master),
            PermissionBanner(),
            SettingsUi.Stack(test, status),
            SettingsUi.Label(SettingsUi.Loc("Settings.Notifications.Events", "Alerts"), "HisBodyTextStyle"),
            events,
            SettingsUi.Label(SettingsUi.Loc("Settings.Notifications.Thresholds", "Thresholds"), "HisBodyTextStyle"),
            Number(
                SettingsUi.Loc("Settings.Notifications.LowBatteryLevel", "Low battery at (%)"),
                SettingsPreferences.LowBatteryThreshold, 5, 50),
            Number(
                SettingsUi.Loc("Settings.Notifications.PluginThreshold", "Plug-in reminder below (%)"),
                SettingsPreferences.PluginThreshold, 10, 80),
            Number(
                SettingsUi.Loc("Settings.Notifications.OpeningsDelay", "Openings alert after (minutes)"),
                SettingsPreferences.OpeningsDelay, 5, 60),
            Number(
                SettingsUi.Loc("Settings.Notifications.EveningStart", "Evening starts at (hour)"),
                SettingsPreferences.EveningStart, 18, 23),
            Number(
                SettingsUi.Loc("Settings.Notifications.DailyHour", "Daily summary at (hour)"),
                SettingsPreferences.DailySummaryHour, 0, 23),
            SettingsUi.Label(SettingsUi.Loc("Settings.Notifications.Options", "Delivery"), "HisBodyTextStyle"),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.Sounds", "Sounds on urgent alerts"),
                Toggle(SettingsUi.Loc("Settings.Notifications.Sounds", "Sounds on urgent alerts"),
                    SettingsPreferences.NotifySounds)),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.PrivateDetails", "Private notification details"),
                Toggle(SettingsUi.Loc("Settings.Notifications.PrivateDetails", "Private notification details"),
                    PreferenceKeys.PrivateNotificationDetails),
                SettingsUi.Loc("Settings.Note.TakesEffectOnStart", "Takes effect the next time Hisingen starts.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.WarningBadge", "Warning badge"),
                Toggle(SettingsUi.Loc("Settings.Notifications.WarningBadge", "Warning badge"),
                    SettingsPreferences.ShowWarningBadge)),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.QuietHours", "Quiet hours"),
                Toggle(SettingsUi.Loc("Settings.Notifications.QuietHours", "Quiet hours"),
                    SettingsBindings.QuietHoursEnabled)),
            HourChoice(
                SettingsUi.Loc("Settings.Notifications.QuietStart", "Quiet from"),
                SettingsBindings.QuietHoursStart),
            HourChoice(
                SettingsUi.Loc("Settings.Notifications.QuietEnd", "Quiet until"),
                SettingsBindings.QuietHoursEnd));

        var windowLabel = SettingsUi.Loc("Settings.Notifications.PlannerWindow", "Planned cheap window");
        var priceLabel = SettingsUi.Loc("Settings.Notifications.PriceThreshold", "Price threshold");
        PlannerContent = SettingsUi.Rows(
            SettingsUi.Row(windowLabel, Toggle(windowLabel, SettingsPreferences.NotifyPlannerWindow)),
            SettingsUi.Row(priceLabel, Toggle(priceLabel, SettingsPreferences.NotifyPriceThreshold)),
            Number(
                SettingsUi.Loc("Settings.Notifications.PlannerLead", "Planner alert lead (minutes)"),
                SettingsPreferences.PlannerLeadMinutes, 0, 1_440),
            DecimalPreference(
                SettingsUi.Loc("Settings.Notifications.PriceLevel", "Price alert level"),
                SettingsPreferences.PriceThreshold, 0, 1_000),
            Number(
                SettingsUi.Loc("Settings.Notifications.PriceQuiet", "Price alert quiet period (minutes)"),
                SettingsPreferences.PriceQuietMinutes, 15, 720));
    }

    public event EventHandler<NotificationTestArgs>? TestRequested;

    public UIElement Content { get; }
    public UIElement PlannerContent { get; }

    private static TextBlock Status()
    {
        var block = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(block, AutomationLiveSetting.Polite);
        return block;
    }

    private ToggleSwitch Toggle(string label, PreferenceDescriptor<bool> descriptor, string? note = null)
    {
        var toggle = SettingsUi.Toggle(label, preferences.Get(descriptor), note);
        toggle.Toggled += (_, _) => preferences.Set(descriptor, toggle.IsOn);
        return toggle;
    }

    private UIElement Number(string label, PreferenceDescriptor<int> descriptor, int min, int max)
    {
        var field = SettingsUi.Number(
            label, preferences.Get(descriptor).ToString(System.Globalization.CultureInfo.CurrentCulture),
            text => int.TryParse(text.Trim(), out var value) && value >= min && value <= max,
            string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Notifications.RangeError", "Enter a value from {0} to {1}."), min, max));
        void Commit()
        {
            if (int.TryParse(field.Field.Text.Trim(), out var value) && value >= min && value <= max)
            {
                preferences.Set(descriptor, value);
            }
        }

        field.Field.LostFocus += (_, _) => Commit();
        field.Field.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        return SettingsUi.Row(label, SettingsUi.Stack(field.Field, field.Error));
    }

    private UIElement DecimalPreference(
        string label, PreferenceDescriptor<double> descriptor, double min, double max)
    {
        var field = SettingsUi.Number(
            label, SettingsUi.Format(preferences.Get(descriptor)),
            text => SettingsUi.TryDecimal(text, out var value) && value >= min && value <= max,
            string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Notifications.RangeError", "Enter a value from {0} to {1}."),
                SettingsUi.Format(min), SettingsUi.Format(max)));
        void Commit()
        {
            if (SettingsUi.TryDecimal(field.Field.Text, out var value) && value >= min && value <= max)
            {
                preferences.Set(descriptor, value);
            }
        }

        field.Field.LostFocus += (_, _) => Commit();
        field.Field.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        return SettingsUi.Row(label, SettingsUi.Stack(field.Field, field.Error));
    }

    private UIElement HourChoice(string label, PreferenceDescriptor<int> descriptor)
    {
        var combo = SettingsUi.Choice(
            label,
            Enumerable.Range(0, 24)
                .Select(hour => (SettingsBindings.HourLabel(hour), hour))
                .ToList(),
            preferences.Get(descriptor));
        combo.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<int>(combo) is { } hour)
            {
                preferences.Set(descriptor, hour);
            }
        };
        return SettingsUi.Row(label, combo);
    }

    private UIElement PermissionBanner()
    {
        var open = SettingsUi.Button(
            SettingsUi.Loc("Settings.Notifications.OpenSystemSettings", "Open Windows notifications…"),
            SettingsUi.Loc("Settings.Notifications.OpenSystemSettingsHelp",
                "Open the system page that controls notification permission."));
        open.Click += async (_, _) =>
        {
            try
            {
                await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));
            }
            catch (Exception)
            {
                status.Text = SettingsUi.Loc("Settings.Notifications.SettingsUnavailable",
                    "Windows notification settings could not be opened.");
            }
        };
        return SettingsUi.Row(
            SettingsUi.Loc("Settings.Notifications.Permission", "Notification permission"),
            open,
            SettingsUi.Loc("Settings.Notifications.PermissionNote",
                "If Windows blocks banners, enable them here. A failed registration is reported, never hidden as success."));
    }

    private async Task SendTestAsync(Button test)
    {
        if (TestRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.Notifications.TestUnavailable",
                "No notification publisher is available in this build.");
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        test.IsEnabled = false;
        status.Text = SettingsUi.Loc("Settings.Notifications.TestSending", "Sending test notification…");
        try
        {
            TestRequested.Invoke(this, new NotificationTestArgs { Completion = completion });
            status.Text = (await SettingsUi.AwaitResult(
                completion, message => status.Text = message)).Message;
        }
        finally
        {
            test.IsEnabled = true;
        }
    }
}
