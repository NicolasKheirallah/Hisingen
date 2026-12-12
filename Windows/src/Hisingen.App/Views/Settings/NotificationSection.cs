using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Every notification switch the host actually produces. Most descriptors are read by
/// <see cref="NotificationPreferences.Snapshot"/>; the native publisher takes that snapshot, so
/// a value written here is the value the activation authority actually sees. The tomorrow-prices
/// opt-in is applied by its producer and the publisher's dedicated gate. A test banner is a host
/// request: a silent host never becomes a successful test.
/// </summary>
internal sealed class NotificationSection
{
    /// <summary>
    /// The descriptor for each catalog key. Keeping this map beside the section means a catalog
    /// entry cannot silently render a switch that writes nowhere.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, PreferenceDescriptor<bool>> Descriptors =
        new Dictionary<string, PreferenceDescriptor<bool>>(StringComparer.Ordinal)
        {
            [SettingsPreferences.NotifyChargingStarted.Key] = SettingsPreferences.NotifyChargingStarted,
            [SettingsPreferences.NotifyChargingComplete.Key] = SettingsPreferences.NotifyChargingComplete,
            [SettingsPreferences.NotifyChargingProblem.Key] = SettingsPreferences.NotifyChargingProblem,
            [SettingsPreferences.NotifyLowBattery.Key] = SettingsPreferences.NotifyLowBattery,
            [SettingsPreferences.NotifyPluginReminder.Key] = SettingsPreferences.NotifyPluginReminder,
            [SettingsPreferences.NotifySoftware.Key] = SettingsPreferences.NotifySoftware,
            [SettingsPreferences.NotifyVehicleWarning.Key] = SettingsPreferences.NotifyVehicleWarning,
            [SettingsPreferences.NotifyOpenings.Key] = SettingsPreferences.NotifyOpenings,
            [SettingsPreferences.NotifyServiceDue.Key] = SettingsPreferences.NotifyServiceDue,
            [SettingsPreferences.NotifyStale.Key] = SettingsPreferences.NotifyStale,
            [SettingsPreferences.NotifySlowCharging.Key] = SettingsPreferences.NotifySlowCharging,
            [SettingsPreferences.NotifyRainWithWindows.Key] = SettingsPreferences.NotifyRainWithWindows,
            [SettingsPreferences.NotifyEveningUnlocked.Key] = SettingsPreferences.NotifyEveningUnlocked,
            [SettingsPreferences.NotifyChargerConnection.Key] = SettingsPreferences.NotifyChargerConnection,
            [SettingsPreferences.NotifyClimate.Key] = SettingsPreferences.NotifyClimate,
            [SettingsPreferences.NotifyDailySummary.Key] = SettingsPreferences.NotifyDailySummary,
            [SettingsPreferences.NotifyPlannerWindow.Key] = SettingsPreferences.NotifyPlannerWindow,
            [NotificationPreferenceDescriptors.PlannerPricesPublished.Key] =
                NotificationPreferenceDescriptors.PlannerPricesPublished,
            [SettingsPreferences.NotifyPriceThreshold.Key] = SettingsPreferences.NotifyPriceThreshold
        };

    private readonly PreferencesStore preferences;
    private readonly TextBlock status;
    private readonly StackPanel muteRows = new() { Spacing = 8 };
    private readonly List<ToggleSwitch> eventToggles = [];
    private readonly List<ToggleSwitch> plannerToggles = [];
    private readonly ToggleSwitch masterToggle;
    private readonly TextBlock featureGateNote;
    private bool notificationsFeatureEnabled;

    /// <summary>
    /// The Vehicle Data Notifications feature state. An explicit value wins; without one the
    /// section reads the same preference the snapshot gates on, so the switches never look
    /// armed while the feature zeroes every family.
    /// </summary>
    public NotificationSection(PreferencesStore preferences, bool? notificationsFeatureEnabled = null)
    {
        this.preferences = preferences;
        this.notificationsFeatureEnabled = notificationsFeatureEnabled
            ?? IsNotificationsFeatureEnabled(preferences.Get(PreferenceKeys.EnabledDataFeatures));
        status = Status();
        featureGateNote = SettingsUi.Label(
            SettingsUi.Loc("Settings.Notifications.FeatureOff",
                "Notifications are switched off in Vehicle data. Turn Notifications on there to use these alerts."),
            "HisLabelTextStyle",
            muted: true);

        var master = Toggle(
            SettingsUi.Loc("Settings.Notifications.Master", "Notifications"),
            SettingsPreferences.MasterNotifications,
            SettingsUi.Loc("Settings.Notifications.MasterNote",
                "Off turns every banner off without deleting the individual choices."));
        masterToggle = master;

        var test = SettingsUi.Button(
            SettingsUi.Loc("Settings.Notifications.Test", "Send test notification…"),
            SettingsUi.Loc("Settings.Notifications.TestHelp", "Ask the native publisher to post a test banner."));
        test.Click += (_, _) => AsyncFaults.FireAndForget("send-test", () => SendTestAsync(test));

        var events = new StackPanel { Spacing = 8 };
        // "Convenience mode" is intentionally absent: Windows provider readings expose
        // preconditioning, not the vehicle's usage mode, so no producer could honour the switch.
        foreach (var definition in NotificationToggleCatalog.EventToggles)
        {
            var label = SettingsUi.Loc(definition.LabelResourceKey, definition.FallbackLabel);
            var toggle = Toggle(label, Descriptors[definition.PreferenceKey]);
            eventToggles.Add(toggle);
            events.Children.Add(SettingsUi.Row(label, toggle));
        }

        var badge = Toggle(
            SettingsUi.Loc("Settings.Notifications.WarningBadge", "Warning badge"),
            SettingsPreferences.ShowWarningBadge);
        badge.Toggled += (_, _) => (Application.Current as App)?.RefreshNotificationWarningBadge();

        Content = SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.Master", "Notifications"), master),
            featureGateNote,
            PermissionBanner(),
            SettingsUi.Stack(test, status),
            SettingsUi.Label(SettingsUi.Loc("Settings.Notifications.Events", "Alerts"), "HisBodyTextStyle"),
            events,
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Notifications.PerVehicle", "Per vehicle"), "HisBodyTextStyle"),
            muteRows,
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
                SettingsUi.Loc("Settings.Notifications.PrivateDetailsNote",
                    "When on, a banner replaces the body with a generic sentence. Applies to banners posted from now on.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.WarningBadge", "Warning badge"),
                badge),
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

