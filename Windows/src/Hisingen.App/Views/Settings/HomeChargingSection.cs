using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Home Assistant setup. The address is the only part kept in preferences; the token is read
/// from a masked box, passed to the host in a transient event argument and cleared immediately.
/// Discovery, pairing, reconnect and erase all go through host events. Without a host answer the
/// panel says so, and without a configured session it never shows charger readings.
/// </summary>
internal sealed class HomeChargingSection
{
    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly TextBox address;
    private readonly PasswordBox token;
    private readonly TextBlock error;
    private readonly TextBlock status;
    private readonly TextBlock availability;
    private readonly ComboBox chargers;
    private readonly StackPanel mapping;
    private readonly Button reconnect;
    private readonly Button discover;
    private readonly Button pair;
    private readonly Button erase;
    private readonly List<Button> actions = [];
    private bool actionPending;
    private readonly List<(string Label, Func<HomeChargerEntityMap, string?> Get,
        Action<HomeChargerEntityMap, string?> Set)> fields = EntityFields();
    private readonly Dictionary<string, ComboBox> entityChoices = new(StringComparer.Ordinal);
    private HomeChargerEntityMap editing = new();

    public HomeChargingSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;

        address = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.HomeCharging.Address", "Home Assistant address"),
            preferences.Get(SettingsPreferences.HomeAssistantAddress), 260);
        token = SettingsUi.Password(
            SettingsUi.Loc("Settings.HomeCharging.Token", "Long-lived access token"));
        error = SettingsUi.Error(
            SettingsUi.Loc("Settings.HomeCharging.AddressError",
                "Enter an http or https address with no credentials in the URL."));
        status = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        availability = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(availability, AutomationLiveSetting.Polite);
        chargers = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(chargers,
            SettingsUi.Loc("Settings.HomeCharging.Charger", "Discovered charger"));
        mapping = new StackPanel { Spacing = 8 };

        var connect = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Connect", "Connect…"),
            SettingsUi.Loc("Settings.HomeCharging.ConnectHelp", "Validate the address and token, then discover chargers."));
        connect.Click += (_, _) => _ = SendConnectAsync(forceStoredToken: false);

        reconnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Reconnect", "Reconnect with saved token…"),
            SettingsUi.Loc("Settings.HomeCharging.ReconnectHelp", "Use the token already in protected storage."));
        reconnect.Click += (_, _) => _ = SendConnectAsync(forceStoredToken: true);

        discover = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Discover", "Refresh discovery…"),
            SettingsUi.Loc("Settings.HomeCharging.DiscoverHelp", "Ask the configured session for its charger list."));
        discover.Click += (_, _) => _ = SendHomeAsync(SettingsHomeAssistantAction.RefreshDiscovery);

        pair = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Pair", "Pair charger…"),
            SettingsUi.Loc("Settings.HomeCharging.PairHelp", "Save the selected entity mapping for this charger."));
        pair.Click += (_, _) => _ = Pair();

        erase = SettingsUi.Button(
            SettingsUi.Loc("Settings.HomeCharging.Erase", "Erase connection…"),
            SettingsUi.Loc("Settings.HomeCharging.EraseHelp", "Remove the stored token and paired session."));
        erase.Click += async (_, _) =>
        {
            if (await ConfirmEraseAsync())
            {
                await SendHomeAsync(SettingsHomeAssistantAction.Erase);
            }
        };

        actions.AddRange(new[] { connect, reconnect, discover, pair, erase });
        var actionPanel = new NowWrapPanel();
        foreach (var button in actions)
        {
            actionPanel.Children.Add(button);
        }

        Refresh();
        Content = SettingsUi.Rows(
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.Address", "Home Assistant address"), address,
                SettingsUi.Loc("Settings.HomeCharging.AddressNote",
                    "Only the address is saved. The token stays in protected storage.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.Token", "Long-lived access token"), token,
                SettingsUi.Loc("Settings.HomeCharging.TokenNote",
                    "Masked, never written to preferences, logs or diagnostics.")),
            error,
            actionPanel,
            availability,
            SettingsUi.Row(
                SettingsUi.Loc("Settings.HomeCharging.Charger", "Discovered charger"), chargers,
                SettingsUi.Loc("Settings.HomeCharging.ChargerNote",
                    "Populated only after a successful discovery.")),
            SettingsUi.Label(
                SettingsUi.Loc("Settings.HomeCharging.Entities", "Entity mapping"), "HisBodyTextStyle"),
            mapping,
            status);
        if (Content is FrameworkElement root)
        {
            root.Loaded += (_, _) => RefreshActionAvailability();
        }
    }

    public event EventHandler<HomeAssistantRequestArgs>? Requested;

    public event EventHandler<HomeAssistantPairArgs>? PairRequested;

    public UIElement Content { get; }

    /// <summary>Re-reads discovery and the mapping after a host action completes.</summary>
    public void Refresh()
    {
        chargers.SelectionChanged -= OnChargerChanged;
        chargers.Items.Clear();
        var host = context.HomeAssistant;
        if (host is null || !host.IsConfigured)
        {
            chargers.Items.Add(new ComboBoxItem
            {
                Content = SettingsUi.Loc("Settings.HomeCharging.NotConfigured",
                    "No configured Home Assistant session"),
                Tag = string.Empty
            });
            chargers.SelectedIndex = 0;
            chargers.IsEnabled = false;
        }
        else
        {
            foreach (var charger in host.DiscoveredChargers)
            {
                chargers.Items.Add(new ComboBoxItem { Content = charger.Name, Tag = charger.Id });
            }

            chargers.SelectedIndex = chargers.Items.Count == 0 ? -1 : 0;
            chargers.IsEnabled = chargers.Items.Count > 0;
        }

        chargers.SelectionChanged += OnChargerChanged;
        OnChargerChanged(null, null!);
    }

    private void OnChargerChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (SettingsUi.Selected<string>(chargers) is not { Length: > 0 } id
            || context.HomeAssistant?.DiscoveredChargers.FirstOrDefault(charger => charger.Id == id)
                is not { } charger)
        {
            editing = new HomeChargerEntityMap();
        }
        else
        {
            editing = charger.Entities with { };
        }

        mapping.Children.Clear();
        entityChoices.Clear();
        var entities = context.HomeAssistant?.LastDiscovery?.Entities ?? [];
        foreach (var field in fields)
        {
            var choices = new List<(string Label, string Value)>
            {
                (SettingsUi.Loc("Settings.HomeCharging.NotMapped", "Not mapped"), string.Empty)
            };
            choices.AddRange(entities.Select(entity => (entity.Name, entity.Id)));
            var combo = SettingsUi.Choice(field.Label, choices, field.Get(editing) ?? string.Empty);
            entityChoices[field.Label] = combo;
            combo.SelectionChanged += (_, _) =>
            {
                var value = SettingsUi.Selected<string>(combo) ?? string.Empty;
                field.Set(editing, value);
                RefreshActionAvailability();
            };
            mapping.Children.Add(SettingsUi.Row(field.Label, combo));
        }

        RefreshActionAvailability();
    }

    private void RefreshActionAvailability()
    {
        var configured = context.HomeAssistant?.IsConfigured == true;
        var hasCharger = SettingsUi.Selected<string>(chargers) is { Length: > 0 };
        var mappingUsable = editing.IsUsable;
        actions[0].IsEnabled = Requested is not null && !actionPending;
        reconnect.IsEnabled = Requested is not null && !actionPending && configured;
        discover.IsEnabled = Requested is not null && !actionPending && configured;
        pair.IsEnabled = FunctionalUxPresentation.CanPairHomeCharger(
            handlerAvailable: PairRequested is not null,
            hasCharger,
            mappingUsable,
            actionPending)
            && configured;
        erase.IsEnabled = Requested is not null && !actionPending && configured;
        availability.Text = actionPending
            ? SettingsUi.Loc(
                "Settings.HomeCharging.Pending",
                "Home Assistant action in progress…")
            : Requested is null || PairRequested is null
                ? SettingsUi.Loc(
                    "Settings.HomeCharging.Unavailable",
                    "Home Assistant actions are not available in this build.")
            : !configured
            ? SettingsUi.Loc(
                "Settings.HomeCharging.ActionsUnavailable",
                "Connect Home Assistant before reconnecting, discovering or pairing a charger.")
            : !hasCharger
                ? SettingsUi.Loc(
                    "Settings.HomeCharging.NoChargers",
                    "The configured connection has not discovered a charger.")
                : !mappingUsable
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        SettingsUi.Loc(
                            "Settings.HomeCharging.MappingRequired",
                            "Map {0} before pairing."),
                        string.Join(", ", MissingFieldNames(editing)))
                : SettingsUi.Loc(
                    "Settings.HomeCharging.ChargerReady",
                    "The selected charger can be paired with the entity mapping below.");
    }

    private bool TryAddress(out Uri? uri)
    {
        uri = null;
        var text = address.Text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || parsed.Scheme is not ("http" or "https")
            || parsed.UserInfo.Length > 0)
        {
            error.Visibility = Visibility.Visible;
            return false;
        }

        error.Visibility = Visibility.Collapsed;
        uri = parsed;
        preferences.Set(SettingsPreferences.HomeAssistantAddress, text);
        return true;
    }

    private async Task SendConnectAsync(bool forceStoredToken)
    {
        if (!TryBeginAction())
        {
            return;
        }

        Uri? uri = null;
        if (!forceStoredToken && !TryAddress(out uri))
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.InvalidAddress",
                "Fix the Home Assistant address first.");
            EndAction();
            return;
        }

        var secret = forceStoredToken ? string.Empty : token.Password;
        Uri? fallback = null;
        if (uri is null
            && Uri.TryCreate(preferences.Get(SettingsPreferences.HomeAssistantAddress),
                UriKind.Absolute, out var saved))
        {
            fallback = saved;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (Requested is null)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.Unavailable",
                "Home Assistant actions are not available in this build.");
            token.Password = string.Empty;
            EndAction();
            return;
        }

        try
        {
            try
            {
                Requested.Invoke(this, new HomeAssistantRequestArgs
                {
                    Action = SettingsHomeAssistantAction.Connect,
                    Address = uri ?? fallback,
                    Token = secret,
                    Completion = completion
                });
            }
            finally
            {
                token.Password = string.Empty;
            }

            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            if (result.Succeeded)
            {
                Refresh();
            }
        }
        finally
        {
            EndAction();
        }
    }

    private async Task SendHomeAsync(SettingsHomeAssistantAction action)
    {
        if (!TryBeginAction())
        {
            return;
        }

        if (Requested is null)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.Unavailable",
                "Home Assistant actions are not available in this build.");
            EndAction();
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Requested.Invoke(this, new HomeAssistantRequestArgs
            {
                Action = action,
                Completion = completion
            });
            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            Refresh();
        }
        finally
        {
            EndAction();
        }
    }

    private async Task Pair()
    {
        if (!TryBeginAction())
        {
            return;
        }

        if (SettingsUi.Selected<string>(chargers) is not { Length: > 0 } id)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.NoCharger",
                "Pair a charger after a successful discovery.");
            EndAction();
            return;
        }

        if (PairRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.HomeCharging.Unavailable",
                "Home Assistant actions are not available in this build.");
            EndAction();
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var selected = new HomeChargerEntityMap();
        foreach (var field in fields)
        {
            field.Set(selected, entityChoices[field.Label] is { } combo
                ? SettingsUi.Selected<string>(combo)
                : field.Get(editing));
        }

        if (!selected.IsUsable)
        {
            status.Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc(
                    "Settings.HomeCharging.MappingRequired",
                    "Map {0} before pairing."),
                string.Join(", ", MissingFieldNames(selected)));
            EndAction();
            return;
        }

        try
        {
            PairRequested.Invoke(this, new HomeAssistantPairArgs
            {
                ChargerId = id,
                Entities = selected,
                Completion = completion
            });
            status.Text = (await SettingsUi.AwaitResult(
                completion, message => status.Text = message)).Message;
        }
        finally
        {
            EndAction();
        }
    }

    private bool TryBeginAction()
    {
        if (actionPending)
        {
            return false;
        }

        actionPending = true;
        status.Text = SettingsUi.Loc(
            "Settings.HomeCharging.Pending", "Home Assistant action in progress…");
        RefreshActionAvailability();
        return true;
    }

    private void EndAction()
    {
        actionPending = false;
        RefreshActionAvailability();
    }

    private async Task<bool> ConfirmEraseAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = status.XamlRoot,
                Title = SettingsUi.Loc("Settings.HomeCharging.EraseTitle", "Erase Home Assistant?"),
                Content = SettingsUi.Label(SettingsUi.Loc("Settings.HomeCharging.EraseBody",
                    "This removes the stored token and the paired session. The address is kept.")),
                PrimaryButtonText = SettingsUi.Loc("Settings.HomeCharging.Erase", "Erase connection"),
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

    private static IReadOnlyList<string> MissingFieldNames(
        HomeChargerEntityMap mapping)
    {
        if (mapping.MissingRequired.Count == 0)
        {
            return [];
        }

        var names = new List<string>();
        if (string.IsNullOrEmpty(mapping.ChargingState))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.ChargingState", "Charging state"));
        }

        if (string.IsNullOrEmpty(mapping.Power))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.Power", "Power"));
        }

        if (string.IsNullOrEmpty(mapping.SessionEnergy))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.SessionEnergy", "Session energy"));
        }

        if (string.IsNullOrEmpty(mapping.ChargingSwitch))
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.ChargingSwitch", "Charging switch"));
        }

        if (names.Count == 0)
        {
            names.Add(SettingsUi.Loc(
                "Settings.HomeCharging.Entities", "Entity mapping"));
        }

        return names;
    }

    private static List<(string Label, Func<HomeChargerEntityMap, string?> Get,
        Action<HomeChargerEntityMap, string?> Set)> EntityFields() =>
    [
        (SettingsUi.Loc("Settings.HomeCharging.ChargingState", "Charging state"),
            map => map.ChargingState, (map, value) => map.ChargingState = value),
        (SettingsUi.Loc("Settings.HomeCharging.Power", "Power"),
            map => map.Power, (map, value) => map.Power = value),
        (SettingsUi.Loc("Settings.HomeCharging.SessionEnergy", "Session energy"),
            map => map.SessionEnergy, (map, value) => map.SessionEnergy = value),
        (SettingsUi.Loc("Settings.HomeCharging.LifetimeEnergy", "Lifetime energy"),
            map => map.LifetimeEnergy, (map, value) => map.LifetimeEnergy = value),
        (SettingsUi.Loc("Settings.HomeCharging.CurrentLimit", "Current limit"),
            map => map.CurrentLimit, (map, value) => map.CurrentLimit = value),
        (SettingsUi.Loc("Settings.HomeCharging.CurrentLimitNumber", "Current limit (number)"),
            map => map.CurrentLimitNumber, (map, value) => map.CurrentLimitNumber = value),
        (SettingsUi.Loc("Settings.HomeCharging.ChargingSwitch", "Charging switch"),
            map => map.ChargingSwitch, (map, value) => map.ChargingSwitch = value),
        (SettingsUi.Loc("Settings.HomeCharging.ChargingEnabled", "Charging enabled"),
            map => map.ChargingEnabled, (map, value) => map.ChargingEnabled = value),
        (SettingsUi.Loc("Settings.HomeCharging.CableLock", "Cable lock"),
            map => map.CableLock, (map, value) => map.CableLock = value),
        (SettingsUi.Loc("Settings.HomeCharging.VehicleBattery", "Vehicle battery"),
            map => map.VehicleBattery, (map, value) => map.VehicleBattery = value)
    ];
}
