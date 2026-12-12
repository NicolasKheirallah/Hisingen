using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Hisingen.App.Views.Settings;

/// <summary>Fleet rows with a persisted order, nickname, brand and per-car palette, a detach
/// switch and a thumbnail when the image cache has one. Every write is scoped to the row's
/// identity and reads back through the same helpers the rest of the app uses. Switching the
/// active car and reconnecting a detached car are host actions with reported outcomes; the panel
/// never claims a car is connected just because a button was pressed.
/// </summary>
internal sealed class GarageSection : IDisposable
{
    private readonly PreferencesStore preferences;
    private readonly SettingsServiceContext context;
    private readonly ThemeDefinitionStore themes;
    private readonly StackPanel rows;
    private readonly TextBlock summary;
    private readonly TextBlock status;
    private readonly VehicleImageCache images;

    public GarageSection(PreferencesStore preferences, SettingsServiceContext context)
    {
        this.preferences = preferences;
        this.context = context;
        themes = new ThemeDefinitionStore(preferences);
        themes.Changed += Refresh;
        context.Changed += Refresh;
        images = new VehicleImageCache(AppDataDirectory.Combine("Images"));

        rows = new StackPanel { Spacing = 16 };
        summary = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        status = SettingsUi.Label(string.Empty, "HisBodyTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Refresh();

        Content = SettingsUi.Rows(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Garage.Note",
                    "Names, order and themes are stored for each car. Detaching hides a car without removing its account."),
                "HisLabelTextStyle", muted: true),
            summary,
            BrandDefaults(),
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
        var ordered = SettingsParityPreferences.OrderedFleet(preferences, context.Vehicles);
        summary.Text = SummaryText(ordered);
        if (ordered.Count == 0)
        {
            rows.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Garage.NoVehicles",
                    "No cars have been discovered in this build."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        for (var index = 0; index < ordered.Count; index++)
        {
            rows.Children.Add(Row(ordered[index], ordered, index));
        }
    }

    private UIElement BrandDefaults()
    {
        var panel = new StackPanel { Spacing = 6 };
        var brands = context.Vehicles
            .Select(vehicle => vehicle.Provider)
            .Where(provider => !string.IsNullOrWhiteSpace(provider))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(provider => provider, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (brands.Length == 0)
        {
            return panel;
        }

        var heading = SettingsUi.Label(
            SettingsUi.Loc("Settings.Garage.BrandDefaults", "Brand theme defaults"),
            "HisBodyTextStyle");
        panel.Children.Add(heading);
        panel.Children.Add(SettingsUi.Label(
            SettingsUi.Loc("Settings.Garage.BrandDefaultsNote",
                "Used when a car has no theme of its own. The global theme stays the fallback."),
            "HisLabelTextStyle", muted: true));
        foreach (var brand in brands)
        {
            var label = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Garage.BrandTheme", "{0} theme"),
                BrandName(brand));
            var current = VehiclePreferenceStore.BrandTheme(preferences, brand);
            var options = ThemeOptions();
            var choice = SettingsUi.Choice(
                label, options,
                options.Any(option => option.Value == current) ? current : string.Empty);
            choice.SelectionChanged += (_, _) =>
            {
                if (SettingsUi.Selected<string>(choice) is { } selected)
                {
                    VehiclePreferenceStore.SetBrandTheme(preferences, brand, selected);
                    context.ApplyGaragePreferences?.Invoke();
                }
            };
            panel.Children.Add(SettingsUi.Row(label, choice));
        }

        return panel;
    }

    private UIElement Row(FleetVehicle vehicle, IReadOnlyList<FleetVehicle> ordered, int index)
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
        void CommitNickname()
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
        }

