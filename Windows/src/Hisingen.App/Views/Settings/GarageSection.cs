using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

/// <summary>Fleet rows with a nickname, per-car palette and a detach/restore switch. Every write
/// is scoped to the row's VIN and reads back through the same helpers the rest of the app uses.
/// Switching the active car and reconnecting a detached car are host actions with reported
/// outcomes; the panel never claims a car is connected just because a button was pressed.
/// </summary>
internal sealed class GarageSection : IDisposable
{
    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly ThemeDefinitionStore themes;
    private readonly StackPanel rows;
    private readonly TextBlock status;

    public GarageSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;
        themes = new ThemeDefinitionStore(preferences);
        themes.Changed += Refresh;
        context.Changed += Refresh;

        rows = new StackPanel { Spacing = 16 };
        status = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Refresh();

        Content = SettingsUi.Rows(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Garage.Note",
                    "Names and themes are stored for each car. Detaching hides a car without removing its account."),
                "HisLabelTextStyle", muted: true),
            rows,
            status);
    }

    public event EventHandler<FleetVehicle>? SwitchRequested;

    public event EventHandler<FleetVehicle>? ReconnectRequested;

    public UIElement Content { get; }

    public void Dispose()
    {
        themes.Changed -= Refresh;
        context.Changed -= Refresh;
    }

    private void Refresh()
    {
        rows.Children.Clear();
        if (context.Vehicles.Count == 0)
        {
            rows.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Garage.NoVehicles",
                    "No cars have been discovered in this build."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var vehicle in context.Vehicles)
        {
            rows.Children.Add(Row(vehicle));
        }
    }

    private UIElement Row(FleetVehicle vehicle)
    {
        var vin = vehicle.Vin;
        string Heading(string? nickname)
        {
            var name = string.IsNullOrWhiteSpace(nickname) ? vehicle.Label : nickname;
            if (!preferences.Get(PreferenceKeys.PrivacyRedactionEnabled))
            {
                return string.IsNullOrWhiteSpace(name) || string.Equals(name, vin, StringComparison.OrdinalIgnoreCase)
                    ? vin : $"{name} · {vin}";
            }

            var redacted = DiagnosticRedactor.RedactVins(name?.Replace(vin, string.Empty, StringComparison.OrdinalIgnoreCase)).Trim();
            return string.IsNullOrWhiteSpace(redacted)
                ? SettingsUi.Loc("HomeChargerVehicleLabel.Text", "Vehicle") : redacted;
        }

        var savedNickname = VehiclePreferenceStore.Nickname(preferences, vin);
        var heading = SettingsUi.Label(Heading(savedNickname));
        var nickname = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Garage.Nickname", "Nickname"),
            preferences.Get(PreferenceKeys.PrivacyRedactionEnabled)
                ? DiagnosticRedactor.RedactVins(savedNickname) : savedNickname, 220);
        var initialNickname = nickname.Text;
        var nicknameError = SettingsUi.Error(
            SettingsUi.Loc("Settings.Garage.NicknameError", "Use at most 40 characters."));
        nickname.LostFocus += (_, _) =>
        {
            var value = nickname.Text.Trim();
            if (string.Equals(value, initialNickname, StringComparison.Ordinal))
            {
                return;
            }
            if (value.Length > 40)
            {
                nicknameError.Visibility = Visibility.Visible;
                return;
            }

            nicknameError.Visibility = Visibility.Collapsed;
            VehiclePreferenceStore.SetNickname(preferences, vin, value);
            initialNickname = value;
            heading.Text = Heading(value);
            context.ApplyGaragePreferences?.Invoke();
        };

        var options = new List<(string Label, string Value)>
        {
            (SettingsUi.Loc("Settings.Common.Default", "Use default"), string.Empty)
        };
        options.AddRange(ThemeCatalog.All
            .Select(palette => (SplitName(palette.ToString()), ThemeCatalog.SourceId(palette))));
        options.AddRange(themes.All().Select(definition =>
            (definition.Name, ThemeSelection.ForCustom(definition.Id).RawId)));
        var current = VehiclePreferenceStore.Theme(preferences, vin);
        var theme = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Garage.Theme", "Theme"), options,
            options.Any(option => option.Value == current) ? current : string.Empty);
        theme.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<string>(theme) is { } selected)
            {
                VehiclePreferenceStore.SetTheme(preferences, vin, selected);
                context.ApplyGaragePreferences?.Invoke();
            }
        };

        var detached = SettingsUi.Toggle(
            SettingsUi.Loc("Settings.Garage.Detached", "Hide this car"),
            VehiclePreferenceStore.IsDetached(preferences, vin),
            SettingsUi.Loc("Settings.Garage.DetachedHelp",
                "The account stays connected; the car is hidden until restored."));
        var switchButton = SettingsUi.Button(
            SettingsUi.Loc("Settings.Garage.SetActive", "Set active"),
            SettingsUi.Loc("Settings.Garage.SetActiveHelp", "Select this car for the other tabs."));
        switchButton.Click += (_, _) =>
        {
            if (SwitchRequested is null)
            {
                status.Text = SettingsUi.Loc("Settings.Garage.SwitchUnavailable",
                    "Switching cars is not available in this build.");
                return;
            }

            SwitchRequested.Invoke(this, vehicle);
            status.Text = SettingsUi.Loc("Settings.Garage.SwitchSent", "Switch request sent.");
        };

        var reconnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.Garage.Reconnect", "Reconnect…"),
            SettingsUi.Loc("Settings.Garage.ReconnectHelp", "Ask the host to connect this car again."));
        var selected = context.SelectedScope?.Invoke() == vehicle.Scope;
        switchButton.IsEnabled = !detached.IsOn && !selected;
        reconnect.IsEnabled = !detached.IsOn;
        detached.Toggled += (_, _) =>
        {
            VehiclePreferenceStore.SetDetached(preferences, vin, detached.IsOn);
            switchButton.IsEnabled = !detached.IsOn
                && context.SelectedScope?.Invoke() != vehicle.Scope;
            reconnect.IsEnabled = !detached.IsOn;
            context.ApplyGarageVisibility?.Invoke();
        };
        reconnect.Click += (_, _) =>
        {
            if (ReconnectRequested is null)
            {
                status.Text = SettingsUi.Loc("Settings.Garage.ReconnectUnavailable",
                    "Reconnecting is not available in this build.");
                return;
            }

            ReconnectRequested.Invoke(this, vehicle);
        };

        var buttons = new NowWrapPanel();
        buttons.Children.Add(switchButton);
        buttons.Children.Add(reconnect);

        return SettingsUi.Rows(
            heading,
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Garage.Nickname", "Nickname"),
                SettingsUi.Stack(nickname, nicknameError)),
            SettingsUi.Row(SettingsUi.Loc("Settings.Garage.Theme", "Theme"), theme),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Garage.Detached", "Hide this car"), detached,
                SettingsUi.Loc("Settings.Garage.DetachedHelp",
                    "The account stays connected; the car is hidden until restored.")),
            buttons);
    }

    private static string SplitName(string value) =>
        string.Concat(value.Select((letter, index) =>
            index > 0 && char.IsUpper(letter) ? " " + letter : letter.ToString()));
}
