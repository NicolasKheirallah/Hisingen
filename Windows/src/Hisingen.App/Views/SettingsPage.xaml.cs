using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App.Views;

public sealed partial class SettingsPage : UserControl
{
    private const string AccountStableId = "account";
    private const string BackupStableId = "backup";
    private const string UpdatesStableId = "updates";
    private const int DetailFirstTabIndex = 3;

    private readonly SettingsViewModel viewModel;
    private readonly PreferencesStore preferences;
    private readonly SettingsPanelBuilder panelBuilder;
    private readonly SettingsServiceContext serviceContext;
    private bool syncingList;
    private bool resetDialogOpen;
    private TextBlock? transferStatus;
    private readonly List<IDisposable> localSections = [];
    private readonly Dictionary<string, FrameworkElement> anchors = new(StringComparer.Ordinal);
    private Border? diagnosticsContent;

    public event EventHandler<string>? SignInRequested;

    public SettingsPage()
        : this(CreateDefaultStore(), launchAtLogin: null)
    {
    }

    public SettingsPage(PreferencesStore preferences)
        : this(preferences, launchAtLogin: null)
    {
    }

    /// <summary>
    /// The store is the one the host opened; it is passed to every settings control. The launch-at-login
    /// controller is optional: without it that switch is disabled and explains why.
    /// </summary>
    public SettingsPage(PreferencesStore preferences, LaunchAtLoginController? launchAtLogin)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        InitializeComponent();

        SearchBox.PlaceholderText = Text("SettingsSearchField.PlaceholderText", "Search settings");
        AutomationProperties.SetName(
            SearchBox, Text("SettingsSearchField.AutomationProperties.Name", "Search settings"));
        AutomationProperties.SetHelpText(
            SearchBox,
            Text("SettingsSearchField.AutomationProperties.HelpText",
                "Type to filter the destinations below"));
        AutomationProperties.SetName(
            DestinationList,
            Text("SettingsDestinationList.AutomationProperties.Name", "Settings destinations"));
        AutomationProperties.SetName(
            CompactDestinationPicker,
            Text("SettingsDestinationList.AutomationProperties.Name", "Settings destinations"));
        AutomationProperties.SetHelpText(
            DestinationList,
            Text("SettingsDestinationList.AutomationProperties.HelpText",
                "Choose a destination to see its details"));
        AutomationProperties.SetHelpText(
            CompactDestinationPicker,
            Text("SettingsDestinationList.AutomationProperties.HelpText",
                "Choose a destination to see its details"));
        AutomationProperties.SetName(
            SelectedDetailCard,
            Text("SettingsDetailCard.AutomationProperties.Name", "Selected setting details"));
        AutomationProperties.SetHelpText(
            SelectedDetailCard,
            Text("SettingsDetailCard.AutomationProperties.HelpText",
                "The destination shown in the sidebar"));
        AutomationProperties.SetHelpText(
            ResetButton,
            Text("SettingsResetButton.AutomationProperties.HelpText",
                "Reset transferable preferences only"));

        this.preferences = preferences;
        serviceContext = new SettingsServiceContext();
        panelBuilder = new SettingsPanelBuilder(
            preferences, () => WindowHandle, launchAtLogin, serviceContext);
        panelBuilder.Changed += () =>
        {
            RebuildDestinationPanel();
            PreferencesChanged?.Invoke();
        };
        panelBuilder.Saved += () => PreferencesChanged?.Invoke();
        ForwardSectionEvents();
        viewModel = new SettingsViewModel(EnabledFeatures);
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        BindGroups();
        RebuildDestinationPanel();

        var focusSearch = new KeyboardAccelerator
        {
            Key = VirtualKey.F,
            Modifiers = VirtualKeyModifiers.Control
        };
        focusSearch.Invoked += (_, args) =>
        {
            SearchBox.Focus(FocusState.Programmatic);
            args.Handled = true;
        };
        KeyboardAccelerators.Add(focusSearch);
        var quickSearch = new KeyboardAccelerator { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        quickSearch.Invoked += (_, args) =>
        {
            SearchBox.Focus(FocusState.Programmatic);
            args.Handled = true;
        };
        KeyboardAccelerators.Add(quickSearch);
    }

    /// <summary>
    /// The window handle that file pickers need. The host sets it once the window exists:
    /// <c>settingsPage.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);</c>
    /// Export and import show no picker until it is set.
    /// </summary>
    public nint WindowHandle { get; set; }

    /// <summary>Raised after a value is stored that the host applies while running.</summary>
    public event Action? PreferencesChanged;
    public event Action? VehicleDataEnabled;

    /// <summary>
    /// Host-owned state for the service-backed sections. Set accounts, cars, Home Assistant and
    /// statistics here, then call <see cref="RefreshServices"/>. Empty collections render as an
    /// honest unavailable state, never as an empty successful result.
    /// </summary>
    public SettingsServiceContext ServiceContext => serviceContext;

    public DiagnosticsSnapshot? DiagnosticsSnapshot
    {
        set
        {
            panelBuilder.DiagnosticsSnapshot = value;
            if (diagnosticsContent is { } content)
            {
                content.Child = panelBuilder.Build("diagnostics");
                ApplyAccessibility(content, int.MaxValue - 32);
            }
        }
    }