        var windowDefinition = NotificationToggleCatalog.For(NotificationKind.PlannerWindowStart);
        var pricesDefinition = NotificationToggleCatalog.For(NotificationKind.PlannerPricesPublished);
        var priceDefinition = NotificationToggleCatalog.For(NotificationKind.PriceAlert);
        var windowLabel = SettingsUi.Loc(
            windowDefinition.LabelResourceKey, windowDefinition.FallbackLabel);
        var pricesLabel = SettingsUi.Loc(
            pricesDefinition.LabelResourceKey, pricesDefinition.FallbackLabel);
        var priceLabel = SettingsUi.Loc(
            priceDefinition.LabelResourceKey, priceDefinition.FallbackLabel);
        var windowToggle = Toggle(windowLabel, Descriptors[windowDefinition.PreferenceKey]);
        var pricesToggle = Toggle(pricesLabel, Descriptors[pricesDefinition.PreferenceKey]);
        var priceToggle = Toggle(priceLabel, Descriptors[priceDefinition.PreferenceKey]);
        plannerToggles.Add(windowToggle);
        plannerToggles.Add(pricesToggle);
        plannerToggles.Add(priceToggle);
        var priceLevelRow = DecimalPreference(
            SettingsUi.Loc("Settings.Notifications.PriceLevel", "Price alert level"),
            SettingsPreferences.PriceThreshold, 0, 1_000,
            () => SettingsBindings.PriceThresholdFor(
                preferences.Get(PreferenceKeys.ElectricityCurrencySymbol),
                preferences.Get(SettingsPreferences.PriceThreshold),
                preferences.Get(SettingsPreferences.PriceThresholdByCurrency)),
            value =>
            {
                var currency = CurrencyCode.Normalize(
                    preferences.Get(PreferenceKeys.ElectricityCurrencySymbol), "SEK");
                if (CurrencyCode.Same(currency, "SEK"))
                {
                    preferences.Set(SettingsPreferences.PriceThreshold, value);
                    return;
                }

                preferences.Set(
                    SettingsPreferences.PriceThresholdByCurrency,
                    SettingsBindings.SetPriceThresholdFor(
                        currency,
                        value,
                        preferences.Get(SettingsPreferences.PriceThresholdByCurrency)));
            });
        var priceBlock = SettingsUi.Rows(
            SettingsUi.Row(priceLabel, priceToggle),
            priceLevelRow,
            Number(
                SettingsUi.Loc("Settings.Notifications.PriceQuiet", "Price alert quiet period (minutes)"),
                SettingsPreferences.PriceQuietMinutes, 15, 720));
        priceBlock.Visibility = string.Equals(
            preferences.Get(SettingsPreferences.RateMode), "automatic",
            StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;

        PlannerContent = SettingsUi.Rows(
            SettingsUi.Row(windowLabel, windowToggle),
            SettingsUi.Row(pricesLabel, pricesToggle),
            Number(
                SettingsUi.Loc("Settings.Notifications.PlannerLead", "Planner alert lead (minutes)"),
                SettingsPreferences.PlannerLeadMinutes, 0, 1_440),
            priceBlock);

        master.Toggled += (_, _) =>
        {
            ApplyMasterGate(master.IsOn);
            (Application.Current as App)?.RefreshNotificationWarningBadge();
        };
        ApplyMasterGate(master.IsOn);
        muteRows.Loaded += (_, _) => PopulateMuteRows();
        PopulateMuteRows();
    }

    public event EventHandler<NotificationTestArgs>? TestRequested;

    public UIElement Content { get; }
    public UIElement PlannerContent { get; }

    internal bool NotificationsFeatureEnabled => notificationsFeatureEnabled;

