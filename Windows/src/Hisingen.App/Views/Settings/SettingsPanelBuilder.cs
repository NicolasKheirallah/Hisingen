using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Builds the controls for the Settings destinations that Windows can back with preferences.
/// Service actions use the host callbacks, and preference controls use the existing store.
/// </summary>
public sealed class SettingsPanelBuilder
{
    private readonly PreferencesStore preferences;
    private readonly LaunchAtLoginController? launchAtLogin;
    private readonly Func<nint> windowHandle;
    private readonly SettingsServiceContext context;
    private readonly List<IDisposable> activeSections = [];
    private ElectricityRateSection? electricity;
    private NotificationSection? notifications;

    public SettingsPanelBuilder(
        PreferencesStore preferences,
        Func<nint> windowHandle,
        LaunchAtLoginController? launchAtLogin = null,
        SettingsServiceContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(windowHandle);
        this.preferences = preferences;
        this.windowHandle = windowHandle;
        this.launchAtLogin = launchAtLogin;
        this.context = context ?? new SettingsServiceContext();
    }

    /// <summary>Host-owned services reached from sections that cannot open a transport themselves.</summary>
    public SettingsServiceContext Context => context;

    public event EventHandler<HomeAssistantRequestArgs>? HomeAssistantRequested;
    public event EventHandler<HomeAssistantPairArgs>? HomeAssistantPairRequested;
    public event EventHandler<GridCarbonKeyArgs>? GridKeyRequested;
    public event EventHandler<ProviderSetupArgs>? ProviderRequested;
    public event EventHandler<AutomationRunArgs>? AutomationRunRequested;
    public event EventHandler<NotificationTestArgs>? NotificationTestRequested;
    public event EventHandler<FleetVehicle>? VehicleSwitchRequested;
    public event EventHandler<FleetVehicle>? VehicleReconnectRequested;
    public event EventHandler<DataWipeArgs>? DataWipeRequested;
    public event EventHandler<HistoryExportArgs>? HistoryExportRequested;
    public event EventHandler<BackupActionArgs>? BackupActionRequested;

    /// <summary>Raised after an appearance choice is stored.</summary>
    public event Action? Saved;

    /// <summary>Raised when the floating-panel preference changes so the host applies it live.</summary>
    public event Action? FloatingAutoShowChanged;

    /// <summary>The file log offered for export; null hides the export row.</summary>
    public FileLog? Diagnostics { get; set; }

    /// <summary>Host-supplied provider status and refresh facts for the Diagnostics destination.</summary>
    public DiagnosticsSnapshot? DiagnosticsSnapshot { get; set; }

    /// <summary>
    /// Host callback that applies the saved shortcuts and reports each registration. Without it
    /// the editable rows stay saved-only and say so instead of claiming a live hotkey.
    /// </summary>
    public Func<IReadOnlyList<HotkeyApplyResult>>? ApplyHotkeys { get; set; }

    /// <summary>Unsubscribes built sections from host events before the page clears their panels.</summary>
    public void DisposeActiveSections()
    {
        foreach (var section in activeSections)
        {
            section.Dispose();
        }

        activeSections.Clear();
        electricity = null;
        notifications = null;
    }

    public UIElement? Build(string? stableId)
    {
        return stableId switch
        {
            "appearance" => Appearance(),
            "vehicleAppearance" => VehiclePicture(),
            "general" => General(),
            "electricity" or "plannerSettings" or "electricitySupplier" or "gridTariff"
                or "houseMeter" => (electricity ??= BuildElectricity()).Sections[stableId],
            "notifications" => (notifications ??= BuildNotifications()).Content,
            "plannerAlerts" => (notifications ??= BuildNotifications()).PlannerContent,
            SettingsCatalog.PanelId => PanelSection(),
            "privacy" => Privacy(),
            "localData" => LocalDataPanel(),
            "garage" => GaragePanel(),
            "remoteAuthorization" => RemoteAuthorizationPanel(),
            "vehicleReferences" => ReferencesPanel(),
            "homeCharging" => HomeChargingPanel(),
            "diagnostics" => new DiagnosticsSection(
                DiagnosticsSnapshot, Diagnostics, windowHandle,
                () => context.ApiLogEntries,
                () =>
                {
                    if (context.ClearApiLog is { } clear)
                    {
                        clear();
                    }
                    else
                    {
                        // No host clear handler yet: clear the in-process redacted ring and the
                        // panel's copy so the action still removes what the reader sees.
                        ApiRequestLog.Current?.Clear();
                        context.ApiLogEntries = [];
                    }
                }).Content,
            "automation" => AutomationPanel(),
            "tabLayout" => TabLayout(),
            SettingsCatalog.NowControlsId => NowControls(),
            SettingsCatalog.VehicleCapabilitiesId => CapabilityMatrix(),
            "menuBar" => Tray(),
            SettingsCatalog.ChargingLayoutId => ChargingOrder(),
            _ => null
        };
    }

    private UIElement Appearance()
    {
        return Rows(
            Row(Loc("Settings.Appearance.Mode", "Appearance mode"),
                UnderlinedChoice<string>(
                    Loc("Settings.Appearance.Mode", "Appearance mode"),
                    new[]
                    {
                        (Loc("Settings.Choice.SystemDefault", "System default"), "system"),
                        (Loc("Settings.Choice.Light", "Light"), "light"),
                        (Loc("Settings.Choice.Dark", "Dark"), "dark")
                    },
                    SettingsBindings.NormalizeAppearanceMode(preferences.Get(PreferenceKeys.AppearanceMode)),
                    value =>
                    {
                        preferences.Set(PreferenceKeys.AppearanceMode, value);
                        Saved?.Invoke();
                    })),
            // The custom-theme editor owns the one palette picker; shipped and saved palettes
            // share that list. A second shipped-only picker here made two controls for one value.
            CustomThemes());
    }

    /// <summary>Only Polestar has a studio image service with angles; a Volvo's picture comes
    /// with the car and is shown on the Car page.</summary>
    internal static (string Key, string Fallback) VehicleImageNoteSource(string? provider) =>
        string.Equals(provider, ProviderRegistry.VolvoProviderName, StringComparison.OrdinalIgnoreCase)
            ? ("Settings.VehicleImage.NoteVolvo",
                "The Car page shows the picture Volvo supplies. The angle choice applies to Polestar cars.")
            : ("Settings.VehicleImage.Note",
                "Polestar studio images. The outline shows until an image is downloaded.");

    private static string VehicleImageNote(string? provider)
    {
        var (key, fallback) = VehicleImageNoteSource(provider);
        return Loc(key, fallback);
    }