    public Func<IReadOnlyList<HotkeyApplyResult>>? ApplyHotkeys
    {
        set => panelBuilder.ApplyHotkeys = value;
    }

    public void RefreshServices()
    {
        serviceContext.Refresh();
        RebuildDestinationPanel();
    }

    public event EventHandler<AccountActionArgs>? AccountActionRequested;

    public event EventHandler<HomeAssistantRequestArgs>? HomeAssistantRequested;

    public event EventHandler<HomeAssistantPairArgs>? HomeAssistantPairRequested;

    public event EventHandler<GridCarbonKeyArgs>? GridKeyRequested;

    public event EventHandler<ProviderSetupArgs>? ProviderRequested;

    public event EventHandler<AutomationRunArgs>? AutomationRunRequested;

    public event EventHandler<NotificationTestArgs>? NotificationTestRequested;

    public event EventHandler<Hisingen.Persistence.Refresh.FleetVehicle>? VehicleSwitchRequested;

    public event EventHandler<Hisingen.Persistence.Refresh.FleetVehicle>? VehicleReconnectRequested;

    public event EventHandler<DataWipeArgs>? DataWipeRequested;

    public event EventHandler<HistoryExportArgs>? HistoryExportRequested;

    /// <summary>Ask the host to check the signed release feed. No updater exists in this build, so
    /// the host reports an honest unavailable state rather than inventing a version.</summary>
    public event EventHandler<UpdateCheckArgs>? UpdateCheckRequested;

    public event Action? FloatingAutoShowChanged;

    private void ForwardSectionEvents()
    {
        panelBuilder.HomeAssistantRequested += (_, args) => HomeAssistantRequested?.Invoke(this, args);
        panelBuilder.HomeAssistantPairRequested += (_, args) => HomeAssistantPairRequested?.Invoke(this, args);
        panelBuilder.GridKeyRequested += (_, args) => GridKeyRequested?.Invoke(this, args);
        panelBuilder.ProviderRequested += (_, args) => ProviderRequested?.Invoke(this, args);
        panelBuilder.AutomationRunRequested += (_, args) => AutomationRunRequested?.Invoke(this, args);
        panelBuilder.NotificationTestRequested += (_, args) => NotificationTestRequested?.Invoke(this, args);
        panelBuilder.VehicleSwitchRequested += (_, vehicle) => VehicleSwitchRequested?.Invoke(this, vehicle);
        panelBuilder.VehicleReconnectRequested += (_, vehicle) => VehicleReconnectRequested?.Invoke(this, vehicle);
        panelBuilder.DataWipeRequested += (_, args) => DataWipeRequested?.Invoke(this, args);
        panelBuilder.HistoryExportRequested += (_, args) => HistoryExportRequested?.Invoke(this, args);
        panelBuilder.FloatingAutoShowChanged += () => FloatingAutoShowChanged?.Invoke();
    }

