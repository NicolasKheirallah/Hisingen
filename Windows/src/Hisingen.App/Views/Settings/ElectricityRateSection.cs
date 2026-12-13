using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// The electricity destination plus the connected-service panels the catalog files beside it.
/// Every numeric field validates against the source bounds before it writes, and every external
/// connection is a reported host action. No price, fee or connected status is invented here.
/// </summary>
internal sealed class ElectricityRateSection
{
    private readonly PreferencesStore preferences;
    private readonly Func<IReadOnlyList<EnergySourceChoice>>? solarLocationChoices;
    private readonly TextBlock carbonStatus;
    private readonly PasswordBox carbonKey;
    private readonly TextBlock tibberStatus;
    private readonly TextBlock meterStatus;
    private readonly StackPanel overstayRules;

    public ElectricityRateSection(PreferencesStore preferences,
        Func<IReadOnlyList<EnergySourceChoice>>? solarLocationChoices = null)
    {
        this.preferences = preferences;
        this.solarLocationChoices = solarLocationChoices;

        carbonStatus = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        carbonKey = SettingsUi.Password(
            SettingsUi.Loc("Settings.Electricity.GridApiKey", "Electricity Maps API key"));
        tibberStatus = Status();
        meterStatus = Status();
        overstayRules = new StackPanel { Spacing = 8 };
        RefreshRules();

        Sections["electricity"] = SettingsUi.Rows(
            SettingsUi.HeadingOrLabel(
                SettingsUi.Loc("Settings.Electricity.Contract", "Contract and price")),
            ChoiceRow(
                SettingsUi.Loc("Settings.Electricity.Country", "Market country"),
                SettingsPreferences.MarketCountry,
                new[]
                {
                    (SettingsUi.Loc("Settings.Electricity.Sweden", "Sweden"), "sweden"),
                    (SettingsUi.Loc("Settings.Electricity.OtherCountry", "Other country"), "other")
                }),
            ChoiceRow(
                SettingsUi.Loc("Settings.Electricity.Zone", "Price zone"),
                SettingsPreferences.PriceZone,
                new[] { ("SE1", "SE1"), ("SE2", "SE2"), ("SE3", "SE3"), ("SE4", "SE4") }),
            ChoiceRow(
                SettingsUi.Loc("Settings.Electricity.Provider", "Supplier"),
                SettingsPreferences.ElectricityProvider,
                new[]
                {
                    (SettingsUi.Loc("Settings.Electricity.OtherProvider", "Other"), "other"),
                    ("Tibber", "tibber")
                }),
            ChoiceRow(
                SettingsUi.Loc("Settings.Electricity.ContractType", "Price resolution"),
                SettingsPreferences.PriceContract,
                new[]
                {
                    (SettingsUi.Loc("Settings.Electricity.QuarterHour", "15 minutes"), "quarterHour"),
                    (SettingsUi.Loc("Settings.Electricity.Hourly", "Hourly"), "hourly")
                }),
            ChoiceRow(
                SettingsUi.Loc("Settings.Electricity.RateMode", "Rate source"),
                SettingsPreferences.RateMode,
                new[]
                {
                    (SettingsUi.Loc("Settings.Electricity.FixedRate", "Fixed price"), "fixed"),
                    (SettingsUi.Loc("Settings.Electricity.AutomaticRate", "Spot price plus charges"), "automatic")
                }),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.FixedPrice", "Fixed price per kWh"),
                PreferenceKeys.ElectricityPricePerKwh, 0.01, 1_000),
            TextRow(
                SettingsUi.Loc("Settings.Electricity.Currency", "Currency symbol"),
                PreferenceKeys.ElectricityCurrencySymbol,
                SettingsUi.Loc("Settings.Electricity.CurrencyNote",
                    "Used with the fixed price in cost and planner figures.")),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.Markup", "Supplier markup (öre/kWh)"),
                SettingsPreferences.Markup, 0, 1_000),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.OtherCharges", "Energy tax and grid fee (öre/kWh)"),
                SettingsPreferences.OtherCharges, 0, 1_000),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.IncludesVat", "Price includes VAT"),
                Toggle(PreferenceKeys.ElectricityIncludesVat,
                    SettingsUi.Loc("Settings.Electricity.IncludesVat", "Price includes VAT")),
                SettingsUi.Loc("Settings.Electricity.VatNote",
                    "When on, the 25% rate is applied to the retail total.")),

            SettingsUi.HeadingOrLabel(
                SettingsUi.Loc("Settings.Electricity.EuropeanSpot", "European spot (ENTSO-E)")),
            EuropeanSpotRows(),

            SettingsUi.HeadingOrLabel(SettingsUi.Loc("Settings.Electricity.Night", "Night tariff")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.NightEnabled", "Use a separate night price"),
                Toggle(SettingsPreferences.NightTariff,
                    SettingsUi.Loc("Settings.Electricity.NightEnabled", "Use a separate night price")),
                SettingsUi.Loc("Settings.Electricity.NightNote",
                    "Off by default: estimates keep the ordinary price until this is on.")),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.NightPrice", "Night price per kWh"),
                SettingsPreferences.NightPrice, 0.01, 1_000),
            IntegerRow(
                SettingsUi.Loc("Settings.Electricity.NightStart", "Night starts at"),
                SettingsPreferences.NightStart, 0, 23),
            IntegerRow(
                SettingsUi.Loc("Settings.Electricity.NightEnd", "Night ends at"),
                SettingsPreferences.NightEnd, 0, 23),

            SettingsUi.HeadingOrLabel(SettingsUi.Loc("Settings.Electricity.Carbon", "Grid carbon")),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.GridCarbon", "Grid carbon (g CO₂/kWh)"),
                SettingsPreferences.GridCarbon, 1, 1_200),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.GridApiKey", "Electricity Maps API key"),
                SettingsUi.Stack(carbonKey, CarbonKeyButtons()),
                SettingsUi.Loc("Settings.Electricity.GridApiNote",
                    "The key is masked and stored by the app, never in a settings archive.")),
            carbonStatus,

            SettingsUi.HeadingOrLabel(
                SettingsUi.Loc("Settings.Electricity.Overstay", "Idle and overstay fees")),
            OverstayEditor(),
            overstayRules);

        Sections["electricitySupplier"] = SettingsUi.Rows(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Electricity.TibberNote",
                    "A Tibber home supplies quarter-hour prices when a token is connected. No home is assumed."),
                "HisLabelTextStyle", muted: true),
            ProviderButtons("tibber", tibberStatus));

        Sections["gridTariff"] = SettingsUi.Rows(
            GridTariffRows());

        Sections["houseMeter"] = SettingsUi.Rows(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Electricity.HouseMeterNote",
                    "A meter connection is reported by the host. This page never claims live power."),
                "HisLabelTextStyle", muted: true),
            ProviderButtons("perific", meterStatus));

        Sections["plannerSettings"] = SettingsUi.Rows(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Electricity.PlannerNote",
                    "The planner reads the cheapest hours from your price source. It changes nothing on the car unless auto-start is on."),
                "HisLabelTextStyle", muted: true),
            PlannerFeatureRow(),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.ChargerPower", "Assumed charger power (kW)"),
                SettingsPreferences.ChargerPower, 1, 250),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.HomeNetworkFee",
                    "Home charger grid fee (öre/kWh)"),
                SettingsPreferences.HomeChargingNetworkFee, 0, 1_000),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.SolarSize", "Solar array size (kWp)"),
                SettingsPreferences.SolarKwp, 0, 100),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.SolarTilt", "Panel tilt (degrees)"),
                SettingsPreferences.SolarTilt, 0, 90),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.SolarAzimuth", "Panel azimuth (degrees)"),
                SettingsPreferences.SolarAzimuth, -180, 180),
            SolarLocationRow(),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.PlannerAutoStart", "Auto-start charging in the window"),
                Toggle(SettingsPreferences.PlannerAutoStart,
                    SettingsUi.Loc("Settings.Electricity.PlannerAutoStart", "Auto-start charging in the window")),
                SettingsUi.Loc("Settings.Electricity.PlannerAutoStartNote",
                    "Sends the same start-charging command as Controls while the window runs. Hisingen does not send a stop command; use Controls to stop charging.")),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.PlannerKeepAwake", "Keep this PC awake for the window"),
                Toggle(SettingsPreferences.PlannerKeepAwake,
                    SettingsUi.Loc("Settings.Electricity.PlannerKeepAwake", "Keep this PC awake for the window")),
                SettingsUi.Loc("Settings.Electricity.PlannerKeepAwakeNote",
                    "Off by default. It cannot wake a PC that is already asleep.")));
    }

    /// <summary>The planner destination owns the feature switch that reveals it and its alerts.</summary>
    private UIElement PlannerFeatureRow()
    {
        var id = AppFeatures.Id(AppFeature.SmartChargingPlanner);
        var chosen = new HashSet<string>(
            preferences.Get(PreferenceKeys.EnabledDataFeatures), StringComparer.Ordinal);
        var label = SettingsUi.Loc("Settings.Electricity.PlannerFeature", "Smart Charging Planner");
        var toggle = SettingsUi.Toggle(label, chosen.Contains(id),
            SettingsUi.Loc("Settings.Electricity.PlannerFeatureNote",
                "Show the cheapest charging window to your charge limit."));
        AutomationProperties.SetName(toggle, label);
        toggle.Toggled += (_, _) =>
        {
            // Re-read the saved set: another section may have changed a data feature since
            // this panel was built, and writing the old snapshot back would undo it.
            chosen = new HashSet<string>(
                preferences.Get(PreferenceKeys.EnabledDataFeatures), StringComparer.Ordinal);
            if (toggle.IsOn)
            {
                chosen.Add(id);
            }
            else
            {
                chosen.Remove(id);
            }

            preferences.Set(PreferenceKeys.EnabledDataFeatures,
                AppFeatures.All.Where(feature => !AppFeatures.IsRemoteControl(feature))
                    .Select(AppFeatures.Id)
                    .Where(chosen.Contains)
                    .ToArray());
            Saved?.Invoke();
        };
        return SettingsUi.Row(label, toggle,
            SettingsUi.Loc("Settings.Electricity.PlannerFeatureNote",
                "Show the cheapest charging window to your charge limit."));
    }

    public event EventHandler<GridCarbonKeyArgs>? GridKeyRequested;

    public event EventHandler<ProviderSetupArgs>? ProviderRequested;
    public event Action? Saved;

    public Dictionary<string, UIElement> Sections { get; } = new(StringComparer.Ordinal);

    private static TextBlock Status()
    {
        var block = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(block, AutomationLiveSetting.Polite);
        return block;
    }

    private ToggleSwitch Toggle(PreferenceDescriptor<bool> descriptor, string label)
    {
        var toggle = SettingsUi.Toggle(label, preferences.Get(descriptor));
        toggle.Toggled += (_, _) =>
        {
            preferences.Set(descriptor, toggle.IsOn);
            Saved?.Invoke();
        };
        return toggle;
    }

    private UIElement ChoiceRow(string label, PreferenceDescriptor<string> descriptor,
        IReadOnlyList<(string Label, string Value)> options)
    {
        var combo = SettingsUi.Choice(label, options, preferences.Get(descriptor));
        combo.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<string>(combo) is { } value)
            {
                preferences.Set(descriptor, value);
                Saved?.Invoke();
            }
        };
        return SettingsUi.Row(label, combo);
    }

    private UIElement NumberRow(string label, PreferenceDescriptor<double> descriptor,
        double min, double max)
    {
        var field = SettingsUi.Number(
            label,
            SettingsUi.Format(preferences.Get(descriptor)),
            text => SettingsUi.TryDecimal(text, out var value) && value >= min && value <= max,
            string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Electricity.RangeError", "Enter a value from {0} to {1}."),
                SettingsUi.Format(min), SettingsUi.Format(max)));
        void Commit()
        {
            if (SettingsUi.TryDecimal(field.Field.Text, out var value)
                && value >= min && value <= max
                && Math.Abs(preferences.Get(descriptor) - value) > 1e-12)
            {
                preferences.Set(descriptor, value);
                Saved?.Invoke();
            }
        }

        field.Field.LostFocus += (_, _) => Commit();
        field.Field.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        return SettingsUi.Row(label, SettingsUi.Stack(field.Field, field.Error));
    }

    private UIElement TextRow(
        string label, PreferenceDescriptor<string> descriptor, string note)
    {
        var field = SettingsUi.TextBox(label, preferences.Get(descriptor));
        void Commit()
        {
            preferences.Set(descriptor, field.Text);
            Saved?.Invoke();
        }

        field.LostFocus += (_, _) => Commit();
        field.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        return SettingsUi.Row(label, field, note);
    }

    private UIElement IntegerRow(string label, PreferenceDescriptor<int> descriptor, int min, int max)
    {
        var field = SettingsUi.Number(
            label, preferences.Get(descriptor).ToString(System.Globalization.CultureInfo.CurrentCulture),
            text => int.TryParse(text.Trim(), out var value) && value >= min && value <= max,
            string.Format(System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Electricity.HourError", "Enter an hour from {0} to {1}."), min, max));
        field.Field.LostFocus += (_, _) => Commit();
        field.Field.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        return SettingsUi.Row(label, SettingsUi.Stack(field.Field, field.Error));

        void Commit()
        {
            if (int.TryParse(field.Field.Text.Trim(), out var value) && value >= min && value <= max
                && preferences.Get(descriptor) != value)
            {
                preferences.Set(descriptor, value);
                Saved?.Invoke();
            }
        }
    }

    /// <summary>The solar-forecast place: the car's own position by default, or one saved charge
    /// location. The choice writes the key the forecast reads; with no saved place the row is
    /// disabled and says the car's position is used, rather than offering a place that is not there.</summary>
    private UIElement SolarLocationRow()
    {
        var label = SettingsUi.Loc("Settings.Electricity.SolarLocation", "Solar forecast location");
        var saved = solarLocationChoices?.Invoke()
            ?? (Application.Current as App)?.SolarForecastLocationChoices()
            ?? [];
        var options = SolarLocationOptions(saved,
            SettingsUi.Loc("Settings.Electricity.SolarVehiclePosition", "Car's position"));
        var combo = SettingsUi.Choice(label, options, preferences.Get(App.SolarForecastLocationId));
        combo.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<string>(combo) is { } value)
            {
                preferences.Set(App.SolarForecastLocationId, value);
                Saved?.Invoke();
            }
        };
        if (saved.Count == 0)
        {
            combo.IsEnabled = false;
            return SettingsUi.Row(label, combo,
                SettingsUi.Loc("Settings.Electricity.SolarLocationNone",
                    "No saved charge locations are available. The car's position is used for the solar forecast."));
        }

        return SettingsUi.Row(label, combo,
            SettingsUi.Loc("Settings.Electricity.SolarLocationNote",
                "Forecasts use this place instead of the car's position."));
    }

    /// <summary>The picker options: the car's position first (the empty id), then each saved
    /// place in the order the car reported them.</summary>
    internal static IReadOnlyList<(string Label, string Value)> SolarLocationOptions(
        IReadOnlyList<EnergySourceChoice> saved, string vehicleLabel)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var options = new List<(string Label, string Value)> { (vehicleLabel, string.Empty) };
        options.AddRange(saved.Select(place => (place.Name, place.Id)));
        return options;
    }

    private UIElement CarbonKeyButtons()
    {
        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.SaveKey", "Save key…"),
            SettingsUi.Loc("Settings.Electricity.SaveKeyHelp", "Store the key in protected storage."));
        var erase = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.EraseKey", "Erase key"),
            SettingsUi.Loc("Settings.Electricity.EraseKeyHelp", "Remove the stored key."));
        Button[] actions = [save, erase];
        save.Click += (_, _) => AsyncFaults.FireAndForget("send-carbon-key", () => SendCarbonKeyAsync(erase: false, actions));
        erase.Click += (_, _) => AsyncFaults.FireAndForget("send-carbon-key", async () =>
        {
            if (await SettingsUi.ConfirmAsync(erase.XamlRoot,
                    SettingsUi.Loc("Settings.Electricity.EraseKeyTitle", "Erase the saved key?"),
                    SettingsUi.Loc("Settings.Electricity.EraseKeyBody",
                        "Grid carbon figures stop updating until you save a key again."),
                    SettingsUi.Loc("Settings.Electricity.EraseKey", "Erase key")))
            {
                await SendCarbonKeyAsync(erase: true, actions);
            }
        });
        var buttons = new NowWrapPanel();
        buttons.Children.Add(save);
        buttons.Children.Add(erase);
        return buttons;
    }

    private async Task SendCarbonKeyAsync(bool erase, IReadOnlyList<Button> actions)
    {
        if (GridKeyRequested is null)
        {
            carbonStatus.Text = SettingsUi.Loc("Settings.Electricity.KeyUnavailable",
                "Grid-carbon keys are not available in this build.");
            carbonKey.Password = string.Empty;
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var action in actions)
        {
            action.IsEnabled = false;
        }

        try
        {
            try
            {
                GridKeyRequested.Invoke(this, new GridCarbonKeyArgs
                {
                    Key = erase ? string.Empty : carbonKey.Password,
                    Erase = erase,
                    Completion = completion
                });
            }
            finally
            {
                carbonKey.Password = string.Empty;
            }

            var result = await SettingsUi.AwaitResult(
                completion, message => carbonStatus.Text = message);
            carbonStatus.Text = result.Message;
            if (erase && result.Succeeded)
            {
                preferences.Set(SettingsPreferences.HasGridCarbonKey, false);
            }
        }
        finally
        {
            foreach (var action in actions)
            {
                action.IsEnabled = true;
            }
        }
    }

    /// <summary>
    /// The ENTSO-E connection used when the market is outside Sweden. The zone and token are
    /// verified by the host before either is stored; the panel only forwards the transient token.
    /// </summary>
    private UIElement EuropeanSpotRows()
    {
        var zone = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Electricity.EuropeanZone", "Day-ahead price zone"),
            new[]
            {
                (SettingsUi.Loc("Settings.Electricity.ChooseZone", "Choose a zone"), string.Empty)
            }.Concat(Enum.GetValues<EuropeanSpotZone>()
                .Select(item => (item.RawValue(), item.RawValue())))
                .ToArray(),
            preferences.Get(SettingsPreferences.EuropeanSpotZone));
        var key = SettingsUi.Password(
            SettingsUi.Loc("Settings.Electricity.EntsoeToken", "ENTSO-E security token"));
        var status = Status();
        var saved = preferences.Get(SettingsPreferences.HasEuropeanSpotKey);
        status.Text = saved
            ? SettingsUi.Loc("Settings.Electricity.EntsoeSavedStatus",
                "A European spot token is saved.")
            : SettingsUi.Loc("Settings.Electricity.EntsoeNotSavedStatus",
                "No European spot token is saved.");
        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.SaveToken", "Save token…"),
            SettingsUi.Loc("Settings.Electricity.SaveTokenHelp",
                "Verify the token for the selected zone and store it in protected storage."));
        var erase = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.EraseToken", "Remove token"),
            SettingsUi.Loc("Settings.Electricity.EraseTokenHelp",
                "Remove the stored European spot connection."));
        Button[] actions = [save, erase];
        save.Click += async (_, _) =>
        {
            var chosenZone = SettingsUi.Selected<string>(zone) ?? string.Empty;
            if (chosenZone.Length == 0)
            {
                status.Text = SettingsUi.Loc("Settings.Electricity.EntsoeZoneRequired",
                    "Choose a price zone and enter a token.");
                return;
            }

            var token = key.Password;
            key.Password = string.Empty;
            await SendEuropeanSpotAsync(chosenZone, token, erase: false, status, actions);
        };
        erase.Click += async (_, _) =>
            await SendEuropeanSpotAsync(string.Empty, string.Empty, erase: true, status, actions);
        var buttons = new NowWrapPanel();
        buttons.Children.Add(save);
        buttons.Children.Add(erase);
        return SettingsUi.Stack(
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Electricity.EuropeanSpotNote",
                    "Used by the automatic price path outside Sweden. The token never enters a settings archive."),
                "HisLabelTextStyle", muted: true),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.EuropeanZone", "Day-ahead price zone"), zone),
            SettingsUi.Row(
                SettingsUi.Loc("Settings.Electricity.EntsoeToken", "ENTSO-E security token"), key),
            buttons,
            status);
    }

    private async Task SendEuropeanSpotAsync(
        string zone, string token, bool erase, TextBlock status, IReadOnlyList<Button> actions)
    {
        if (ProviderRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.Electricity.ProviderUnavailable",
                "This connection is not available in the Windows build.");
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var action in actions)
        {
            action.IsEnabled = false;
        }

        try
        {
            ProviderRequested.Invoke(this, new ProviderSetupArgs
            {
                Provider = "entsoe",
                Action = erase ? SettingsProviderAction.Disconnect : SettingsProviderAction.Connect,
                Login = zone,
                Secret = token,
                Completion = completion
            });
            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            if (result.Succeeded)
            {
                Saved?.Invoke();
            }
        }
        catch (Exception)
        {
            status.Text = SettingsUi.Loc("Settings.Electricity.ProviderConnectionFailed",
                "The energy provider could not verify the connection.");
        }
        finally
        {
            foreach (var action in actions)
            {
                action.IsEnabled = true;
            }
        }
    }

    private UIElement OverstayEditor()
    {
        var target = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayTarget", "Charger or location"), string.Empty);
        var scope = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Electricity.OverstayScope", "Applies to"),
            new[]
            {
                (SettingsUi.Loc("Settings.Electricity.OverstayCharger", "Charger"), "charger"),
                (SettingsUi.Loc("Settings.Electricity.OverstayLocation", "Saved location"), "location")
            },
            "charger");
        var grace = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayGrace", "Grace minutes"), "15");
        var amount = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayAmount", "Fee"), "0");
        var currency = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayCurrency", "Currency"),
            preferences.Get(PreferenceKeys.ElectricityCurrencySymbol));
        var unit = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Electricity.OverstayUnit", "Charged per"),
            new[]
            {
                (SettingsUi.Loc("Settings.Electricity.PerHour", "Hour"), "per_hour"),
                (SettingsUi.Loc("Settings.Electricity.PerMinute", "Minute"), "per_minute")
            },
            "per_hour");
        var error = SettingsUi.Error(
            SettingsUi.Loc("Settings.Electricity.OverstayError",
                "Enter a target, grace of 0 to 1,440 minutes and a fee of at least zero."));
        var add = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.AddRule", "Add fee rule"),
            SettingsUi.Loc("Settings.Electricity.AddRuleHelp", "Save this rule for the named charger or location."));
        add.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(target.Text)
                || !int.TryParse(grace.Text.Trim(), out var minutes) || minutes is < 0 or > 1_440
                || !SettingsUi.TryDecimal(amount.Text, out var fee) || fee < 0)
            {
                error.Visibility = Visibility.Visible;
                return;
            }

            error.Visibility = Visibility.Collapsed;
            var rules = ReadRules();
            var candidate = new OverstayRule
            {
                Id = Guid.NewGuid().ToString("N"),
                Scope = SettingsUi.Selected<string>(scope) ?? "charger",
                Target = target.Text.Trim(),
                GraceMinutes = minutes,
                Amount = fee,
                Unit = SettingsUi.Selected<string>(unit) ?? "per_hour",
                CurrencySymbol = string.IsNullOrWhiteSpace(currency.Text)
                    ? preferences.Get(PreferenceKeys.ElectricityCurrencySymbol)
                    : currency.Text.Trim()
            };
            // A second press on the same entry must not save the same rule twice.
            if (!rules.Any(existing => SameRule(existing, candidate)))
            {
                rules.Add(candidate);
                WriteRules(rules);
                RefreshRules();
            }

            target.Text = string.Empty;
        };
        return SettingsUi.Rows(
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayScope", "Applies to"), scope),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayTarget", "Charger or location"), target),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayGrace", "Grace minutes"), grace),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayAmount", "Fee"), amount),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayCurrency", "Currency"), currency),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayUnit", "Charged per"), unit),
            error,
            add);
    }

    internal static bool SameRule(
        object first, object second) => first is OverstayRule a && second is OverstayRule b
        && a.Scope == b.Scope
        && string.Equals(a.Target, b.Target, StringComparison.OrdinalIgnoreCase)
        && a.GraceMinutes == b.GraceMinutes
        && Math.Abs(a.Amount - b.Amount) < 1e-9
        && a.Unit == b.Unit
        && string.Equals(a.CurrencySymbol, b.CurrencySymbol, StringComparison.OrdinalIgnoreCase);

    private void RefreshRules()
    {
        overstayRules.Children.Clear();
        var rules = ReadRules();
        if (rules.Count == 0)
        {
            overstayRules.Children.Add(SettingsUi.Label(
                SettingsUi.Loc("Settings.Electricity.NoRules", "No idle fee rules saved."),
                "HisLabelTextStyle", muted: true));
            return;
        }

        foreach (var rule in rules)
        {
            var remove = SettingsUi.Button(
                SettingsUi.Loc("Settings.Electricity.RemoveRule", "Remove"),
                SettingsUi.Loc("Settings.Electricity.RemoveRuleHelp", "Delete this fee rule."));
            remove.Click += (_, _) =>
            {
                WriteRules(ReadRules().Where(item => item.Id != rule.Id).ToList());
                RefreshRules();
            };
            var summary = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Electricity.RuleSummary", "{0} · {1} min grace · {2} {3} per {4}"),
                rule.Target, rule.GraceMinutes, SettingsUi.Format(rule.Amount), rule.CurrencySymbol,
                (rule.Unit == "per_minute"
                    ? SettingsUi.Loc("Settings.Electricity.PerMinute", "Minute")
                    : SettingsUi.Loc("Settings.Electricity.PerHour", "Hour"))
                    .ToLower(System.Globalization.CultureInfo.CurrentCulture));
            AutomationProperties.SetName(remove, string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                SettingsUi.Loc("Settings.Electricity.RemoveRuleNamed", "Remove rule: {0}"), summary));
            overstayRules.Children.Add(SettingsUi.Row(summary, remove));
        }
    }

    private List<OverstayRule> ReadRules()
    {
        var raw = preferences.Get(SettingsPreferences.OverstayRules);
        if (string.IsNullOrWhiteSpace(raw) || raw == "[]")
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<OverstayRule>>(raw) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void WriteRules(IReadOnlyList<OverstayRule> rules) =>
        preferences.Set(SettingsPreferences.OverstayRules, JsonSerializer.Serialize(rules));

    private UIElement ProviderButtons(string provider, TextBlock status)
    {
        var tibber = provider == "tibber";
        var loginLabel = SettingsUi.Loc("Settings.Electricity.ProviderLogin", "Account email");
        var secretLabel = tibber
            ? SettingsUi.Loc("Settings.Electricity.TibberToken", "Tibber access token")
            : SettingsUi.Loc("Settings.Electricity.ProviderPassword", "Account password");
        var sourceLabel = tibber
            ? SettingsUi.Loc("Settings.Electricity.TibberHome", "Tibber home")
            : SettingsUi.Loc("Settings.Electricity.PerificMeter", "Perific meter");
        var login = SettingsUi.TextBox(loginLabel, string.Empty);
        var secret = SettingsUi.Password(secretLabel);
        var sources = new ComboBox
        {
            DisplayMemberPath = nameof(EnergySourceChoice.Name),
            SelectedValuePath = nameof(EnergySourceChoice.Id),
            MinWidth = 160
        };
        AutomationProperties.SetName(sources, sourceLabel);
        var connect = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.Connect", "Connect…"),
            SettingsUi.Loc("Settings.Electricity.ConnectHelp", "Ask the host to connect this supplier."));
        var providerActions = new List<Button>();
        connect.Click += (_, _) =>
        {
            var value = secret.Password;
            secret.Password = string.Empty;
            AsyncFaults.FireAndForget("send-provider", () => SendProviderAsync(provider, SettingsProviderAction.Connect, status, sources, providerActions,
                login: tibber ? null : login.Text, secret: value));
        };
        var refresh = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.Refresh", "Refresh status…"),
            SettingsUi.Loc("Settings.Electricity.RefreshHelp", "Ask the host for the current connection state."));
        refresh.Click += (_, _) => AsyncFaults.FireAndForget("send-provider", () => SendProviderAsync(
            provider, SettingsProviderAction.Refresh, status, sources, providerActions));
        var disconnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.Disconnect", "Disconnect…"),
            SettingsUi.Loc("Settings.Electricity.DisconnectHelp", "Ask the host to remove the connection."));
        disconnect.Click += (_, _) => AsyncFaults.FireAndForget("send-provider", async () =>
        {
            if (await SettingsUi.ConfirmAsync(disconnect.XamlRoot,
                    SettingsUi.Loc("Settings.Electricity.DisconnectTitle", "Disconnect this supplier?"),
                    SettingsUi.Loc("Settings.Electricity.DisconnectBody",
                        "The saved login is removed and its prices stop updating. You can connect again later."),
                    SettingsUi.Loc("Settings.Electricity.DisconnectAccept", "Disconnect")))
            {
                await SendProviderAsync(
                    provider, SettingsProviderAction.Disconnect, status, sources, providerActions);
            }
        });
        var useSource = SettingsUi.Button(SettingsUi.Loc("Settings.Electricity.UseSource", "Use selected source"), sourceLabel);
        useSource.Click += (_, _) => AsyncFaults.FireAndForget("send-provider", () => SendProviderAsync(
            provider, SettingsProviderAction.Select, status, sources, providerActions,
            sourceId: sources.SelectedValue as string));
        providerActions.AddRange((Button[])[connect, refresh, disconnect, useSource]);
        var buttons = new NowWrapPanel();
        buttons.Children.Add(connect);
        buttons.Children.Add(refresh);
        buttons.Children.Add(disconnect);
        buttons.Children.Add(useSource);
        var fields = new List<UIElement>();
        if (!tibber)
        {
            fields.Add(SettingsUi.Row(loginLabel, login));
        }

        fields.Add(SettingsUi.Row(secretLabel, secret));
        fields.Add(SettingsUi.Row(sourceLabel, sources));
        return SettingsUi.Stack([.. fields, buttons, status]);
    }

    private async Task SendProviderAsync(string provider, SettingsProviderAction action, TextBlock status,
        ComboBox sources, IReadOnlyList<Button> actions,
        string? login = null, string? secret = null, string? sourceId = null)
    {
        if (ProviderRequested is null)
        {
            status.Text = SettingsUi.Loc("Settings.Electricity.ProviderUnavailable",
                "This connection is not available in the Windows build.");
            return;
        }

        var completion = new TaskCompletionSource<SettingsActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var actionButton in actions)
        {
            actionButton.IsEnabled = false;
        }

        try
        {
            ProviderRequested.Invoke(this, new ProviderSetupArgs
            {
                Provider = provider,
                Action = action,
                Login = login,
                Secret = secret,
                SourceId = sourceId,
                Completion = completion
            });
            var result = await SettingsUi.AwaitResult(
                completion, message => status.Text = message);
            status.Text = result.Message;
            if (result.Sources is { } choices)
            {
                sources.ItemsSource = choices;
                sources.SelectedValue = result.SelectedSource;
            }
        }
        catch (Exception)
        {
            status.Text = SettingsUi.Loc("Settings.Electricity.ProviderConnectionFailed",
                "The energy provider could not verify the connection.");
        }
        finally
        {
            foreach (var actionButton in actions)
            {
                actionButton.IsEnabled = true;
            }
        }
    }

    private UIElement GridTariffRows()
    {
        var stored = SettingsPreferences.ReadGridTariff(preferences);
        var regionValues = new[] { "sweden", "norway", "denmark", "germany", "netherlands" };
        var region = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Electricity.GridRegion", "Grid market"),
            new[]
            {
                (SettingsUi.Loc("Settings.Electricity.GridSweden", "Sweden"), "sweden"),
                (SettingsUi.Loc("Settings.Electricity.GridNorway", "Norway"), "norway"),
                (SettingsUi.Loc("Settings.Electricity.GridDenmark", "Denmark"), "denmark"),
                (SettingsUi.Loc("Settings.Electricity.GridGermany", "Germany"), "germany"),
                (SettingsUi.Loc("Settings.Electricity.GridNetherlands", "Netherlands"), "netherlands")
            },
            regionValues[Math.Max(0, Array.IndexOf(
                Enum.GetValues<GridTariffRegion>(), stored.Region))]);
        var kind = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Electricity.Tariff", "Grid tariff"),
            new[]
            {
                (SettingsUi.Loc("Settings.Electricity.TariffNone", "No grid fee"), "none"),
                (SettingsUi.Loc("Settings.Electricity.TariffFlat", "One flat rate"), "flat"),
                ("Vattenfall E4", "vattenfallSingle"),
                ("Vattenfall T4", "vattenfallTime"),
                ("Elvia", "elvia"),
                ("Ellevio (effektavgift)", "ellevio"),
                ("Radius Elnet", "radius"),
                ("German Netzentgelte", "germanStandard"),
                ("Liander", "liander"),
                (SettingsUi.Loc("Settings.Electricity.TariffCustom", "Custom time-of-day"), "custom")
            },
            stored.Kind switch
            {
                GridTariffKind.VattenfallSingle => "vattenfallSingle",
                GridTariffKind.VattenfallTime => "vattenfallTime",
                GridTariffKind.ElviaNorway => "elvia",
                GridTariffKind.EllevioSweden => "ellevio",
                GridTariffKind.RadiusDenmark => "radius",
                GridTariffKind.GermanStandard => "germanStandard",
                GridTariffKind.LianderNetherlands => "liander",
                GridTariffKind.Custom => "custom",
                GridTariffKind.Flat => "flat",
                _ => "none"
            });
        var fuse = SettingsUi.Choice(
            SettingsUi.Loc("Settings.Electricity.Fuse", "Main fuse (A)"),
            GridTariff.VattenfallFuseSizes.Select(size => ($"{size} A", size)).ToList(),
            stored.FuseAmps ?? 25);
        var peak = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.PeakRate", "High-load rate (öre/kWh)"),
            SettingsUi.Format(stored.PeakOrePerKwh));
        var offPeak = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OffPeakRate", "Low-load rate (öre/kWh)"),
            SettingsUi.Format(stored.OffPeakOrePerKwh));
        var start = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.HighLoadStart", "High load starts (hour)"),
            stored.PeakStartHour.ToString(System.Globalization.CultureInfo.CurrentCulture));
        var end = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.HighLoadEnd", "High load ends (hour)"),
            stored.PeakEndHour.ToString(System.Globalization.CultureInfo.CurrentCulture));
        var fixedFee = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.FixedFee", "Fixed fee per year"),
            SettingsUi.Format(stored.FixedKrPerYear ?? 0));
        var capacityRate = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.CapacityRate", "Capacity fee per kW"),
            SettingsUi.Format(stored.CapacityPeak?.RatePerKw ?? 0));
        var capacityPeaks = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.CapacityPeaks", "Peak days averaged"),
            (stored.CapacityPeak?.TopPeaksCount ?? 3)
                .ToString(System.Globalization.CultureInfo.CurrentCulture));
        var capacityNightFactor = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.CapacityNightFactor", "Night weighting"),
            SettingsUi.Format(stored.CapacityPeak?.NightDiscountFactor ?? 0.5));
        var capacityNightStart = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.CapacityNightStart", "Night weighting starts"),
            (stored.CapacityPeak?.NightStartHour ?? 22)
                .ToString(System.Globalization.CultureInfo.CurrentCulture));
        var capacityNightEnd = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.CapacityNightEnd", "Night weighting ends"),
            (stored.CapacityPeak?.NightEndHour ?? 6)
                .ToString(System.Globalization.CultureInfo.CurrentCulture));
        var error = SettingsUi.Error(
            SettingsUi.Loc("Settings.Electricity.GridTariffError",
                "Rates must be from 0 to 1,000 öre/kWh, hours from 0 to 23 and the fixed fee at least zero."));
        var capacityError = SettingsUi.Error(
            SettingsUi.Loc("Settings.Electricity.CapacityError",
                "The capacity fee needs a rate from 0 to 10,000, 1 to 31 peak days, a weighting from 0 to 1 and hours from 0 to 23."));
        var live = SettingsUi.Label(
            SettingsUi.Loc("Settings.Electricity.LiveFee", "Live grid fee: not saved yet"),
            "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(live, AutomationLiveSetting.Polite);
        var capacityLive = SettingsUi.Label(
            SettingsUi.Loc("Settings.Electricity.CapacityFeeNone", "No capacity fee is added."),
            "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(capacityLive, AutomationLiveSetting.Polite);

        bool TryRate(TextBox field, out double value) =>
            SettingsUi.TryDecimal(field.Text, out value) && value is >= 0 and <= 1_000;

        bool TryHour(TextBox field, out int value) =>
            int.TryParse(field.Text.Trim(), out value) && value is >= 0 and <= 23;

        CapacityPeakTariff? CapacityFromFields()
        {
            if (!SettingsUi.TryDecimal(capacityRate.Text, out var rate) || rate is < 0 or > 10_000)
            {
                return null;
            }

            var candidate = new CapacityPeakTariff
            {
                RatePerKw = rate,
                TopPeaksCount = int.TryParse(capacityPeaks.Text.Trim(), out var days) && days is >= 1 and <= 31
                    ? days : 3,
                NightDiscountFactor = SettingsUi.TryDecimal(capacityNightFactor.Text, out var factor)
                    && factor is >= 0 and <= 1 ? factor : 0.5,
                NightStartHour = TryHour(capacityNightStart, out var nightFrom) ? nightFrom : 22,
                NightEndHour = TryHour(capacityNightEnd, out var nightTo) ? nightTo : 6
            };
            return candidate.IsUsable ? candidate : null;
        }

        void WriteCapacityFields(CapacityPeakTariff? capacity)
        {
            capacityRate.Text = SettingsUi.Format(capacity?.RatePerKw ?? 0);
            capacityPeaks.Text = (capacity?.TopPeaksCount ?? 3)
                .ToString(System.Globalization.CultureInfo.CurrentCulture);
            capacityNightFactor.Text = SettingsUi.Format(capacity?.NightDiscountFactor ?? 0.5);
            capacityNightStart.Text = (capacity?.NightStartHour ?? 22)
                .ToString(System.Globalization.CultureInfo.CurrentCulture);
            capacityNightEnd.Text = (capacity?.NightEndHour ?? 6)
                .ToString(System.Globalization.CultureInfo.CurrentCulture);
        }

        GridTariff ApplyCapacity(GridTariff tariff) =>
            CapacityFromFields() is { } capacity ? tariff with { CapacityPeak = capacity } : tariff;

        GridTariff Preview()
        {
            var regionValue = SettingsUi.Selected<string>(region) switch
            {
                "norway" => GridTariffRegion.Norway,
                "denmark" => GridTariffRegion.Denmark,
                "germany" => GridTariffRegion.Germany,
                "netherlands" => GridTariffRegion.Netherlands,
                _ => GridTariffRegion.Sweden
            };
            var kindValue = SettingsUi.Selected<string>(kind) ?? "none";
            return kindValue switch
            {
                "flat" => GridTariff.Flat(TryRate(peak, out var flat) ? flat : 0) with { Region = regionValue },
                "vattenfallSingle" => GridTariff.Vattenfall(GridTariffKind.VattenfallSingle,
                    SettingsUi.Selected<int>(fuse)),
                "vattenfallTime" => GridTariff.Vattenfall(GridTariffKind.VattenfallTime,
                    SettingsUi.Selected<int>(fuse)),
                "elvia" => GridTariff.Elvia(),
                "ellevio" => ApplyCapacity(GridTariff.Ellevio(SettingsUi.Selected<int>(fuse))),
                "radius" => GridTariff.RadiusDenmark(),
                "germanStandard" => GridTariff.GermanStandard(),
                "liander" => GridTariff.LianderNetherlands(),
                "custom" => new GridTariff
                {
                    Region = regionValue,
                    Kind = GridTariffKind.Custom,
                    PeakOrePerKwh = TryRate(peak, out var high) ? high : 0,
                    OffPeakOrePerKwh = TryRate(offPeak, out var low) ? low : 0,
                    PeakMonths = GridTariff.AllMonths,
                    PeakStartHour = TryHour(start, out var from) ? from : 6,
                    PeakEndHour = TryHour(end, out var to) ? to : 22,
                    PeakWeekdaysOnly = true,
                    FuseAmps = SettingsUi.Selected<int>(fuse),
                    FixedKrPerYear = SettingsUi.TryDecimal(fixedFee.Text, out var yearly) && yearly >= 0
                        ? yearly : 0,
                    CapacityPeak = CapacityFromFields()
                },
                _ => GridTariff.None
            };
        }

        void RefreshFee()
        {
            var tariff = Preview();
            if (!tariff.HasFee)
            {
                live.Text = SettingsUi.Loc("Settings.Electricity.NoGridFee", "No grid fee is added to the price.");
            }
            else
            {
                var fee = tariff.FeePerKwhAt(DateTimeOffset.Now);
                var band = tariff.IsPeakAt(DateTimeOffset.Now)
                    ? SettingsUi.Loc("Settings.Electricity.HighLoad", "high load")
                    : SettingsUi.Loc("Settings.Electricity.LowLoad", "low load");
                live.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    SettingsUi.Loc("Settings.Electricity.LiveFeeValue", "Current grid fee: {0} {1}/kWh ({2})"),
                    SettingsUi.Format(fee), tariff.Currency, band);
            }

            if (tariff.CapacityPeak is { IsUsable: true } capacity)
            {
                capacityLive.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    SettingsUi.Loc("Settings.Electricity.CapacityFeeValue",
                        "Capacity fee: {0} {1}/kW · average of the {2} highest days"),
                    SettingsUi.Format(capacity.RatePerKw), tariff.Currency, capacity.TopPeaksCount);
            }
            else
            {
                capacityLive.Text = SettingsUi.Loc(
                    "Settings.Electricity.CapacityFeeNone", "No capacity fee is added.");
            }
        }

        // Ellevio publishes a capacity peak and a custom tariff carries the reader's own. The
        // other presets have no capacity fee, so their fields are cleared and locked.
        var lastKind = SettingsUi.Selected<string>(kind) ?? "none";
        CapacityPeakTariff? customCapacity = lastKind == "custom" ? stored.CapacityPeak : null;
        CapacityPeakTariff? ellevioCapacity =
            lastKind == "ellevio" ? stored.CapacityPeak : null;
        TextBox[] capacityFields =
            [capacityRate, capacityPeaks, capacityNightFactor, capacityNightStart, capacityNightEnd];
        void SyncCapacity()
        {
            var next = SettingsUi.Selected<string>(kind) ?? "none";
            if (lastKind == "custom" && next != "custom")
            {
                customCapacity = CapacityFromFields() ?? customCapacity;
            }

            switch (next)
            {
                case "custom":
                    WriteCapacityFields(customCapacity);
                    break;
                case "ellevio":
                    WriteCapacityFields(ellevioCapacity
                        ?? GridTariff.Ellevio(SettingsUi.Selected<int>(fuse)).CapacityPeak);
                    break;
                default:
                    WriteCapacityFields(null);
                    break;
            }

            var editable = next is "custom" or "ellevio";
            foreach (var field in capacityFields)
            {
                field.IsEnabled = editable;
            }

            lastKind = next;
            RefreshFee();
        }

        kind.SelectionChanged += (_, _) => SyncCapacity();
        region.SelectionChanged += (_, _) => RefreshFee();
        foreach (var field in new[]
                 {
                     peak, offPeak, start, end, fixedFee,
                     capacityRate, capacityPeaks, capacityNightFactor, capacityNightStart, capacityNightEnd
                 })
        {
            field.TextChanged += (_, _) => RefreshFee();
        }

        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.SaveTariff", "Save grid tariff"),
            SettingsUi.Loc("Settings.Electricity.SaveTariffHelp",
                "Store the grid tariff used by price and cost figures."));
        save.Click += (_, _) =>
        {
            var high = 0d;
            var low = 0d;
            var from = 6;
            var to = 22;
            var yearly = 0d;
            var capacityRateValue = 0d;
            var capacityDays = 3;
            var capacityFactor = 0.5d;
            var capacityFrom = 22;
            var capacityTo = 6;
            var valid = TryRate(peak, out high) && TryRate(offPeak, out low)
                && TryHour(start, out from) && TryHour(end, out to)
                && SettingsUi.TryDecimal(fixedFee.Text, out yearly) && yearly >= 0;
            var capacityValid = SettingsUi.TryDecimal(capacityRate.Text, out capacityRateValue)
                && capacityRateValue is >= 0 and <= 10_000
                && int.TryParse(capacityPeaks.Text.Trim(), out capacityDays)
                && capacityDays is >= 1 and <= 31
                && SettingsUi.TryDecimal(capacityNightFactor.Text, out capacityFactor)
                && capacityFactor is >= 0 and <= 1
                && TryHour(capacityNightStart, out capacityFrom)
                && TryHour(capacityNightEnd, out capacityTo);
            if (!valid || !capacityValid)
            {
                error.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
                capacityError.Visibility = capacityValid ? Visibility.Collapsed : Visibility.Visible;
                return;
            }

            error.Visibility = Visibility.Collapsed;
            capacityError.Visibility = Visibility.Collapsed;
            var savedKind = SettingsUi.Selected<string>(kind) ?? "none";
            preferences.Set(SettingsPreferences.GridRegion, SettingsUi.Selected<string>(region) ?? "sweden");
            preferences.Set(SettingsPreferences.GridKind, savedKind);
            preferences.Set(SettingsPreferences.GridPeakRate, high);
            preferences.Set(SettingsPreferences.GridOffPeakRate, low);
            preferences.Set(SettingsPreferences.GridHighLoadStart, from);
            preferences.Set(SettingsPreferences.GridHighLoadEnd, to);
            preferences.Set(SettingsPreferences.GridFuse, SettingsUi.Selected<int>(fuse));
            preferences.Set(SettingsPreferences.GridFixedFee, yearly);
            preferences.Set(SettingsPreferences.GridCapacityRate, capacityRateValue);
            preferences.Set(SettingsPreferences.GridCapacityPeaks, capacityDays);
            preferences.Set(SettingsPreferences.GridCapacityNightFactor, capacityFactor);
            preferences.Set(SettingsPreferences.GridCapacityNightStart, capacityFrom);
            preferences.Set(SettingsPreferences.GridCapacityNightEnd, capacityTo);
            if (savedKind == "custom")
            {
                customCapacity = CapacityFromFields();
            }
            else if (savedKind == "ellevio")
            {
                ellevioCapacity = CapacityFromFields();
            }

            Saved?.Invoke();
            RefreshFee();
        };

        SyncCapacity();
        return SettingsUi.Rows(
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.GridRegion", "Grid market"), region),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.Tariff", "Grid tariff"), kind),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.Fuse", "Main fuse (A)"), fuse),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.PeakRate", "High-load rate (öre/kWh)"), peak),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OffPeakRate", "Low-load rate (öre/kWh)"), offPeak),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.HighLoadStart", "High load starts (hour)"), start),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.HighLoadEnd", "High load ends (hour)"), end),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.FixedFee", "Fixed fee per year"), fixedFee),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.CapacityRate", "Capacity fee per kW"),
                capacityRate, SettingsUi.Loc("Settings.Electricity.CapacityRateNote",
                    "Monthly fee per kW of the averaged peak, in the market's currency.")),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.CapacityPeaks", "Peak days averaged"),
                capacityPeaks, SettingsUi.Loc("Settings.Electricity.CapacityPeaksNote",
                    "The highest distinct-day hourly peaks averaged for the month.")),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.CapacityNightFactor", "Night weighting"),
                capacityNightFactor, SettingsUi.Loc("Settings.Electricity.CapacityNightFactorNote",
                    "0.5 counts night demand at half; 1 turns the discount off.")),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.CapacityNightStart",
                "Night weighting starts"), capacityNightStart),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.CapacityNightEnd",
                "Night weighting ends"), capacityNightEnd),
            error,
            capacityError,
            save,
            live,
            capacityLive);
    }

    private sealed class OverstayRule
    {
        public string Id { get; set; } = string.Empty;
        public string Scope { get; set; } = "charger";
        public string Target { get; set; } = string.Empty;
        public int GraceMinutes { get; set; }
        public double Amount { get; set; }
        public string Unit { get; set; } = "per_hour";
        public string CurrencySymbol { get; set; } = string.Empty;
    }
}