    /// <summary>Which studio render Now and Car ask the image service for. A model that lacks the
    /// chosen angle gets the service's nearest one.</summary>
    private UIElement VehiclePicture()
    {
        var label = Loc("Settings.VehicleImage.Angle", "Vehicle image");
        return Rows(
            Row(label,
                Choice<int>(
                    label,
                    new[]
                    {
                        (Loc("Settings.VehicleImage.FrontThreeQuarter", "Front Three-Quarter"), 1),
                        (Loc("Settings.VehicleImage.FrontDirect", "Front Direct"), 2),
                        (Loc("Settings.VehicleImage.SideProfile", "Side Profile"), 0),
                        (Loc("Settings.VehicleImage.RearThreeQuarter", "Rear Three-Quarter"), 3),
                        (Loc("Settings.VehicleImage.RearProfile", "Rear Profile"), 4),
                        (Loc("Settings.VehicleImage.Overhead", "Overhead (Top-Down)"), 5)
                    }.ToList(),
                    preferences.Get(PreferenceKeys.CarRenderAngle),
                    angle =>
                    {
                        preferences.Set(PreferenceKeys.CarRenderAngle, angle);
                        Saved?.Invoke();
                    }),
                VehicleImageNote(context.SelectedScope?.Invoke()?.Provider)),
            Row(Loc("Settings.VehicleImage.LabelFormat", "Vehicle name"),
                Choice(
                    Loc("Settings.VehicleImage.LabelFormat", "Vehicle name"),
                    new[]
                    {
                        (Loc("Settings.VehicleImage.LabelModelYear", "Model and year"), "model-and-year"),
                        (Loc("Settings.VehicleImage.LabelModelOnly", "Model only"), "model-only"),
                        (Loc("Settings.VehicleImage.LabelRegistration", "Registration"), "registration"),
                        (Loc("Settings.VehicleImage.LabelNickname", "Nickname"), "nickname"),
                        (Loc("Settings.VehicleImage.LabelNicknameRegistration", "Nickname and registration"), "nickname-and-registration"),
                        (Loc("Settings.VehicleImage.LabelRegistrationModel", "Registration and model"), "registration-and-model")
                    },
                    preferences.Get(SettingsPreferences.VehicleLabelFormat),
                    value =>
                    {
                        preferences.Set(SettingsPreferences.VehicleLabelFormat, value);
                        Saved?.Invoke();
                    })),
            Row(Loc("Settings.VehicleImage.ModelBadge", "Model badge"),
                Choice(
                    Loc("Settings.VehicleImage.ModelBadge", "Model badge"),
                    new[]
                    {
                        (Loc("Settings.VehicleImage.BadgeInline", "Inline with greeting"), "inline-header"),
                        (Loc("Settings.VehicleImage.BadgeTopRight", "Over the image, top right"), "top-right-overlay"),
                        (Loc("Settings.VehicleImage.BadgeTopLeft", "Over the image, top left"), "top-left-overlay"),
                        (Loc("Settings.VehicleImage.BadgeSubheadline", "Below the greeting"), "subheadline"),
                        (Loc("Settings.VehicleImage.BadgeHidden", "Hidden"), "hidden")
                    },
                    preferences.Get(SettingsPreferences.VehicleModelBadgePosition),
                    value =>
                    {
                        preferences.Set(SettingsPreferences.VehicleModelBadgePosition, value);
                        Saved?.Invoke();
                    })),
            Row(Loc("Settings.VehicleImage.PlateBadge", "Registration badge"),
                Choice(
                    Loc("Settings.VehicleImage.PlateBadge", "Registration badge"),
                    new[]
                    {
                        (Loc("Settings.VehicleImage.PlateBelow", "Below the greeting"), "below-greeting"),
                        (Loc("Settings.VehicleImage.PlatePill", "License plate style"), "plate-pill"),
                        (Loc("Settings.VehicleImage.BadgeInline", "Inline with greeting"), "inline-header"),
                        (Loc("Settings.VehicleImage.BadgeTopRight", "Over the image, top right"), "top-right-overlay"),
                        (Loc("Settings.VehicleImage.BadgeTopLeft", "Over the image, top left"), "top-left-overlay"),
                        (Loc("Settings.VehicleImage.BadgeHidden", "Hidden"), "hidden")
                    },
                    preferences.Get(SettingsPreferences.RegistrationBadgePosition),
                    value =>
                    {
                        preferences.Set(SettingsPreferences.RegistrationBadgePosition, value);
                        Saved?.Invoke();
                    })),
            Row(Loc("Settings.VehicleImage.ReadingsPosition", "Readings position"),
                Choice(
                    Loc("Settings.VehicleImage.ReadingsPosition", "Readings position"),
                    new[]
                    {
                        (Loc("Settings.VehicleImage.PositionBelow", "Below"), "below"),
                        (Loc("Settings.VehicleImage.PositionLeft", "Left"), "left"),
                        (Loc("Settings.VehicleImage.PositionRight", "Right"), "right"),
                        (Loc("Settings.VehicleImage.PositionAbove", "Above"), "above")
                    },
                    preferences.Get(SettingsPreferences.NowReadingsPosition),
                    value =>
                    {
                        preferences.Set(SettingsPreferences.NowReadingsPosition, value);
                        Saved?.Invoke();
                    })),
            Row(Loc("Settings.VehicleImage.FirstReading", "First reading"),
                Choice(
                    Loc("Settings.VehicleImage.FirstReading", "First reading"),
                    new[]
                    {
                        (Loc("Settings.VehicleImage.FirstBattery", "Battery"), "battery"),
                        (Loc("Settings.VehicleImage.FirstRange", "Estimated range"), "range")
                    },
                    preferences.Get(SettingsPreferences.NowFirstReading),
                    value =>
                    {
                        preferences.Set(SettingsPreferences.NowFirstReading, value);
                        Saved?.Invoke();
                    })),
            new Controls.CarGallery());
    }

    /// <summary>Reader-made palettes live in the same selection list through the theme store.</summary>
    private UIElement CustomThemes()
    {
        var section = new CustomThemeSection(preferences);
        section.Saved += () => Saved?.Invoke();
        return section.Content;
    }

    private UIElement General()
    {
        var languageNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["system"] = Loc("Settings.Choice.SystemDefault", "System default"),
            ["en-US"] = "English",
            ["sv"] = "Svenska",
            ["da"] = "Dansk",
            ["de"] = "Deutsch",
            ["es"] = "Español",
            ["fi"] = "Suomi",
            ["fr"] = "Français",
            ["it"] = "Italiano",
            ["ko"] = "한국어",
            ["nb"] = "Norsk bokmål",
            ["nl"] = "Nederlands",
            ["nn"] = "Norsk nynorsk",
            ["pl"] = "Polski",
            ["pt"] = "Português",
            ["zh-Hans"] = "简体中文"
        };
        var languages = SettingsBindings.InterfaceLanguages
            .Select(tag => (Label: languageNames.GetValueOrDefault(tag, tag), Value: tag))
            .ToList();