    /// <summary>The log offered for export on the Privacy destination.</summary>
    public Hisingen.Persistence.Diagnostics.FileLog? Diagnostics
    {
        set
        {
            if (panelBuilder is { } builder)
            {
                builder.Diagnostics = value;
            }
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.Groups))
        {
            BindGroups();
        }
        else if (e.PropertyName == nameof(SettingsViewModel.SectionId))
        {
            RebuildDestinationPanel();
        }
    }

    private void RebuildDestinationPanel()
    {
        diagnosticsContent = null;
        foreach (var section in localSections)
        {
            section.Dispose();
        }

        localSections.Clear();
        panelBuilder.DisposeActiveSections();
        DestinationPanel.Children.Clear();
        anchors.Clear();
        transferStatus = null;

        var current = SettingsNavigation.FindSection(viewModel.SectionId);
        if (current.Id == SettingsPageId.Accounts && BuildSelectedVehicle() is { } selector)
        {
            DestinationPanel.Children.Add(Panel(selector));
        }

        foreach (var destination in current.Destinations.Where(destination => destination.AliasTarget is null))
        {
            AddDestination(destination.Id);
        }

        ApplyAccessibility(DestinationPanel, DetailFirstTabIndex);
    }

    private void AddDestination(string id)
    {
        var destination = SettingsCatalog.Find(id);
        if (destination is null || !SettingsNavigation.CanShow(destination, EnabledFeatures))
        {
            return;
        }

        UIElement? content = id switch
        {
            AccountStableId => AccountPanel(),
            BackupStableId => TransferPanel(),
            UpdatesStableId => UpdatesPanel(),
            "remoteFeatures" => SignedIn ? RemoteControlsPanel() : SignInNote(),
            "vehicleData" => SignedIn ? VehicleDataPanel() : SignInNote(),
            SettingsCatalog.VehicleCapabilitiesId or "vehicleReferences" when !SignedIn => SignInNote(),
            "diagnostics" => diagnosticsContent = new Border { Child = panelBuilder.Build(id) },
            _ => panelBuilder.Build(id)
        };

        if (content is null)
        {
            return;
        }

        var heading = PageSectionHeading(SettingsNavigation.Label(destination));
        AutomationProperties.SetAutomationId(heading, id);
        if (id is "vehicleReferences" or "vehicleData" or SettingsCatalog.VehicleCapabilitiesId)
        {
            var details = new Expander { Header = heading, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(details, id);
            anchors.Add(id, details);
            DestinationPanel.Children.Add(details);
            return;
        }

        anchors.Add(id, heading);
        if (id == "plannerSettings" && SettingsCatalog.Find("plannerAlerts") is { } alerts
            && SettingsNavigation.CanShow(alerts, EnabledFeatures))
        {
            var link = ActionButton(
                SettingsNavigation.Label(alerts),
                SettingsNavigation.Label(alerts));
            link.Click += (_, _) => SelectDestination("plannerAlerts");
            DestinationPanel.Children.Add(Panel(heading, content, link));
            return;
        }

        DestinationPanel.Children.Add(Panel(heading, content));
    }

    private UIElement? BuildSelectedVehicle()
    {
        var attached = serviceContext.Vehicles.Where(vehicle => !VehiclePreferenceStore.IsDetached(preferences, vehicle.Vin)).ToArray();
        if (!SignedIn || attached.Length == 0)
        {
            return null;
        }

        var caption = Text("Settings.Navigation.SelectedVehicle", "Vehicle");
        var selectedScope = serviceContext.SelectedScope?.Invoke();
        var redact = preferences.Get(PreferenceKeys.PrivacyRedactionEnabled);
        var choices = attached.Select(vehicle =>
        {
            var nickname = VehiclePreferenceStore.Nickname(preferences, vehicle.Vin);
            var label = string.IsNullOrWhiteSpace(nickname) ? vehicle.Label ?? vehicle.Vin : nickname;
            if (redact)
            {
                label = DiagnosticRedactor.RedactVins(label.Replace(vehicle.Vin, string.Empty, StringComparison.OrdinalIgnoreCase)).Trim();
            }

            return (string.IsNullOrWhiteSpace(label) ? Text("HomeChargerVehicleLabel.Text", "Vehicle") : label, vehicle.Scope);
        }).ToArray();
        var selector = SettingsUi.Choice(caption, choices, selectedScope ?? attached[0].Scope);
        selector.SelectedIndex = Array.FindIndex(attached, vehicle => vehicle.Scope == selectedScope);
        selector.PlaceholderText = Text("Settings.Navigation.SelectVehicle", "Vehicle");
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedIndex is var index && index >= 0 && index < attached.Length && attached[index].Scope != serviceContext.SelectedScope?.Invoke())
            {
                VehicleSwitchRequested?.Invoke(this, attached[index]);
            }
        };
        return SettingsUi.Row(caption, selector);
    }

    private static TextBlock PageSectionHeading(string title)
    {
        var heading = Label(title, "HisSectionHeadingTextStyle");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    private UIElement SignInNote() => Label(
        Text("Settings.Navigation.SignInRequired", "Sign in required"),
        "HisLabelTextStyle", muted: true);

    private UIElement AccountPanel()
    {
        var section = new AccountSection(serviceContext, preferences);
        localSections.Add(section);
        section.ActionRequested += (_, args) => AccountActionRequested?.Invoke(this, args);
        section.AddRequested += (_, _) => SignInRequested?.Invoke(this, AccountStableId);
        return section.Content;
    }

    private UIElement RemoteControlsPanel()
    {
        var section = new RemoteAuthorizationSection(serviceContext);
        localSections.Add(section);
        return Panel(RemoteFeaturesPanel(), section.Content);
    }

    internal void RefreshRemoteStatus()
    {
        serviceContext.RefreshRemoteStatus();
    }

    private UIElement RemoteFeaturesPanel()
    {
        var consent = new ToggleSwitch { IsOn = preferences.Get(PreferenceKeys.RemoteControlsConsent) };
        var consentName = Text("Settings.RemoteFeatures.Allow", "Allow remote commands");
        AutomationProperties.SetName(consent, consentName);
        var status = Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var authorize = ActionButton(
            Text("Settings.RemoteFeatures.Authorize", "Authorize account…"),
            Text("Settings.RemoteAuthorization.ReauthorizeHelp", "Authorize remote commands for the selected account."));
        var forceLogin = ActionButton(
            Text("Settings.RemoteAuthorization.ForceLogin", "Force fresh login…"),
            Text("Settings.RemoteAuthorization.ForceLoginHelp", "Ignore any remembered session when re-authorizing."));

        void SetAuthorizationAvailable(bool available)
        {
            authorize.IsEnabled = available;
            forceLogin.IsEnabled = available;
        }

        SetAuthorizationAvailable(consent.IsOn && serviceContext.SelectedScope?.Invoke() is not null);

        async Task AuthorizeAsync(SettingsAccountAction action)
        {
            if (!authorize.IsEnabled || !forceLogin.IsEnabled)
            {
                status.Text = Text(
                    "Settings.RemoteFeatures.Pending",
                    "A remote authorization is already pending. Finish or cancel it before trying again.");
                return;
            }

            if (serviceContext.SelectedScope?.Invoke() is not { } scope || AccountActionRequested is null)
            {
                status.Text = Text("Settings.RemoteFeatures.SelectCar", "Sign in and select a car to authorize remote commands.");
                return;
            }

            SetAuthorizationAvailable(false);
            consent.IsEnabled = false;
            status.Text = Text("SignInWaitingText.Text", "Finish sign-in in your browser");
            var completion = new TaskCompletionSource<SettingsActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            AccountActionRequested.Invoke(this, new AccountActionArgs
            {
                Action = action,
                Provider = scope.Provider,
                AccountId = scope.AccountId,
                Completion = completion
            });
            try
            {
                status.Text = (await SettingsUi.AwaitResult(
                    completion, message => status.Text = message)).Message;
                RefreshRemoteStatus();
            }
            finally
            {
                consent.IsEnabled = true;
                SetAuthorizationAvailable(consent.IsOn && serviceContext.SelectedScope?.Invoke() is not null);
            }
        }

        authorize.Click += async (_, _) => await AuthorizeAsync(SettingsAccountAction.Reauthorize);
        forceLogin.Click += async (_, _) => await AuthorizeAsync(SettingsAccountAction.ForceLogin);
        var reverting = false;
        consent.Toggled += async (_, _) =>
        {
            if (reverting)
            {
                return;
            }

            var requested = consent.IsOn;
            consent.IsEnabled = false;
            var granted = requested && await ConfirmRemoteCommandsAsync()
                && consent.IsOn;
            preferences.Set(PreferenceKeys.RemoteControlsConsent, granted);
            if (consent.IsOn != granted)
            {
                reverting = true;
                consent.IsOn = granted;
                reverting = false;
            }

            consent.IsEnabled = true;
            SetAuthorizationAvailable(granted && serviceContext.SelectedScope?.Invoke() is not null);
            status.Text = string.Empty;
            PreferencesChanged?.Invoke();
            RefreshRemoteStatus();
        };

        return Panel(
            Row(consentName, consent,
                Text("Settings.RemoteFeatures.AllowNote",
                    "Allow commands on this PC, then authorize the selected account. Available controls depend on what the car supports.")),
            SettingsUi.Stack(authorize, forceLogin),
            status);
    }

    /// <summary>One switch for each kind of data the app may request from the car service.</summary>
    private UIElement VehicleDataPanel()
    {
        var chosen = new HashSet<string>(
            preferences.Get(PreferenceKeys.EnabledDataFeatures), StringComparer.Ordinal);
        var switches = new List<(string Id, ToggleSwitch Switch)>();
        var applyingAll = false;
        void SaveChoices(bool added)
        {
            preferences.Set(PreferenceKeys.EnabledDataFeatures, chosen.ToArray());
            PreferencesChanged?.Invoke();
            if (added)
            {
                VehicleDataEnabled?.Invoke();
            }
        }
        var rows = new List<UIElement>
        {
            Label(Text("Settings.VehicleData.Note",
                "Hisingen requests only what is switched on. Changes apply at the next refresh."),
                "HisLabelTextStyle", muted: true)
        };
        var all = ActionButton(
            Text("Settings.VehicleData.All", "Turn on all"),
            Text("Settings.VehicleData.AllHelp", "Request every kind of vehicle data."));
        all.Click += (_, _) =>
        {
            var added = false;
            applyingAll = true;
            foreach (var item in switches)
            {
                added |= chosen.Add(item.Id);
                item.Switch.IsOn = true;
            }
            applyingAll = false;
            if (added)
            {
                SaveChoices(added: true);
            }
        };
        rows.Add(all);
        foreach (var (feature, key, name, note) in VehicleDataChoices)
        {
            var id = AppFeatures.Id(feature);
            var title = Text("Settings.VehicleData." + key, name);
            var toggle = new ToggleSwitch { IsOn = chosen.Contains(id) };
            AutomationProperties.SetName(toggle, title);
            toggle.Toggled += (_, _) =>
            {
                if (applyingAll)
                {
                    return;
                }

                if (toggle.IsOn)
                {
                    chosen.Add(id);
                }
                else
                {
                    chosen.Remove(id);
                }

                SaveChoices(toggle.IsOn);
            };
            switches.Add((id, toggle));
            rows.Add(Row(title, toggle, Text("Settings.VehicleData." + key + "Note", note)));
        }

        return Panel([.. rows]);
    }

    private static readonly (AppFeature Feature, string Key, string Name, string Note)[] VehicleDataChoices =
    [
        (AppFeature.VehicleIdentity, "Identity",
            Text("Settings.VehicleData.Identity", "Car details"),
            Text("Settings.VehicleData.IdentityNote", "Equipment, market and factory record.")),
        (AppFeature.VehicleImage, "Image",
            Text("Settings.VehicleData.Image", "Car picture"),
            Text("Settings.VehicleData.ImageNote", "Studio images of this car.")),
        (AppFeature.ChargingDetails, "Charging",
            Text("Settings.VehicleData.Charging", "Charging"),
            Text("Settings.VehicleData.ChargingNote", "Battery, range, charger and limits.")),
        (AppFeature.ExteriorStatus, "Exterior",
            Text("Settings.VehicleData.Exterior", "Doors and windows"),
            Text("Settings.VehicleData.ExteriorNote", "Locks and openings.")),
        (AppFeature.TyreAndWarnings, "Tyres",
            Text("Settings.VehicleData.Tyres", "Tyres and warnings"),
            Text("Settings.VehicleData.TyresNote", "Tyre, fluid and lamp warnings.")),
        (AppFeature.VehicleHealth, "Health",
            Text("Settings.VehicleData.Health", "Vehicle health"),
            Text("Settings.VehicleData.HealthNote", "Service detail.")),
        (AppFeature.ClimateStatus, "Climate",
            Text("Settings.VehicleData.Climate", "Climate"),
            Text("Settings.VehicleData.ClimateNote", "Climate state and climate timers.")),
        (AppFeature.ChargingSchedule, "Schedules",
            Text("Settings.VehicleData.Schedules", "Charging schedules"),
            Text("Settings.VehicleData.SchedulesNote", "Charge timers and departures.")),
        (AppFeature.ChargeLocations, "Locations",
            Text("Settings.VehicleData.Locations", "Charge locations"),
            Text("Settings.VehicleData.LocationsNote", "Places saved in the car.")),
        (AppFeature.TripMeters, "Trips",
            Text("Settings.VehicleData.Trips", "Trip meters"),
            Text("Settings.VehicleData.TripsNote", "Odometer, trip distances and speeds.")),
        (AppFeature.ConnectivityDiagnostics, "Connectivity",
            Text("Settings.VehicleData.Connectivity", "Connectivity"),
            Text("Settings.VehicleData.ConnectivityNote", "Network and signal.")),
        (AppFeature.AirQuality, "Air",
            Text("Settings.VehicleData.Air", "Air quality"),
            Text("Settings.VehicleData.AirNote", "Cabin and outside particles.")),
        (AppFeature.SoftwareUpdates, "Software",
            Text("Settings.VehicleData.Software", "Software"),
            Text("Settings.VehicleData.SoftwareNote", "Version and update state.")),
        (AppFeature.BatteryDiagnostics, "Battery",
            Text("Settings.VehicleData.Battery", "Battery diagnostics"),
            Text("Settings.VehicleData.BatteryNote", "Capacity and battery detail.")),
        (AppFeature.VehicleLocation, "Parking",
            Text("Settings.VehicleData.Parking", "Parking location"),
            Text("Settings.VehicleData.ParkingNote", "Where the car last reported being.")),
        (AppFeature.VehicleWeather, "Weather",
            Text("Settings.VehicleData.Weather", "Weather"),
            Text("Settings.VehicleData.WeatherNote", "Weather reported for the car."))
    ];

    private async Task<bool> ConfirmRemoteCommandsAsync()
    {
        if (XamlRoot is null)
        {
            return false;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = Text("Settings.RemoteFeatures.ConfirmTitle", "Enable remote controls?"),
                Content = new TextBlock
                {
                    Text = Text("Settings.RemoteFeatures.ConfirmBody",
                        "Remote features can change charging, climate, locks, windows, and vehicle software. Each command still requires an explicit action."),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = Text("Settings.RemoteFeatures.Confirm", "Enable Remote Controls"),
                CloseButtonText = Text("Settings.RemoteFeatures.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception exception)
        {
            // A second dialog cannot open; no answer means no consent.
            StartupLog.Write("remote-consent", exception);
            return false;
        }
    }

    private UIElement UpdatesPanel()
    {
        if (!serviceContext.UpdateCheckAvailable)
        {
            return Panel(Label(Text("Settings.Updates.NoChannel",
                "Install Hisingen through its App Installer update channel to check for updates here."), "HisBodyTextStyle"));
        }

        var status = Label(string.Empty, "HisLabelTextStyle", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var check = ActionButton(
            Text("Settings.Updates.CheckNow", "Check now…"),
            Text("Settings.Updates.CheckNowHelp", "Ask the host to check the signed release feed."));
        check.Click += async (_, _) =>
        {
            if (UpdateCheckRequested is null)
            {
                status.Text = Text("Settings.Updates.Unavailable",
                    "No updater is available in this Windows build.");
                return;
            }

            var completion = new TaskCompletionSource<SettingsActionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            UpdateCheckRequested.Invoke(this, new UpdateCheckArgs { Completion = completion });
            check.IsEnabled = false;
            status.Text = Text("Settings.Updates.Checking", "Checking for updates…");
            try
            {
                status.Text = (await SettingsUi.AwaitResult(
                    completion, message => status.Text = message)).Message;
            }
            finally
            {
                check.IsEnabled = true;
            }
        };

        return Panel(check, status);
    }

    /// <summary>
    /// Export and import share the same transferable-key list as reset and the count in its
    /// confirmation. Unknown keys are skipped; a consent, identity or credential key refuses the
    /// archive whole.
    /// </summary>
    private UIElement TransferPanel()
    {
        var export = ActionButton(
            Text("Settings.Backup.Export", "Export settings…"),
            Text("Settings.Backup.ExportHelp", "Save transferable preferences to a JSON file."));
        export.Click += async (_, _) => await ExportAsync();

        var import = ActionButton(
            Text("Settings.Backup.Import", "Import settings…"),
            Text("Settings.Backup.ImportHelp", "Apply transferable preferences from a JSON file."));
        import.Click += async (_, _) => await ImportAsync();

        var status = Label(string.Empty, "HisBodyTextStyle");
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        transferStatus = status;

        return Panel(
            Row(
                Text("Settings.Backup.Export", "Export settings…"), export,
                Text("Settings.Backup.Note",
                    "Includes display, unit, notification and update settings. Accounts, consent and credentials are never included.")),
            Row(
                Text("Settings.Backup.Import", "Import settings…"), import,
                Text("Settings.Backup.ImportNote", "Replaces the transferable settings in the file.")),
            status);
    }

    private async Task ExportAsync()
    {
        if (WindowHandle == 0)
        {
            SetTransferStatus(Text(
                "Settings.Backup.NoWindow", "A window is needed before a file can be chosen."));
            return;
        }

        try
        {
            var picker = new FileSavePicker { SuggestedFileName = "hisingen-settings" };
            picker.FileTypeChoices.Add(
                Text("Settings.Backup.FileType", "Hisingen settings"), new List<string> { ".json" });
            InitializeWithWindow.Initialize(picker, WindowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var (archive, count) = await Task.Run(() =>
            {
                var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(preferences.ExportTransferable())
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
                var transferable = stored
                    .Where(entry => SettingsResetScope.IsResettable(entry.Key))
                    .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                return (SettingsTransfer.Export(transferable), transferable.Count);
            });
            await FileIO.WriteTextAsync(file, archive);
            SetTransferStatus(string.Format(
                CultureInfo.CurrentCulture,
                Text("Settings.Backup.ExportedCount", "Exported {0} settings."),
                count));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SetTransferStatus(Text("Settings.Backup.ExportFailed", "Settings could not be exported."));
        }
    }

    private async Task ImportAsync()
    {
        if (WindowHandle == 0)
        {
            SetTransferStatus(Text(
                "Settings.Backup.NoWindow", "A window is needed before a file can be chosen."));
            return;
        }

        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(picker, WindowHandle);
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            if ((await file.GetBasicPropertiesAsync()).Size > SettingsTransfer.MaximumArchiveBytes)
            {
                SetTransferStatus(Text(
                    "Settings.Backup.TooLarge",
                    "That file is too large. Nothing changed."));
                return;
            }

            if (!await ConfirmImportAsync())
            {
                return;
            }

            var archive = await FileIO.ReadTextAsync(file);
            await Task.Run(() =>
            {
                var migrated = SettingsTransfer.Import(TransferableArchive(archive));
                preferences.ImportTransferable(JsonSerializer.Serialize(migrated));
            });
            RebuildDestinationPanel();
            SetTransferStatus(Text("Settings.Backup.Imported", "Settings imported."));
        }
        catch (InvalidDataException)
        {
            SetTransferStatus(Text(
                "Settings.Backup.ImportFailed",
                "That file is not a valid Hisingen settings file. Nothing changed."));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetTransferStatus(Text("Settings.Backup.ReadFailed", "The file could not be read."));
        }
    }

    private async Task<bool> ConfirmImportAsync()
    {
        if (XamlRoot is null || resetDialogOpen)
        {
            return false;
        }

        resetDialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Text("Settings.Backup.ImportTitle", "Import settings?"),
                Content = Text(
                    "Settings.Backup.ImportConfirm",
                    "This replaces transferable preferences on this machine. Accounts, consent and credentials are never imported."),
                PrimaryButtonText = Text("Settings.Backup.Import", "Import settings…"),
                CloseButtonText = Text("Settings.Common.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-import-confirm", exception);
            return false;
        }
        finally
        {
            resetDialogOpen = false;
        }
    }

    /// <summary>
    /// Skips keys this build does not know or must not adopt (consent, identity, automation), and
    /// refuses a credential-shaped key. The kept keys are exactly the ones reset, export and the
    /// confirmation count use.
    /// </summary>
    private static string TransferableArchive(string archive)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(archive);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The settings archive is not valid JSON.", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The settings archive must be a JSON object.");
            }

            var kept = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (CredentialKeyDetector.IsCredentialKey(property.Name))
                {
                    throw new InvalidDataException(
                        "The settings archive contains a credential key.");
                }

                if (SettingsResetPolicy.IsProtected(property.Name))
                {
                    continue;
                }

                if (SettingsResetScope.IsResettable(property.Name))
                {
                    kept[property.Name] = property.Value.Clone();
                }
            }

            return JsonSerializer.Serialize(kept);
        }
    }

    private void SetTransferStatus(string text)
    {
        if (transferStatus is null)
        {
            return;
        }

        transferStatus.Text = text;
        transferStatus.Visibility = Visibility.Visible;
    }

    private UIElement ToggleRow(string label, PreferenceDescriptor<bool> descriptor, string note)
    {
        var toggle = new ToggleSwitch { IsOn = preferences.Get(descriptor) };
        AutomationProperties.SetName(toggle, label);
        AutomationProperties.SetHelpText(toggle, note);
        toggle.Toggled += (_, _) => preferences.Set(descriptor, toggle.IsOn);
        return Row(label, toggle, note);
    }

    private static Grid Row(string label, FrameworkElement control, string? note = null)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(label, "HisBodyTextStyle"));
        if (note is not null)
        {
            text.Children.Add(Label(note, "HisLabelTextStyle", muted: true));
        }

        // The label takes the free width; the control sits at the trailing edge.
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>
    /// Settings rows: each row sits in its own band with a hairline beneath it. Other content
    /// (a failure line, a notice) is added as it is.
    /// </summary>
    private static StackPanel Panel(params UIElement[] rows)
    {
        var panel = new StackPanel { Spacing = 0 };
        foreach (var row in rows)
        {
            if (row is Grid)
            {
                panel.Children.Add(new Border { Padding = new Thickness(0, 14, 0, 14), Child = row });
                panel.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Style = StyleResource("HisHairline") });
            }
            else
            {
                panel.Children.Add(row);
            }
        }

        return panel;
    }

    private static TextBlock Label(string text, string styleKey, bool muted = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (StyleResource(styleKey) is { } style)
        {
            block.Style = style;
        }

        if (muted
            && Application.Current.Resources.TryGetValue("HisingenMutedBrush", out var brush)
            && brush is Brush mutedBrush)
        {
            block.Foreground = mutedBrush;
        }

        return block;
    }

    private static Button ActionButton(string caption, string help)
    {
        var button = new Button { Content = caption, Style = StyleResource("HisOutlinedButtonStyle") };
        AutomationProperties.SetName(button, caption);
        AutomationProperties.SetHelpText(button, help);
        return button;
    }

    private static Style? StyleResource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    /// <summary>
    /// The builder's controls are named but not ordered for keyboard use. Give every interactive
    /// control a tab stop and a Narrator name and help fallback without overwriting supplied copy.
    /// </summary>
    private static void ApplyAccessibility(UIElement root, int firstTabIndex)
    {
        var tabIndex = firstTabIndex;
        Walk(root);

        void Walk(DependencyObject node)
        {
            if (node is Control control && IsInteractive(control))
            {
                control.TabIndex = tabIndex++;
                if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)))
                {
                    AutomationProperties.SetName(control, DefaultName(control));
                }

                if (string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(control)))
                {
                    AutomationProperties.SetHelpText(control, DefaultHelp(control));
                }
            }

            var children = VisualTreeHelper.GetChildrenCount(node);
            for (var index = 0; index < children; index++)
            {
                if (VisualTreeHelper.GetChild(node, index) is { } child)
                {
                    Walk(child);
                }
            }
        }
    }

    private static bool IsInteractive(DependencyObject node) => node is Button or ComboBox or ToggleSwitch
        or TextBox or PasswordBox or CheckBox or RadioButton or Slider or HyperlinkButton
        or ListViewItem or AutoSuggestBox or DatePicker or TimePicker;

    private static string DefaultName(Control control) => control switch
    {
        ToggleSwitch => Text("Settings.Accessibility.SwitchName", "On or off"),
        ComboBox => Text("Settings.Accessibility.ChoiceName", "Available choices"),
        TextBox or PasswordBox => Text("Settings.Accessibility.TextName", "Text value"),
        Button => Text("Settings.Accessibility.ActionName", "Action"),
        _ => Text("Settings.Accessibility.ControlName", "Setting")
    };

    private static string DefaultHelp(Control control) => control switch
    {
        ToggleSwitch => Text("Settings.Accessibility.SwitchHelp", "Turn this setting on or off"),
        ComboBox => Text("Settings.Accessibility.ChoiceHelp", "Choose one of the available values"),
        TextBox or PasswordBox => Text("Settings.Accessibility.TextHelp", "Enter a value"),
        Button => Text("Settings.Accessibility.ActionHelp", "Activate this action"),
        _ => Text("Settings.Accessibility.ControlHelp", "Change this setting")
    };

    /// <summary>Headers come from the grouping, so they can never be selected or focused.</summary>
    private void BindGroups()
    {
        syncingList = true;
        try
        {
            DestinationList.ItemsSource = new CollectionViewSource
            {
                IsSourceGrouped = true,
                Source = viewModel.Groups
            }.View;
            CompactDestinationPicker.ItemsSource = viewModel.Groups
                .SelectMany(group => group)
                .ToArray();
            SyncSelection();
        }
        finally
        {
            syncingList = false;
        }
    }

    private void SyncSelection()
    {
        var wasSyncing = syncingList;
        syncingList = true;
        try
        {
            if (viewModel.SelectedRow is { } row)
            {
                if (!ReferenceEquals(DestinationList.SelectedItem, row))
                {
                    DestinationList.SelectedItem = row;
                }

                if (!ReferenceEquals(CompactDestinationPicker.SelectedItem, row))
                {
                    CompactDestinationPicker.SelectedItem = row;
                }
            }
            else
            {
                if (DestinationList.SelectedItem is not null)
                {
                    DestinationList.SelectedItem = null;
                }

                if (CompactDestinationPicker.SelectedItem is not null)
                {
                    CompactDestinationPicker.SelectedItem = null;
                }
            }
        }
        finally
        {
            syncingList = wasSyncing;
        }
    }

    /// <summary>Static fallbacks keep the page readable until the resource dictionaries ship.</summary>
    internal static string Text(string key, string? fallback = null) =>
        AppStrings.Find(key) ?? fallback ?? string.Empty;

    public static readonly DependencyProperty SignedInProperty = DependencyProperty.Register(
        nameof(SignedIn), typeof(bool), typeof(SettingsPage), new PropertyMetadata(false, OnContextChanged));

    public static readonly DependencyProperty EnabledFeaturesProperty = DependencyProperty.Register(
        nameof(EnabledFeatures), typeof(IReadOnlySet<string>), typeof(SettingsPage),
        new PropertyMetadata(null, OnContextChanged));

    /// <summary>Host-supplied account and feature state gates the visible destination index.</summary>
    public bool SignedIn
    {
        get => (bool)GetValue(SignedInProperty);
        set => SetValue(SignedInProperty, value);
    }

    public IReadOnlySet<string> EnabledFeatures
    {
        get => (IReadOnlySet<string>?)GetValue(EnabledFeaturesProperty) ?? SettingsViewModel.NoFeatures;
        set => SetValue(EnabledFeaturesProperty, value);
    }

    private static void OnContextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        (sender as SettingsPage)?.ApplyContext();
    }

    private void ApplyContext()
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.SetFeatures(EnabledFeatures);
        RebuildDestinationPanel();
    }

    public void SelectDestination(string stableId)
    {
        if (SettingsNavigation.Resolve(stableId) is { } row)
        {
            OpenSettingsRow(row);
        }
    }

    private void OpenSettingsRow(SettingsRow row)
    {
        if (viewModel.IsSearching)
        {
            SearchBox.Text = string.Empty;
            viewModel.Search(string.Empty);
        }

        var previousSection = viewModel.SectionId;
        viewModel.SelectSection(row.SectionId);
        SyncSelection();

        if (previousSection != row.SectionId || row.TargetId is null)
        {
            DetailScroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        if (row.TargetId is { } id && anchors.GetValueOrDefault(id) is { } target)
        {
            if (target is Expander details)
            {
                details.IsExpanded = true;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (target.XamlRoot is not null && anchors.GetValueOrDefault(id) == target)
                {
                    target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                }
            });
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.ProgrammaticChange)
        {
            viewModel.Search(sender.Text);
        }
    }

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Text = string.Empty;
            viewModel.Search(string.Empty);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter && viewModel.FirstResult is { } result)
        {
            OpenSettingsRow(result);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Down && viewModel.FirstResult is { } first)
        {
            if (CompactDestinationPicker.Visibility == Visibility.Visible)
            {
                CompactDestinationPicker.SelectedItem = first;
                CompactDestinationPicker.Focus(FocusState.Keyboard);
            }
            else
            {
                DestinationList.ScrollIntoView(first);
                if (DestinationList.ContainerFromItem(first) is Control container)
                {
                    container.Focus(FocusState.Keyboard);
                }
                else
                {
                    DestinationList.Focus(FocusState.Keyboard);
                }
            }

            e.Handled = true;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingList || e.AddedItems.FirstOrDefault() is not SettingsRow row)
        {
            return;
        }

        if (row.TargetId is not null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(DestinationList.SelectedItem, row))
                {
                    OpenSettingsRow(row);
                }
            });
        }
        else
        {
            OpenSettingsRow(row);
        }
    }

    private void OnCompactNavigationSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingList || CompactDestinationPicker.SelectedItem is not SettingsRow row)
        {
            return;
        }

        OpenSettingsRow(row);
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (resetDialogOpen || !SettingsResetScope.HasTransferableKeys || XamlRoot is null)
        {
            return;
        }

        resetDialogOpen = true;
        try
        {
            var count = await Task.Run(() =>
                preferences.Keys(PreferenceScope.Global).Count(SettingsResetScope.IsResettable));
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = viewModel.ResetButtonName,
                Content = string.Format(
                    CultureInfo.CurrentCulture,
                    Text("SettingsResetPromptCount",
                        "Reset {0} transferable preferences? Accounts and consent are kept."),
                    count),
                PrimaryButtonText = viewModel.ResetConfirmName,
                CloseButtonText = viewModel.ResetCancelName,
                DefaultButton = ContentDialogButton.Close
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                viewModel.CancelReset();
                return;
            }

            viewModel.CompleteReset(await Task.Run(() => preferences.ResetTransferable()));
            RebuildDestinationPanel();
        }
        catch (Exception)
        {
            viewModel.FailReset();
        }
        finally
        {
            resetDialogOpen = false;
        }

        // Politely announce the outcome to screen readers once the notice is on screen.
        FrameworkElementAutomationPeer.CreatePeerForElement(ResetNoticeText)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static PreferencesStore CreateDefaultStore()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hisingen");
        Directory.CreateDirectory(directory);
        return new PreferencesStore(Path.Combine(directory, "preferences.sqlite3"));
    }
}