    /// <summary>Applies a Vehicle Data feature change without rebuilding the section.</summary>
    public void SetNotificationsFeatureEnabled(bool enabled)
    {
        notificationsFeatureEnabled = enabled;
        ApplyMasterGate(masterToggle.IsOn);
    }

    /// <summary>Whether the Notifications data feature is among the enabled feature ids.</summary>
    internal static bool IsNotificationsFeatureEnabled(IEnumerable<string>? enabledFeatureIds) =>
        enabledFeatureIds is not null
        && enabledFeatureIds.Contains(AppFeatures.Id(AppFeature.Notifications), StringComparer.Ordinal);

    /// <summary>Event switches draw only when the feature and the master switch both allow them.</summary>
    internal static bool EventTogglesEnabled(bool featureEnabled, bool masterOn) =>
        featureEnabled && masterOn;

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
        string label, PreferenceDescriptor<double> descriptor, double min, double max,
        Func<double>? read = null, Action<double>? write = null)
    {
        var initial = read?.Invoke() ?? preferences.Get(descriptor);
        var field = SettingsUi.Number(
            label, SettingsUi.Format(initial),
            text => SettingsUi.TryDecimal(text, out var value) && value >= min && value <= max,
            string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Notifications.RangeError", "Enter a value from {0} to {1}."),
                SettingsUi.Format(min), SettingsUi.Format(max)));
        void Commit()
        {
            if (SettingsUi.TryDecimal(field.Field.Text, out var value) && value >= min && value <= max)
            {
                if (write is { } setter)
                {
                    setter(value);
                }
                else
                {
                    preferences.Set(descriptor, value);
                }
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

    private void ApplyMasterGate(bool enabled)
    {
        // The Vehicle Data feature is a second master gate: with it off the snapshot zeroes
        // every family, so the master and event switches disable with the reason above them
        // instead of looking armed.
        masterToggle.IsEnabled = notificationsFeatureEnabled;
        featureGateNote.Visibility = notificationsFeatureEnabled
            ? Visibility.Collapsed
            : Visibility.Visible;
        foreach (var toggle in eventToggles.Concat(plannerToggles))
        {
            toggle.IsEnabled = EventTogglesEnabled(notificationsFeatureEnabled, enabled);
        }
    }

    private void PopulateMuteRows()
    {
        muteRows.Children.Clear();
        var app = Application.Current as App;
        var vehicles = app?.NotificationVehicles ?? [];
        if (vehicles.Count == 0)
        {
            muteRows.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Notifications.NoVehicles",
                    "Sign in and select a car to choose a per-vehicle mute."),
                "HisLabelTextStyle",
                muted: true));
            return;
        }

        foreach (var vehicle in vehicles)
        {
            var label = string.IsNullOrWhiteSpace(vehicle.Label)
                ? SettingsUi.Loc("Settings.Notifications.VehicleFallback", "Vehicle")
                : DiagnosticRedactor.RedactVins(vehicle.Label!);
            var toggle = SettingsUi.Toggle(label, app?.IsNotificationMuted(vehicle.Vin) == true);
            toggle.Toggled += (_, _) => app?.SetNotificationMuted(vehicle.Vin, toggle.IsOn);
            muteRows.Children.Add(SettingsUi.Row(
                label,
                toggle,
                SettingsUi.Loc("Settings.Notifications.MuteNote",
                    "A muted car keeps refreshing but sends no banners and adds no warning badge.")));
        }
    }

    private UIElement PermissionBanner()
    {
        var app = Application.Current as App;
        var permission = SettingsUi.Label(
            NotificationPermissionText.Describe(
                app?.QueryNotificationPermission() ?? NotificationPermissionState.RegistrationFailed),
            "HisLabelTextStyle",
            muted: true);
        AutomationProperties.SetLiveSetting(permission, AutomationLiveSetting.Polite);

        var request = SettingsUi.Button(
            SettingsUi.Loc("Settings.Notifications.RequestPermission", "Request notification access…"),
            SettingsUi.Loc("Settings.Notifications.RequestPermissionHelp",
                "Register again and report the Windows permission state. Windows has no in-app prompt."));
        request.Click += async (_, _) =>
        {
            request.IsEnabled = false;
            try
            {
                var state = app is null
                    ? NotificationPermissionState.RegistrationFailed
                    : await app.RequestNotificationPermissionAsync();
                permission.Text = NotificationPermissionText.Describe(state);
            }
            catch (Exception exception)
            {
                // An async void handler must report its own fault; a failed registration is a
                // state to show, not a crash.
                StartupLog.Write("notification-permission-request", exception);
                permission.Text = NotificationPermissionText.Describe(
                    NotificationPermissionState.RegistrationFailed);
            }
            finally
            {
                request.IsEnabled = true;
            }
        };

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
                permission.Text = SettingsUi.Loc("Settings.Notifications.SettingsUnavailable",
                    "Windows notification settings could not be opened.");
            }
        };
        return SettingsUi.Stack(
            permission,
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Notifications.Permission", "Notification permission"),
                SettingsUi.Stack(request, open),
                SettingsUi.Loc("Settings.Notifications.PermissionNote",
                    "Windows owns the final permission. A failed registration is reported here for packaged and unpackaged builds.")));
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