        return Rows(
            Row(Loc("Settings.General.Language", "Language"),
                Choice(
                    Loc("Settings.General.Language", "Language"),
                    languages,
                    SettingsBindings.NormalizeLanguage(preferences.Get(PreferenceKeys.InterfaceLanguage)),
                    value => { preferences.Set(PreferenceKeys.InterfaceLanguage, value); Saved?.Invoke(); })),
            Row(Loc("Settings.General.TimeFormat", "Time format"),
                UnderlinedChoice(
                    Loc("Settings.General.TimeFormat", "Time format"),
                    new[]
                    {
                        (Loc("Settings.General.TimeFormat24", "24-hour"), "24h"),
                        (Loc("Settings.General.TimeFormat12", "12-hour"), "12h")
                    },
                    preferences.Get(PreferenceKeys.TimeFormat) == "12h" ? "12h" : "24h",
                    value => { preferences.Set(PreferenceKeys.TimeFormat, value); Saved?.Invoke(); })),
            Row(Loc("Settings.General.Distance", "Distance unit"),
                UnderlinedChoice<string>(
                    Loc("Settings.General.Distance", "Distance unit"),
                    new[]
                    {
                        (Loc("Settings.Choice.Kilometers", "Kilometres"), "kilometers"),
                        (Loc("Settings.Choice.Miles", "Miles"), "miles")
                    },
                    preferences.Get(PreferenceKeys.DistanceUnit),
                    value =>
                    {
                        preferences.Set(PreferenceKeys.DistanceUnit, value);
                        // The macOS picker cascades the tyre unit so miles never starts on kPa.
                        preferences.Set(
                            PreferenceKeys.TyrePressureUnit,
                            SettingsBindings.TyrePressureUnitForDistance(value));
                        Saved?.Invoke();
                    })),
            UnitChoice(
                Loc("Settings.General.Temperature", "Temperature unit"),
                PreferenceKeys.TemperatureUnit,
                new[]
                {
                    (Loc("Settings.Choice.Celsius", "Celsius"), "celsius"),
                    (Loc("Settings.Choice.Fahrenheit", "Fahrenheit"), "fahrenheit")
                }),
            UnitChoice(
                Loc("Settings.General.TyrePressure", "Tyre pressure unit"),
                PreferenceKeys.TyrePressureUnit,
                new[] { ("kPa", "kpa"), ("bar", "bar"), ("psi", "psi") }),
            UnitChoice(
                Loc("Settings.General.FuelVolume", "Fuel volume unit"),
                PreferenceKeys.FuelVolumeUnit,
                new[]
                {
                    (Loc("Settings.Choice.Liters", "Litres"), "liters"),
                    (Loc("Settings.Choice.GallonsUs", "US gallons"), "gallons_us"),
                    (Loc("Settings.Choice.GallonsUk", "Imperial gallons"), "gallons_uk")
                }),
            UnitChoice(
                Loc("Settings.General.FuelEconomy", "Fuel economy unit"),
                PreferenceKeys.FuelEconomyUnit,
                new[]
                {
                    (Loc("Settings.Choice.LitersPer100Km", "L/100 km"), "l_per_100km"),
                    (Loc("Settings.Choice.MpgUs", "MPG (US)"), "mpg_us"),
                    (Loc("Settings.Choice.MpgUk", "MPG (UK)"), "mpg_uk"),
                    (Loc("Settings.Choice.KmPerLiter", "km/L"), "km_per_l")
                }),
            UnitChoice(
                Loc("Settings.General.Consumption", "Energy consumption unit"),
                PreferenceKeys.EnergyConsumptionUnit,
                new[]
                {
                    (Loc("Settings.Choice.KwhPer100Km", "kWh/100 km"), "kwh_per_100km"),
                    (Loc("Settings.Choice.KwhPer100Miles", "kWh/100 mi"), "kwh_per_100mi"),
                    (Loc("Settings.Choice.MilesPerKwh", "miles/kWh"), "mi_per_kwh")
                }),
            LaunchAtLoginRow(),
            HotkeyRows());
    }

    /// <summary>Lets the reader re-enable the floating charge panel after dismissing it.</summary>
    private UIElement FloatingPanelRow() => Row(
        Loc("Settings.Automation.FloatingPanel", "Floating charging panel"),
        Toggle("floating-charging-panel", PreferenceKeys.FloatingChargingPanel,
            () => FloatingAutoShowChanged?.Invoke()),
        Loc("Settings.Automation.FloatingPanelNote", "Shows charge state in a small always-on-top window."));

    /// <summary>
    /// Panel size, density and custom dimensions. The values use the source keys so an imported
    /// archive is applied by the same descriptors; the host applies the resolved preset live.
    /// </summary>
    private UIElement PanelSection()
    {
        var width = SettingsUi.TextBox(
            Loc("Settings.Panel.CustomWidth", "Width"),
            SettingsUi.Format(preferences.Get(SettingsPreferences.CustomPanelWidth)));
        var height = SettingsUi.TextBox(
            Loc("Settings.Panel.CustomHeight", "Height"),
            SettingsUi.Format(preferences.Get(SettingsPreferences.CustomPanelHeight)));
        var custom = new ToggleSwitch
        {
            IsOn = preferences.Get(SettingsPreferences.CustomPanelSizeEnabled)
        };
        AutomationProperties.SetName(custom, Loc("Settings.Panel.CustomSize", "Custom size"));
        width.IsEnabled = height.IsEnabled = custom.IsOn;

        void SaveDimension(Microsoft.UI.Xaml.Controls.TextBox field,
            PreferenceDescriptor<double> descriptor, double min, double max)
        {
            if (SettingsUi.TryDecimal(field.Text, out var value) && value >= min && value <= max)
            {
                preferences.Set(descriptor, value);
                Saved?.Invoke();
            }
            else
            {
                field.Text = SettingsUi.Format(preferences.Get(descriptor));
            }
        }

        width.LostFocus += (_, _) => SaveDimension(width, SettingsPreferences.CustomPanelWidth, 320, 1_400);
        height.LostFocus += (_, _) => SaveDimension(height, SettingsPreferences.CustomPanelHeight, 280, 1_400);
        width.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                SaveDimension(width, SettingsPreferences.CustomPanelWidth, 320, 1_400);
                args.Handled = true;
            }
        };
        height.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                SaveDimension(height, SettingsPreferences.CustomPanelHeight, 280, 1_400);
                args.Handled = true;
            }
        };
        custom.Toggled += (_, _) =>
        {
            preferences.Set(SettingsPreferences.CustomPanelSizeEnabled, custom.IsOn);
            width.IsEnabled = height.IsEnabled = custom.IsOn;
            Saved?.Invoke();
        };

        var size = Choice(
            Loc("Settings.Panel.Size", "Panel size"),
            new[]
            {
                (Loc("Settings.Panel.SizeCompact", "Compact"), "compact"),
                (Loc("Settings.Panel.SizeStandard", "Standard"), "standard"),
                (Loc("Settings.Panel.SizeLarge", "Large (tall)"), "large"),
                (Loc("Settings.Panel.SizeWide", "Wide"), "wide"),
                (Loc("Settings.Panel.SizeGrand", "Grand (wide and tall)"), "grand")
            },
            preferences.Get(PreferenceKeys.PanelSize),
            value =>
            {
                preferences.Set(PreferenceKeys.PanelSize, value);
                Saved?.Invoke();
            });
        var density = Choice(
            Loc("Settings.Panel.Density", "Content density"),
            new[]
            {
                (Loc("Settings.Panel.DensityCompact", "Compact"), "compact"),
                (Loc("Settings.Panel.DensityStandard", "Standard"), "standard"),
                (Loc("Settings.Panel.DensityRelaxed", "Relaxed"), "relaxed")
            },
            preferences.Get(PreferenceKeys.ContentDensity),
            value =>
            {
                preferences.Set(PreferenceKeys.ContentDensity, value);
                Saved?.Invoke();
            });
        var close = Choice(
            Loc("Settings.Panel.Close", "When another app takes focus"),
            new[]
            {
                (Loc("Settings.Panel.CloseOnFocusLoss", "Close the panel"), "close-on-focus-loss"),
                (Loc("Settings.Panel.KeepOpen", "Keep the panel open"), "keep-open")
            },
            preferences.Get(SettingsPreferences.PanelCloseBehavior),
            value =>
            {
                preferences.Set(SettingsPreferences.PanelCloseBehavior, value);
                Saved?.Invoke();
            });

        var reset = SettingsUi.Button(
            Loc("Settings.Panel.ResetSizes", "Reset panel sizes"),
            Loc("Settings.Panel.ResetSizesHelp",
                "Restores the standard size, density and dimensions."));
        reset.Click += (_, _) =>
        {
            preferences.Set(PreferenceKeys.PanelSize, "standard");
            preferences.Set(PreferenceKeys.ContentDensity, "standard");
            preferences.Set(SettingsPreferences.CustomPanelSizeEnabled, false);
            preferences.Set(SettingsPreferences.CustomPanelWidth, 440);
            preferences.Set(SettingsPreferences.CustomPanelHeight, 620);
            preferences.Set(SettingsPreferences.PanelCloseBehavior, "keep-open");
            custom.IsOn = false;
            width.Text = SettingsUi.Format(440);
            height.Text = SettingsUi.Format(620);
            width.IsEnabled = height.IsEnabled = false;
            Select(size, "standard");
            Select(density, "standard");
            Select(close, "keep-open");
            Saved?.Invoke();
        };

        static void Select(ComboBox combo, string value)
        {
            for (var index = 0; index < combo.Items.Count; index++)
            {
                if (combo.Items[index] is ComboBoxItem item
                    && string.Equals(item.Tag as string, value, StringComparison.Ordinal))
                {
                    combo.SelectedIndex = index;
                    return;
                }
            }
        }

        return Rows(
            FloatingPanelRow(),
            Row(Loc("Settings.Panel.Size", "Panel size"), size,
                Loc("Settings.Panel.SizeNote", "The tray panel's size preset.")),
            Row(Loc("Settings.Panel.Density", "Content density"), density,
                Loc("Settings.Panel.DensityNote", "Type and spacing inside the tray panel.")),
            Row(Loc("Settings.Panel.CustomSize", "Custom size"), custom,
                Loc("Settings.Panel.CustomSizeNote", "Overrides the preset with an exact width and height.")),
            Row(Loc("Settings.Panel.CustomWidth", "Width"), width),
            Row(Loc("Settings.Panel.CustomHeight", "Height"), height),
            Row(Loc("Settings.Panel.Close", "When another app takes focus"), close),
            Row(Loc("Settings.Panel.ResetSizes", "Reset panel sizes"), reset));
    }

    /// <summary>
    /// Editable global shortcuts. Each row coerces the typed value through the Domain codec, saves
    /// it, then asks the host to register it. A conflict reverts the stored value and the field to
    /// the last working binding, so the old shortcut keeps working and the message names the clash.
    /// </summary>
    private UIElement HotkeyRows()
    {
        var rows = new List<UIElement>
        {
            SettingsUi.Label(Loc("Settings.Hotkeys.Heading", "Keyboard shortcuts")),
            SettingsUi.Label(
                Loc("Settings.Hotkeys.Note",
                    "Work while Hisingen runs. These shortcuts never send commands to a car. Use a modifier and a letter, for example Ctrl+Alt+P."),
                "HisLabelTextStyle", muted: true)
        };

        foreach (var action in HotkeyBindings.Actions)
        {
            var descriptor = SettingsPreferences.Hotkey(action);
            var actionLabel = HotkeyActionLabel(action);
            var name = string.Format(
                CultureInfo.CurrentCulture,
                Loc("Settings.Hotkeys.Field", "Shortcut for {0}"), actionLabel);
            var field = SettingsUi.TextBox(name, preferences.Get(descriptor), 200);
            var error = SettingsUi.Error(string.Empty);
            AutomationProperties.SetName(error, string.Format(
                CultureInfo.CurrentCulture,
                Loc("Settings.Hotkeys.ErrorName", "Shortcut status for {0}"), actionLabel));

            void Commit()
            {
                var previous = preferences.Get(descriptor);
                var parsed = HotkeyBindings.Parse(field.Text, action);
                if (parsed is null)
                {
                    field.Text = previous;
                    Show(error, Loc("Settings.Hotkeys.Invalid", "Use a modifier and one letter A-Z."));
                    return;
                }

                var canonical = HotkeyBindings.Serialize(parsed.Value);
                preferences.Set(descriptor, canonical);
                field.Text = canonical;
                if (ApplyHotkeys is null)
                {
                    Show(error, Loc("Settings.Hotkeys.Unavailable", "Saved. Shortcuts are not available in this build."));
                    return;
                }

                var result = ApplyHotkeys().FirstOrDefault(item => item.Action == action);
                if (result.Registered)
                {
                    error.Visibility = Visibility.Collapsed;
                    return;
                }

                preferences.Set(descriptor, previous);
                field.Text = previous;
                ApplyHotkeys();
                Show(error, result.IsConflict
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        Loc("Settings.Hotkeys.Conflict", "{0} is already in use by another app. Choose another shortcut."),
                        result.Binding)
                    : Loc("Settings.Hotkeys.Failed", "Windows could not register this shortcut."));
            }

            field.LostFocus += (_, _) => Commit();
            field.KeyDown += (_, args) =>
            {
                if (args.Key == VirtualKey.Enter)
                {
                    Commit();
                    args.Handled = true;
                }
            };

            rows.Add(SettingsUi.Row(actionLabel, field));
            rows.Add(error);
        }

        return SettingsUi.Rows([.. rows]);
    }

    private static void Show(TextBlock block, string text)
    {
        block.Text = text;
        block.Visibility = Visibility.Visible;
    }

    private static string HotkeyActionLabel(HotkeyAction action) => action switch
    {
        HotkeyAction.Panel => Loc("Settings.Hotkeys.Action.Panel", "Panel"),
        HotkeyAction.Refresh => Loc("Settings.Hotkeys.Action.Refresh", "Refresh"),
        HotkeyAction.Now => Loc("Settings.Hotkeys.Action.Now", "Now"),
        HotkeyAction.Plan => Loc("Settings.Hotkeys.Action.Plan", "Plan"),
        HotkeyAction.Log => Loc("Settings.Hotkeys.Action.Log", "Log"),
        HotkeyAction.Car => Loc("Settings.Hotkeys.Action.Car", "Car"),
        HotkeyAction.Settings => Loc("Settings.Hotkeys.Action.Settings", "Settings"),
        _ => Loc("Settings.Hotkeys.Action.Other", "Shortcut")
    };

    private UIElement UnitChoice(string label, PreferenceDescriptor<string> key,
        IReadOnlyList<(string Label, string Value)> options) =>
        Row(label, UnderlinedChoice(label, options, preferences.Get(key), value =>
        {
            preferences.Set(key, value);
            Saved?.Invoke();
        }));

    private UIElement UnitChoice(
        string label, string key, IReadOnlyList<(string Label, string Value)> options, string fallback)
    {
        var descriptor = new PreferenceDescriptor<string>(key, fallback,
            value => options.Any(option => option.Value == value) ? value : fallback, true);
        var choice = UnderlinedChoice(label, options, preferences.Get(descriptor), value =>
        {
            preferences.Set(descriptor, value);
            Saved?.Invoke();
        });
        return Row(label, choice);
    }

    /// <summary>
    /// Launch at sign-in goes through the controller, which writes the Run entry and records the
    /// confirmed state. Without a controller the switch is disabled and says why.
    /// </summary>
    private UIElement LaunchAtLoginRow()
    {
        if (OAuthProtocolRegistration.HasPackagedIdentity())
        {
            return PackagedLaunchAtLoginRow();
        }

        var toggle = new ToggleSwitch
        {
            IsOn = launchAtLogin?.IsEnabled ?? false,
            IsEnabled = launchAtLogin is not null
        };
        AutomationProperties.SetName(toggle, Loc("Settings.General.LaunchAtLogin", "Launch at sign-in"));

        var failure = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        Apply(failure, Res("HisLabelTextStyle"));

        var updating = false;
        toggle.Toggled += (_, _) =>
        {
            if (launchAtLogin is null || updating)
            {
                return;
            }

            var result = launchAtLogin.SetEnabled(toggle.IsOn);
            updating = true;
            try
            {
                toggle.IsOn = result.IsEnabled;
            }
            finally
            {
                updating = false;
            }

            failure.Text = result.Succeeded
                ? string.Empty
                : result.FailureReason ?? Loc("Settings.General.LaunchAtLoginFailed", "Hisingen could not change its sign-in start.");
            failure.Visibility = result.Succeeded ? Visibility.Collapsed : Visibility.Visible;
        };

        var note = launchAtLogin is null
            ? Loc("Settings.Note.LaunchAtLoginUnavailable", "Not available in this build.")
            : Loc("Settings.Note.LaunchAtLogin", "Starts Hisingen when you sign in to Windows.");

        return Rows(Row(Loc("Settings.General.LaunchAtLogin", "Launch at sign-in"), toggle, note), failure);
    }

    private static UIElement PackagedLaunchAtLoginRow()
    {
        var title = Loc("Settings.General.LaunchAtLogin", "Launch at sign-in");
        var toggle = new ToggleSwitch { IsEnabled = false };
        AutomationProperties.SetName(toggle, title);
        var status = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        Apply(status, Res("HisLabelTextStyle"));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        async Task UpdateAsync(bool? request)
        {
            toggle.IsEnabled = false;
            status.Visibility = Visibility.Collapsed;
            try
            {
                var task = await Windows.ApplicationModel.StartupTask.GetAsync(
                    SettingsUi.Loc(
                        "Settings.General.StartupTaskId", "HisingenLaunchAtSignIn"));
                var state = task.State;
                if (request is true && state == Windows.ApplicationModel.StartupTaskState.Disabled)
                {
                    state = await task.RequestEnableAsync();
                }
                else if (request is false && state == Windows.ApplicationModel.StartupTaskState.Enabled)
                {
                    task.Disable();
                    state = task.State;
                }

                toggle.IsOn = state is Windows.ApplicationModel.StartupTaskState.Enabled
                    or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
                toggle.IsEnabled = state is Windows.ApplicationModel.StartupTaskState.Disabled
                    or Windows.ApplicationModel.StartupTaskState.Enabled;
                if (!toggle.IsEnabled || (request is { } desired && desired != toggle.IsOn))
                {
                    status.Text = Loc("Settings.General.LaunchAtLoginFailed",
                        "Hisingen could not change its sign-in start.");
                    status.Visibility = Visibility.Visible;
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("packaged-launch-at-login", exception);
                status.Text = Loc("Settings.Note.LaunchAtLoginUnavailable", "Not available in this build.");
                status.Visibility = Visibility.Visible;
            }
        }

        toggle.Loaded += async (_, _) => await UpdateAsync(null);
        toggle.Toggled += async (_, _) =>
        {
            if (toggle.IsEnabled)
            {
                await UpdateAsync(toggle.IsOn);
            }
        };
        return Rows(Row(title, toggle,
            Loc("Settings.Note.LaunchAtLogin", "Starts Hisingen when you sign in to Windows.")), status);
    }

    private ElectricityRateSection BuildElectricity()
    {
        var section = new ElectricityRateSection(preferences);
        section.Saved += () =>
        {
            Saved?.Invoke();
            context.RefreshEnergyPrices?.Invoke();
        };
        section.GridKeyRequested += (_, args) => GridKeyRequested?.Invoke(this, args);
        section.ProviderRequested += (_, args) => ProviderRequested?.Invoke(this, args);
        return section;
    }

    private NotificationSection BuildNotifications()
    {
        var section = new NotificationSection(preferences);
        section.TestRequested += (_, args) => NotificationTestRequested?.Invoke(this, args);
        return section;
    }

    private UIElement GaragePanel()
    {
        var section = new GarageSection(preferences, context);
        activeSections.Add(section);
        section.SwitchRequested += (_, vehicle) => VehicleSwitchRequested?.Invoke(this, vehicle);
        section.ReconnectRequested += (_, vehicle) => VehicleReconnectRequested?.Invoke(this, vehicle);
        return section.Content;
    }

    /// <summary>
    /// The authorization summary is the same section the Remote Controls card embeds. Both
    /// entries build it here so the context wiring and disposal stay in one place.
    /// </summary>
    private UIElement RemoteAuthorizationPanel()
    {
        var section = new RemoteAuthorizationSection(context, preferences);
        activeSections.Add(section);
        return section.Content;
    }

    private UIElement ReferencesPanel()
    {
        var section = new VehicleReferencesSection(preferences, context);
        activeSections.Add(section);
        section.Saved += () => Saved?.Invoke();
        return section.Content;
    }

    private UIElement HomeChargingPanel()
    {
        var section = new HomeChargingSection(preferences, context);
        section.Requested += (_, args) => HomeAssistantRequested?.Invoke(this, args);
        section.PairRequested += (_, args) => HomeAssistantPairRequested?.Invoke(this, args);
        section.Saved += () => Saved?.Invoke();
        return section.Content;
    }

    private UIElement LocalDataPanel()
    {
        var section = new LocalDataSection(preferences, context, windowHandle);
        activeSections.Add(section);
        section.Saved += () => Saved?.Invoke();
        section.WipeRequested += (_, args) => DataWipeRequested?.Invoke(this, args);
        section.ExportRequested += (_, args) => HistoryExportRequested?.Invoke(this, args);
        section.BackupActionRequested += (_, args) => BackupActionRequested?.Invoke(this, args);
        return section.Content;
    }

    private UIElement AutomationPanel()
    {
        var section = new AutomationSection(preferences, context);
        section.RunRequested += (_, args) => AutomationRunRequested?.Invoke(this, args);
        return section.Content;
    }

    private UIElement ExportDiagnosticsRow(FileLog log)
    {
        var label = Loc("Settings.Privacy.Diagnostics", "Export diagnostics…");
        var button = new Button { Content = label, Style = Res("HisOutlinedButtonStyle") };
        AutomationProperties.SetName(button, label);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Apply(status, Res("HisBodyTextStyle"));
        button.Click += async (_, _) =>
        {
            // One export at a time: a second press while the picker is open would open another.
            button.IsEnabled = false;
            try
            {
                if (windowHandle() == 0)
                {
                    return;
                }

                var picker = new FileSavePicker { SuggestedFileName = "hisingen-diagnostics" };
                picker.FileTypeChoices.Add("Zip", new List<string> { ".zip" });
                InitializeWithWindow.Initialize(picker, windowHandle());
                var file = await picker.PickSaveFileAsync();
                if (file is null)
                {
                    return;
                }

                var path = file.Path;
                await Task.Run(() => DiagnosticExporter.Export(path, DiagnosticExportFormat.Zip, log));
                status.Text = Loc("Settings.Privacy.DiagnosticsDone", "Diagnostics exported.");
            }
            catch (Exception exception)
            {
                StartupLog.Write("diagnostics-export", exception);
                status.Text = Loc("Settings.Privacy.DiagnosticsFailed", "Diagnostics could not be exported.");
            }
            finally
            {
                button.IsEnabled = true;
            }

            status.Visibility = Visibility.Visible;
        };

        return Stack(
            Row(label, button,
                Loc("Settings.Privacy.DiagnosticsNote", "App log files, with identifiers and tokens removed.")),
            status);
    }

    private UIElement Privacy()
    {
        var rows = new List<UIElement>
        {
            Row(Loc("Settings.Privacy.Redaction", "Redact vehicle identifiers"),
                Toggle(Loc("Settings.Privacy.Redaction", "Redact vehicle identifiers"), PreferenceKeys.PrivacyRedactionEnabled)),
            Row(Loc("Settings.Privacy.WeatherLocation", "Share vehicle location for weather"),
                Toggle(Loc("Settings.Privacy.WeatherLocation", "Share vehicle location for weather"),
                    PreferenceKeys.ShareVehicleLocationForWeather),
                Loc("Settings.Privacy.WeatherLocationNote", "Send rounded vehicle coordinates to Open-Meteo for local weather.")),
            Row(Loc("Settings.Privacy.OwnerAuthentication", "Require owner authentication"),
                Toggle(Loc("Settings.Privacy.OwnerAuthentication", "Require owner authentication"),
                    PreferenceKeys.RequireBiometricsForRemoteControls),
                Loc("Settings.Privacy.OwnerAuthenticationNote",
                    "Applies to remote commands. On Windows this uses Windows Hello when the host wires it.")),
            SettingsUi.Explained(
                Loc("Settings.Privacy.Storage", "Where secrets are stored"),
                Loc("Settings.Privacy.StorageNote",
                    "Windows uses DPAPI-protected files and SQLite databases. There is no Keychain copy; nothing here exports a credential."))
        };
        if (Diagnostics is { } log)
        {
            rows.Add(ExportDiagnosticsRow(log));
        }

        return Rows([.. rows]);
    }


    private UIElement TabLayout()
    {
        var section = new TabLayoutSection();
        section.Saved += () => Saved?.Invoke();
        section.Attach(preferences);
        return section;
    }

    private UIElement Tray()
    {
        UIElement Setting(string label, PreferenceDescriptor<bool> key) => Row(label, Toggle(label, key));
        var statusbar = Choice(
            Loc("Settings.Tray.Display", "Tray label"),
            new[]
            {
                (Loc("Settings.Tray.DisplayBattery", "Battery percentage"), "battery"),
                (Loc("Settings.Tray.DisplayBatteryRange", "Battery and range"), "battery-and-range"),
                (Loc("Settings.Tray.DisplayRange", "Range"), "range"),
                (Loc("Settings.Tray.DisplayIconOnly", "Icon only"), "icon-only")
            },
            preferences.Get(SettingsPreferences.StatusbarDisplayOption),
            value =>
            {
                preferences.Set(SettingsPreferences.StatusbarDisplayOption, value);
                Saved?.Invoke();
            });
        static string PreviewText(string style) => style switch
        {
            "battery-and-range" => AppStrings.Get("Parity.Hisingen82312Km", "Hisingen · 82% · 312 km"),
            "range" => AppStrings.Get("Parity.Hisingen312Km", "Hisingen · 312 km"),
            "icon-only" => "Hisingen",
            _ => AppStrings.Get("Parity.Hisingen82", "Hisingen · 82%")
        };
        var preview = SettingsUi.Label(
            PreviewText(preferences.Get(SettingsPreferences.StatusbarDisplayOption)),
            "HisBodyTextStyle");
        statusbar.SelectionChanged += (_, _) =>
        {
            if (SettingsUi.Selected<string>(statusbar) is { Length: > 0 } selected)
            {
                preview.Text = PreviewText(selected);
            }
        };
        return Stack(
            Rows(
                Setting(Loc("Settings.Tray.StatusIcon", "Show vehicle status in the tray icon"),
                    PreferenceKeys.TrayStatusIcon),
                Row(Loc("Settings.Tray.Display", "Tray label"), statusbar,
                    Loc("Settings.Tray.DisplayNote",
                        "The figures shown in the tray tooltip and menu.")),
                Row(Loc("Settings.Tray.Preview", "Preview"), preview),
                Setting(Loc("Settings.Tray.Tint", "Tint the tray icon with the theme"),
                    SettingsPreferences.TintMenuBarIcon),
                Setting(Loc("Settings.Tray.Animations", "Animate the tray icon"),
                    SettingsPreferences.TrayAnimations),
                Setting(Loc("Settings.Tray.VehicleTooltip", "Show vehicle details in the tray tooltip"),
                    PreferenceKeys.TrayVehicleTooltip),
                Setting(Loc("Settings.Tray.TaskbarProgress", "Show charging progress on the taskbar"),
                    PreferenceKeys.TaskbarChargingProgress)),
            TrayControlEditor());
    }

    private UIElement TrayControlEditor()
    {
        var selected = TrayQuickControls.ParseStored(preferences.Get(App.TrayControlsKey)).ToList();
        var root = new StackPanel { Spacing = 8, Margin = new Thickness(0, 24, 0, 0) };
        var heading = SettingsUi.Label(
            Loc("Settings.Tray.CardsHeading", "Cards in the system tray"),
            "HisSectionHeadingTextStyle");
        var note = SettingsUi.Label(
            Loc(
                "Settings.Tray.CardsNote",
                "Choose and order up to six cards. Cards that the selected vehicle does not support are hidden when the tray opens."),
            "HisLabelTextStyle",
            muted: true);
        var count = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        var status = ErrorText(string.Empty);
        var list = new StackPanel { Spacing = 0 };
        var reset = SettingsUi.Button(
            Loc("Settings.Tray.ResetCards", "Reset to default cards"),
            Loc(
                "Settings.Tray.ResetCardsHelp",
                "Restore Locks, Climate, Charging, Charge Limit, Current Limit and Windows."));
        reset.HorizontalAlignment = HorizontalAlignment.Left;

        void Save()
        {
            var normalized = TrayQuickControls.Normalize(selected);
            selected.Clear();
            selected.AddRange(normalized);
            preferences.Set(App.TrayControlsKey, TrayQuickControls.Serialize(selected));
            Saved?.Invoke();
        }

        Button MoveButton(string name, string glyph, bool enabled, Action move)
        {
            var button = new Button
            {
                Width = 36,
                Height = 36,
                Padding = new Thickness(0),
                Style = Res("HisOutlinedButtonStyle"),
                IsEnabled = enabled,
                Content = new FontIcon { Glyph = glyph, FontSize = 12 }
            };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) =>
            {
                move();
                Save();
                Rebuild();
            };
            return button;
        }

        void Rebuild()
        {
            list.Children.Clear();
            status.Visibility = Visibility.Collapsed;
            var order = selected
                .Concat(NowQuickControls.All.Where(control => !selected.Contains(control)))
                .ToArray();
            foreach (var control in order)
            {
                var shown = selected.Contains(control);
                var position = selected.IndexOf(control);
                var title = NowPage.Title(control);
                var toggle = SettingsUi.Toggle(
                    title,
                    shown,
                    Loc(
                        "Settings.Tray.CardToggle.Help",
                        "Show {0} in the system tray compact panel.",
                        title));
                var tools = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var updatingToggle = false;
                toggle.Toggled += (_, _) =>
                {
                    if (updatingToggle)
                    {
                        return;
                    }

                    if (toggle.IsOn && selected.Count >= TrayQuickControls.Maximum)
                    {
                        updatingToggle = true;
                        toggle.IsOn = false;
                        updatingToggle = false;
                        status.Text = Loc(
                            "Settings.Tray.CardLimit",
                            "The system tray can show up to {0} cards.",
                            TrayQuickControls.Maximum);
                        status.Visibility = Visibility.Visible;
                        return;
                    }

                    if (toggle.IsOn)
                    {
                        if (!selected.Contains(control))
                        {
                            selected.Add(control);
                        }
                    }
                    else
                    {
                        selected.Remove(control);
                    }

                    Save();
                    Rebuild();
                };

                tools.Children.Add(toggle);
                tools.Children.Add(MoveButton(
                    Loc("Settings.Tray.MoveUp", "Move {0} earlier", title),
                    "\uE74A",
                    shown && position > 0,
                    () => (selected[position], selected[position - 1]) =
                        (selected[position - 1], selected[position])));
                tools.Children.Add(MoveButton(
                    Loc("Settings.Tray.MoveDown", "Move {0} later", title),
                    "\uE74B",
                    shown && position >= 0 && position < selected.Count - 1,
                    () => (selected[position], selected[position + 1]) =
                        (selected[position + 1], selected[position])));

                list.Children.Add(new Border
                {
                    Padding = new Thickness(0, 12, 0, 12),
                    Child = Row(title, tools)
                });
                list.Children.Add(new Rectangle { Style = Res("HisHairline") });
            }

            count.Text = Loc(
                "Settings.Tray.CardsCount",
                "{0} of {1} tray cards selected",
                selected.Count,
                TrayQuickControls.Maximum);
        }

        reset.Click += (_, _) =>
        {
            selected.Clear();
            selected.AddRange(TrayQuickControls.Defaults);
            Save();
            Rebuild();
        };

        root.Children.Add(heading);
        root.Children.Add(note);
        root.Children.Add(count);
        root.Children.Add(list);
        root.Children.Add(status);
        root.Children.Add(reset);
        Rebuild();
        return root;
    }

    private UIElement ChargingOrder()
    {
        var section = new ChargingStatOrderSection(preferences);
        section.Saved += () => Saved?.Invoke();
        return section.Content;
    }

    private UIElement CapabilityMatrix()
    {
        var section = new VehicleCapabilitySection(context, windowHandle);
        activeSections.Add(section);
        return section.Content;
    }

    private UIElement NowControls()
    {
        var selected = NowQuickControls.ParseStored(preferences.Get(App.NowControlsKey))
            .Distinct()
            .ToList();
        var list = new StackPanel { Spacing = 0 };
        var count = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        var status = ErrorText(string.Empty);
        var features = NowFeatureFlags(preferences);
        var vehicle = context.Vehicles.FirstOrDefault(candidate =>
            context.SelectedScope?.Invoke() == candidate.Scope);
        var matrix = context.ReadVehicleCapabilities?.Invoke();
        var capabilities = NowCapabilities(matrix);
        var capabilitiesKnown = matrix is not null;
        var hasElectricRange = vehicle.Scope.Vin is { Length: > 0 }
            && vehicle.Powertrain is VehiclePowertrain.BatteryElectric
                or VehiclePowertrain.PlugInHybrid or VehiclePowertrain.MildHybrid;
        var supportsTrunk = matrix?.Rows.Any(row =>
            row.Id == VehicleCapability.Trunk.StableId()
            && row.Support is CapabilitySupport.Reported or CapabilitySupport.Advertised
                or CapabilitySupport.Discovered) == true;

        void Save()
        {
            preferences.Set(App.NowControlsKey, NowQuickControls.Serialize(selected));
            Saved?.Invoke();
        }

        string? Blocker(NowQuickControl control)
        {
            if (!features.Contains(control.Feature())
                && control is not (NowQuickControl.Locks or NowQuickControl.Climate)
                && !(control == NowQuickControl.Charging && hasElectricRange))
            {
                return Loc("Settings.NowControls.FeatureOff", "Remote feature off");
            }

            if (vehicle.Scope.Vin is not { Length: > 0 } || !capabilitiesKnown)
            {
                return null;
            }

            return NowQuickControls.Applicable(
                    new[] { control }, features, hasElectricRange, capabilities, supportsTrunk)
                .Count == 0
                    ? Loc("Settings.NowControls.Unavailable", "Unavailable on this car")
                    : null;
        }

        void Rebuild()
        {
            list.Children.Clear();
            status.Visibility = Visibility.Collapsed;
            var ordered = selected
                .Concat(NowQuickControls.All.Where(control => !selected.Contains(control)))
                .ToArray();
            foreach (var control in ordered)
            {
                var title = NowPage.Title(control);
                var shown = selected.Contains(control);
                var position = selected.IndexOf(control);
                var blocker = shown ? Blocker(control) : null;
                var note = shown
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        Loc("Settings.NowControls.Position", "Position {0} of {1}"),
                        position + 1,
                        selected.Count)
                    : Loc("Settings.NowControls.NotShown", "Not shown on Now");
                if (blocker is not null)
                {
                    note += " · " + blocker;
                }

                var toggle = SettingsUi.Toggle(
                    title, shown,
                    string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        Loc("Settings.NowControls.ToggleHelp", "Show {0} under the car on Now."),
                        title));
                var tools = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center
                };
                toggle.Toggled += (_, _) =>
                {
                    if (toggle.IsOn && !selected.Contains(control))
                    {
                        selected.Add(control);
                    }
                    else if (!toggle.IsOn)
                    {
                        selected.Remove(control);
                    }

                    Save();
                    Rebuild();
                };

                Button MoveButton(string name, string glyph, bool enabled, Action move)
                {
                    var button = new Button
                    {
                        Width = 36,
                        Height = 36,
                        Padding = new Thickness(0),
                        Style = Res("HisOutlinedButtonStyle"),
                        IsEnabled = enabled,
                        Content = new FontIcon { Glyph = glyph, FontSize = 12 }
                    };
                    AutomationProperties.SetName(button, name);
                    button.Click += (_, _) =>
                    {
                        move();
                        Save();
                        Rebuild();
                    };
                    return button;
                }

                tools.Children.Add(toggle);
                tools.Children.Add(MoveButton(
                    Loc("Settings.NowControls.MoveUp", "Move {0} earlier", title),
                    "\uE74A",
                    shown && position > 0,
                    () => (selected[position], selected[position - 1]) =
                        (selected[position - 1], selected[position])));
                tools.Children.Add(MoveButton(
                    Loc("Settings.NowControls.MoveDown", "Move {0} later", title),
                    "\uE74B",
                    shown && position >= 0 && position < selected.Count - 1,
                    () => (selected[position], selected[position + 1]) =
                        (selected[position + 1], selected[position])));

                list.Children.Add(new Border
                {
                    Padding = new Thickness(0, 12, 0, 12),
                    Child = Row(title, tools, note)
                });
                list.Children.Add(new Rectangle { Style = Res("HisHairline") });
            }

            count.Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Loc("Settings.NowControls.Count", "{0} of {1} controls shown"),
                selected.Count,
                NowQuickControls.All.Count);
        }

        var reset = SettingsUi.Button(
            Loc("Settings.NowControls.Reset", "Reset to default controls"),
            Loc("Settings.NowControls.ResetHelp", "Restore Locks, Climate and Charging in that order."));
        reset.Click += (_, _) =>
        {
            selected.Clear();
            selected.AddRange(NowQuickControls.Defaults);
            Save();
            Rebuild();
        };

        Rebuild();
        return Stack(
            SettingsUi.Label(
                Loc("Settings.NowControls.Note",
                    "Choose the control cards shown under the car, in order. Each still needs its remote feature turned on; a blocked card says why."),
                "HisLabelTextStyle", muted: true),
            count,
            list,
            status,
            Row(Loc("Settings.NowControls.LimitStep", "Charge limit step"),
                UnderlinedChoice(Loc("Settings.NowControls.LimitStep", "Charge limit step"),
                    new[] { ("5%", 5), ("10%", 10) }, preferences.Get(PreferenceKeys.NowLimitStep), value =>
                    {
                        preferences.Set(PreferenceKeys.NowLimitStep, value);
                        Saved?.Invoke();
                    })),
            reset);
    }

    /// <summary>The feature switches Now uses, read from the same preference the Features page writes.</summary>
    private static IReadOnlySet<NowFeatureFlag> NowFeatureFlags(PreferencesStore preferences)
    {
        var chosen = new HashSet<NowFeatureFlag>();
        foreach (var id in preferences.Get(PreferenceKeys.EnabledDataFeatures))
        {
            if (AppFeatures.Resolve(id) is { } feature
                && Enum.TryParse<NowFeatureFlag>(feature.ToString(), out var flag))
            {
                chosen.Add(flag);
            }
        }

        return chosen;
    }

    /// <summary>Which Now capabilities the selected car reports through the capability matrix.</summary>
    private static HashSet<NowCapability> NowCapabilities(VehicleCapabilityMatrix? matrix)
    {
        var result = new HashSet<NowCapability>();
        if (matrix is null)
        {
            return result;
        }

        bool Reported(VehicleCapability capability) => matrix.Rows.Any(row =>
            row.Id == capability.StableId()
            && row.Support is CapabilitySupport.Reported or CapabilitySupport.Advertised
                or CapabilitySupport.Discovered);

        if (Reported(VehicleCapability.ChargeTarget))
        {
            result.Add(NowCapability.ChargeTarget);
        }

        if (Reported(VehicleCapability.ChargingCurrentLimit))
        {
            result.Add(NowCapability.ChargingCurrentLimit);
        }

        if (Reported(VehicleCapability.PreCleaning))
        {
            result.Add(NowCapability.PreCleaning);
        }

        if (Reported(VehicleCapability.Windows))
        {
            result.Add(NowCapability.Windows);
        }

        if (Reported(VehicleCapability.HonkAndFlash))
        {
            result.Add(NowCapability.HonkAndFlash);
        }

        return result;
    }

    private ToggleSwitch Toggle(string name, PreferenceDescriptor<bool> descriptor, Action? onChanged = null)
    {
        var toggle = new ToggleSwitch { IsOn = preferences.Get(descriptor) };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) =>
        {
            preferences.Set(descriptor, toggle.IsOn);
            onChanged?.Invoke();
            Saved?.Invoke();
        };
        return toggle;
    }

    private static ComboBox Choice<TValue>(
        string name, IReadOnlyList<(string Label, TValue Value)> options, TValue current, Action<TValue> save)
        where TValue : notnull
    {
        var combo = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(combo, name);
        var index = 0;
        for (var item = 0; item < options.Count; item++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[item].Label, Tag = options[item].Value });
            if (EqualityComparer<TValue>.Default.Equals(options[item].Value, current))
            {
                index = item;
            }
        }

        combo.SelectedIndex = combo.Items.Count == 0 ? -1 : index;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: TValue value })
            {
                save(value);
            }
        };
        return combo;
    }

    /// <summary>
    /// A short enumeration as underlined text choices: the chosen value carries the 2px ink underline,
    /// and the set sits at the row's trailing edge. Each choice is a radio, so arrow keys move through it.
    /// </summary>
    private static StackPanel UnderlinedChoice<TValue>(
        string name, IReadOnlyList<(string Label, TValue Value)> options, TValue current, Action<TValue> save)
        where TValue : notnull
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 20,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetName(panel, name);
        var group = "HisingenChoice" + Guid.NewGuid().ToString("N");
        foreach (var option in options)
        {
            var radio = new RadioButton
            {
                Content = option.Label,
                GroupName = group,
                Tag = option.Value,
                IsChecked = EqualityComparer<TValue>.Default.Equals(option.Value, current)
            };
            if (Res("HisUnderlinedChoiceStyle") is { } style)
            {
                radio.Style = style;
            }

            AutomationProperties.SetName(radio, option.Label);
            radio.Checked += (_, _) =>
            {
                if (radio.Tag is TValue value)
                {
                    save(value);
                }
            };
            panel.Children.Add(radio);
        }

        return panel;
    }

    /// <summary>Each <see cref="Row"/> sits in its own band with a hairline beneath it.</summary>
    private static StackPanel Rows(params UIElement[] rows)
    {
        var panel = new StackPanel { Spacing = 0 };
        foreach (var row in rows)
        {
            if (row is Grid)
            {
                panel.Children.Add(new Border { Padding = new Thickness(0, 14, 0, 14), Child = row });
                panel.Children.Add(new Rectangle { Style = Res("HisHairline") });
            }
            else
            {
                panel.Children.Add(row);
            }
        }

        return panel;
    }

    private static Grid Row(string label, FrameworkElement control, string? note = null)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        Apply(name, Res("HisBodyTextStyle"));
        text.Children.Add(name);
        if (note is not null)
        {
            var detail = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap };
            Apply(detail, Res("HisLabelTextStyle"), muted: true);
            text.Children.Add(detail);
        }

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    private static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 4 };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    private static TextBlock ErrorText(string text)
    {
        var block = new TextBlock { Text = text, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        Apply(block, Res("HisLabelTextStyle"));
        return block;
    }

    private static void Apply(TextBlock block, Style? style, bool muted = false)
    {
        if (style is not null)
        {
            block.Style = style;
        }

        if (muted
            && Application.Current.Resources.TryGetValue("HisingenMutedBrush", out var brush)
            && brush is Brush mutedBrush)
        {
            block.Foreground = mutedBrush;
        }
    }

    private static Style? Res(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private static string Loc(string key, string fallback, params object[] arguments)
    {
        var text = SettingsPage.Text(key, fallback);
        return arguments.Length == 0
            ? text
            : string.Format(CultureInfo.CurrentCulture, text, arguments);
    }
}
