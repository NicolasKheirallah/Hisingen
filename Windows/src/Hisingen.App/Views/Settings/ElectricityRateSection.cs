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
    private readonly TextBlock carbonStatus;
    private readonly PasswordBox carbonKey;
    private readonly TextBlock tibberStatus;
    private readonly TextBlock meterStatus;
    private readonly StackPanel overstayRules;

    public ElectricityRateSection(PreferencesStore preferences)
    {
        this.preferences = preferences;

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
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.ChargerPower", "Assumed charger power (kW)"),
                SettingsPreferences.ChargerPower, 1, 250),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.SolarSize", "Solar array size (kWp)"),
                SettingsPreferences.SolarKwp, 0, 100),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.SolarTilt", "Panel tilt (degrees)"),
                SettingsPreferences.SolarTilt, 0, 90),
            NumberRow(
                SettingsUi.Loc("Settings.Electricity.SolarAzimuth", "Panel azimuth (degrees)"),
                SettingsPreferences.SolarAzimuth, -180, 180));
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
                && value >= min && value <= max)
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
            if (int.TryParse(field.Field.Text.Trim(), out var value) && value >= min && value <= max)
            {
                preferences.Set(descriptor, value);
                Saved?.Invoke();
            }
        }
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
        save.Click += (_, _) => _ = SendCarbonKeyAsync(erase: false, actions);
        erase.Click += (_, _) => _ = SendCarbonKeyAsync(erase: true, actions);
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

    private UIElement OverstayEditor()
    {
        var target = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayTarget", "Charger or location"), string.Empty);
        var grace = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayGrace", "Grace minutes"), "15");
        var amount = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.OverstayAmount", "Fee"), "0");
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
            rules.Add(new OverstayRule
            {
                Id = Guid.NewGuid().ToString("N"),
                Scope = "charger",
                Target = target.Text.Trim(),
                GraceMinutes = minutes,
                Amount = fee,
                Unit = SettingsUi.Selected<string>(unit) ?? "per_hour",
                CurrencySymbol = preferences.Get(PreferenceKeys.ElectricityCurrencySymbol)
            });
            WriteRules(rules);
            RefreshRules();
        };
        return SettingsUi.Rows(
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayTarget", "Charger or location"), target),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayGrace", "Grace minutes"), grace),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayAmount", "Fee"), amount),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.OverstayUnit", "Charged per"), unit),
            error,
            add);
    }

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
            overstayRules.Children.Add(SettingsUi.Row(
                $"{rule.Target} · {rule.GraceMinutes} min · {SettingsUi.Format(rule.Amount)} {rule.CurrencySymbol}/{rule.Unit}",
                remove));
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
            _ = SendProviderAsync(provider, SettingsProviderAction.Connect, status, sources, providerActions,
                login: tibber ? null : login.Text, secret: value);
        };
        var refresh = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.Refresh", "Refresh status…"),
            SettingsUi.Loc("Settings.Electricity.RefreshHelp", "Ask the host for the current connection state."));
        refresh.Click += (_, _) => _ = SendProviderAsync(
            provider, SettingsProviderAction.Refresh, status, sources, providerActions);
        var disconnect = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.Disconnect", "Disconnect…"),
            SettingsUi.Loc("Settings.Electricity.DisconnectHelp", "Ask the host to remove the connection."));
        disconnect.Click += (_, _) => _ = SendProviderAsync(
            provider, SettingsProviderAction.Disconnect, status, sources, providerActions);
        var useSource = SettingsUi.Button(SettingsUi.Loc("Settings.Electricity.UseSource", "Use selected source"), sourceLabel);
        useSource.Click += (_, _) => _ = SendProviderAsync(
            provider, SettingsProviderAction.Select, status, sources, providerActions,
            sourceId: sources.SelectedValue as string);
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
        var region = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.GridRegion", "Grid region"),
            preferences.Get(StringKey("grid_tariff_region")));
        var tariff = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.Tariff", "Tariff"),
            preferences.Get(StringKey("grid_tariff_name")));
        var fuse = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.Fuse", "Main fuse (A)"),
            preferences.Get(StringKey("grid_tariff_fuse")));
        var fee = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.FixedFee", "Fixed fee"),
            preferences.Get(StringKey("grid_tariff_fixed_fee")));
        var hours = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Electricity.HighLoadHours", "High-load hours"),
            preferences.Get(StringKey("grid_tariff_high_load_hours")));
        var error = SettingsUi.Error(
            SettingsUi.Loc("Settings.Electricity.GridTariffError",
                "Fuse must be a whole number from 1 to 1,000. Other fields are optional text."));
        var save = SettingsUi.Button(
            SettingsUi.Loc("Settings.Electricity.SaveTariff", "Save tariff"),
            SettingsUi.Loc("Settings.Electricity.SaveTariffHelp", "Store the grid tariff details."));
        save.Click += (_, _) =>
        {
            if (!int.TryParse(fuse.Text.Trim(), out var amps) || amps is < 1 or > 1_000)
            {
                error.Visibility = Visibility.Visible;
                return;
            }

            error.Visibility = Visibility.Collapsed;
            preferences.Set(StringKey("grid_tariff_region"), region.Text.Trim());
            preferences.Set(StringKey("grid_tariff_name"), tariff.Text.Trim());
            preferences.Set(StringKey("grid_tariff_fuse"), amps.ToString(System.Globalization.CultureInfo.InvariantCulture));
            preferences.Set(StringKey("grid_tariff_fixed_fee"), fee.Text.Trim());
            preferences.Set(StringKey("grid_tariff_high_load_hours"), hours.Text.Trim());
        };
        return SettingsUi.Rows(
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.GridRegion", "Grid region"), region),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.Tariff", "Tariff"), tariff),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.Fuse", "Main fuse (A)"), fuse),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.FixedFee", "Fixed fee"), fee),
            SettingsUi.Row(SettingsUi.Loc("Settings.Electricity.HighLoadHours", "High-load hours"), hours),
            error,
            save,
            SettingsUi.Label(
                SettingsUi.Loc("Settings.Electricity.LiveFee", "Live grid fee: not read by this build."),
                "HisLabelTextStyle", muted: true));
    }

    private static PreferenceDescriptor<string> StringKey(string key) =>
        new(key, string.Empty, value => value ?? string.Empty, transferable: true);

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