        nickname.LostFocus += (_, _) => CommitNickname();
        nickname.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                CommitNickname();
                args.Handled = true;
            }
        };

        var current = VehiclePreferenceStore.Theme(preferences, vin);
        var themeOptions = ThemeOptions();
        var theme = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Garage.Theme", "Theme"), themeOptions,
            themeOptions.Any(option => option.Value == current) ? current : string.Empty);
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

        var up = SettingsUi.Button(
            SettingsUi.Loc("Settings.Garage.MoveUp", "Move up"),
            SettingsUi.Loc("Settings.Garage.MoveUpHelp", "Move this car earlier in the garage."));
        up.IsEnabled = index > 0;
        up.Click += (_, _) =>
        {
            SettingsParityPreferences.MoveFleetVehicle(preferences, ordered, index, -1);
            Refresh();
        };
        var down = SettingsUi.Button(
            SettingsUi.Loc("Settings.Garage.MoveDown", "Move down"),
            SettingsUi.Loc("Settings.Garage.MoveDownHelp", "Move this car later in the garage."));
        down.IsEnabled = index < ordered.Count - 1;
        down.Click += (_, _) =>
        {
            SettingsParityPreferences.MoveFleetVehicle(preferences, ordered, index, 1);
            Refresh();
        };
        var resetOrder = SettingsUi.Button(
            SettingsUi.Loc("Settings.Garage.ResetOrder", "Reset order"),
            SettingsUi.Loc("Settings.Garage.ResetOrderHelp", "Return the fleet to discovery order."));
        resetOrder.Click += (_, _) =>
        {
            SettingsParityPreferences.ResetFleetOrder(preferences);
            Refresh();
        };

        // Every row repeats the same captions, so each control also names its car.
        var who = heading.Text;
        foreach (var (control, caption) in new (FrameworkElement, string)[]
        {
            (nickname, SettingsUi.Loc("Settings.Garage.Nickname", "Nickname")),
            (theme, SettingsUi.Loc("Settings.Garage.Theme", "Theme")),
            (detached, SettingsUi.Loc("Settings.Garage.Detached", "Hide this car")),
            (switchButton, SettingsUi.Loc("Settings.Garage.SetActive", "Set active")),
            (reconnect, SettingsUi.Loc("Settings.Garage.Reconnect", "Reconnect…")),
            (up, SettingsUi.Loc("Settings.Garage.MoveUp", "Move up")),
            (down, SettingsUi.Loc("Settings.Garage.MoveDown", "Move down")),
            (resetOrder, SettingsUi.Loc("Settings.Garage.ResetOrder", "Reset order"))
        })
        {
            AutomationProperties.SetName(control, caption + " · " + who);
        }

        var buttons = new NowWrapPanel();
        buttons.Children.Add(switchButton);
        buttons.Children.Add(reconnect);
        buttons.Children.Add(up);
        buttons.Children.Add(down);

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (Thumbnail(vin) is { } thumbnail)
        {
            nameRow.Children.Add(thumbnail);
        }

        nameRow.Children.Add(SettingsUi.Stack(heading, nickname, nicknameError));

        return SettingsUi.Rows(
            nameRow,
            SettingsUi.Row(SettingsUi.Loc("Settings.Garage.Theme", "Theme"), theme),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Garage.Detached", "Hide this car"), detached,
                SettingsUi.Loc("Settings.Garage.DetachedHelp",
                    "The account stays connected; the car is hidden until restored.")),
            buttons,
            resetOrder);
    }

    private List<(string Label, string Value)> ThemeOptions()
    {
        var options = new List<(string Label, string Value)>
        {
            (SettingsUi.Loc("Settings.Garage.UseDefault", "Use default"), string.Empty)
        };
        options.AddRange(ThemeCatalog.All.Select(palette =>
            (SplitName(palette.ToString()), ThemeCatalog.SourceId(palette))));
        options.AddRange(themes.All().Select(definition =>
            (definition.Name, ThemeSelection.ForCustom(definition.Id).RawId)));
        return options;
    }

    private Image? Thumbnail(string vin)
    {
        try
        {
            if (images.FindAny(vin, 0) is not { } path)
            {
                return null;
            }

            var image = new Image
            {
                Width = 72,
                Height = 44,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
                Source = new BitmapImage(new Uri(path))
            };
            AutomationProperties.SetName(image,
                SettingsUi.Loc("Settings.Garage.Thumbnail", "Cached car image"));
            image.VerticalAlignment = VerticalAlignment.Center;
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string SummaryText(IReadOnlyList<FleetVehicle> ordered)
    {
        var detached = ordered.Count(vehicle => VehiclePreferenceStore.IsDetached(preferences, vehicle.Vin));
        var selected = context.SelectedScope?.Invoke();
        var active = selected is null ? 0 : 1;
        var accounts = ordered
            .Select(vehicle => vehicle.Provider + "\u001f" + vehicle.AccountId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        return string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            SettingsUi.Loc("Settings.Garage.Summary",
                "{0} cars · {1} shown · {2} hidden · {3} accounts · {4} active"),
            ordered.Count,
            ordered.Count - detached,
            detached,
            accounts,
            active);
    }

    private static string BrandName(string provider) => provider.ToLowerInvariant() switch
    {
        "polestar" => "Polestar",
        "volvo" => "Volvo",
        _ => provider
    };

    private static string SplitName(string value) =>
        string.Concat(value.Select((letter, index) =>
            index > 0 && char.IsUpper(letter) ? " " + letter : letter.ToString()));
}
