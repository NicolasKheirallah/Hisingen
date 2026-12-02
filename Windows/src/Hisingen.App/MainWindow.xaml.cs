using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

/// <summary>
/// The expanded application window only. The tray popup is a separate CompactPanelWindow;
/// this window never resizes or relocates into a compact surface. The App owns both windows
/// and the shell controller that decides which one is visible.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly TrayIcon? trayIcon;
    private readonly OverlappedPresenter expandedPresenter = OverlappedPresenter.Create();
    private readonly SubclassProcedure trayRestartProcedure;
    private readonly PreferencesStore? preferences;
    // Smallest window in device-independent pixels. Narrower than the shell's minimum, the caption
    // buttons overlap the header's refresh and settings buttons.
    private const int MinimumWidthDip = ShellViewModel.MinimumWindowWidthDip;
    private const int MinimumHeightDip = 560;
    private const int WordmarkMinimumWidthDip = 520;
    private const uint WmGetMinMaxInfo = 0x0024;

    private readonly Dictionary<ViewSurface, SelectorBarItem> surfaceTabs = new();
    private readonly Dictionary<SelectorBarItem, UIElement> tabPages = new();
    private readonly ResourceDictionary themeBrushes = new();
    private ResourceLoader? trayResources;
    private string staticTrayTooltip = string.Empty;
    private bool suppressTabSelection;
    private SettingsPage? settingsPage;
    private AppearanceService? appearance;
    private WelcomePage.WelcomeViewModel? onboardingFlow;
    private WelcomePage? welcomePage;
    private SignInPage? signInPage;
    private bool onboardingActive;
    private bool appBrushesRegistered;
    private readonly TrayStatusTracker trayStatus = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? trayStatusTimer;
    private uint trayRestartMessage;
    private bool trayRestartHooked;
    private bool quitting;
    private bool panelHideAfterCloseNoted;

    // The last Now snapshot shown and the quick-control results it carries. A tap replaces its own
    // receipt; the Now page shows it in place of the control's state.
    private NowVehicleSnapshot? lastNowSnapshot;
    private readonly Dictionary<NowQuickControl, CommandMessage> controlReceipts = new();
    private readonly HashSet<NowQuickControl> sendingControls = new();
    private CommandMessage? noticeMessage;

    /// <summary>Words about one send. A receipt id lets a later snapshot settle them.</summary>
    private sealed record CommandMessage(string Text, string? ReceiptId = null, bool AwaitsProof = false);

    /// <summary>The host's answer for a filed receipt; null when it holds none.</summary>
    internal Func<string, CommandSettlement?>? SettlementOf { get; set; }

    // Onboarding choices. They sit beside PreferenceKeys rather than in it, and no transfer prefix
    // matches them, so remote-control consent never travels in a settings archive.
    private static readonly PreferenceDescriptor<string> OnboardingBrand = new(
        "onboarding_brand", "none",
        value => value is "polestar" or "volvo" ? value : "none");

    private static WelcomePage.VehicleBrandChoice BrandOf(string? wire) => wire switch
    {
        "polestar" => WelcomePage.VehicleBrandChoice.Polestar,
        "volvo" => WelcomePage.VehicleBrandChoice.Volvo,
        _ => WelcomePage.VehicleBrandChoice.None
    };

    private static string BrandWire(WelcomePage.VehicleBrandChoice brand) => brand switch
    {
        WelcomePage.VehicleBrandChoice.Polestar => "polestar",
        WelcomePage.VehicleBrandChoice.Volvo => "volvo",
        _ => "none"
    };

    private static WelcomePage.FeaturePresetChoice PresetOf(string? wire) => wire switch
    {
        "recommended" => WelcomePage.FeaturePresetChoice.Recommended,
        "safe" => WelcomePage.FeaturePresetChoice.Safe,
        "remote" => WelcomePage.FeaturePresetChoice.Remote,
        _ => WelcomePage.FeaturePresetChoice.None
    };

    private static string PresetWire(WelcomePage.FeaturePresetChoice preset) => preset switch
    {
        WelcomePage.FeaturePresetChoice.Recommended => "recommended",
        WelcomePage.FeaturePresetChoice.Safe => "safe",
        WelcomePage.FeaturePresetChoice.Remote => "remote",
        _ => "none"
    };

    public event Action? WindowActivated;
    public event Action? WindowDeactivated;

    /// <summary>Explorer recreated the tray icon; the host tears down the transient panel.</summary>
    internal event Action? ExplorerRestarted;

    /// <summary>Ctrl+R or F5. The host decides what a refresh means; nothing is fabricated here.</summary>
    internal event Action? RefreshRequested;

    /// <summary>Log's Refresh button. The host rereads its stores without fetching the car.</summary>
    internal event Action? HistoryRefreshRequested;

    /// <summary>A pasted callback completed a real sign-in; the host updates its account state.</summary>
    /// <summary>Raised with the provider, account and requested Polestar VIN of a completed sign-in.</summary>
    internal event Action<string, string, string?>? AccountSignedIn;

    /// <summary>The command client was authorized, so command gates can be recomputed.</summary>
    internal event Action? RemoteCommandsAuthorized;
    internal event Action<string>? NowCarSelected;
    internal event Action<TripHistoryScope, CommandResult, CommandRequest>? CommandCompleted;
    internal event Action<string>? DismissCommandReceipt;

    private readonly VolvoSignInHost? volvoSignIn;
    private string pendingAccountId = AccountSessions.DefaultAccountId;
    private string? pendingPolestarVin;

    /// <summary>Raised after Settings stores a value the host projects, such as consent.</summary>
    internal event Action? SettingsChanged;

    /// <summary>Raised when Settings changes the floating-panel auto-show preference.</summary>
    internal event Action? FloatingAutoShowChanged;

    /// <summary>Shows an actionable failure in the existing command notice area.</summary>
    internal void ShowFailureNotice(string stage, string message) =>
        ShowCommandNotice(new CommandMessage(message));

    private readonly LaunchAtLoginController? launchAtLogin;
    private readonly FileLog? diagnostics;

    internal void OpenSettings()
    {
        if (settingsPage is not null)
        {
            SelectSettings();
        }
    }

    private void OnSettingsPreferencesChanged()
    {
        ApplyAppearancePreference();
        ApplyTheme();
        SettingsChanged?.Invoke();
    }

    private void ApplyAppearancePreference()
    {
        if (appearance is { } service && preferences is { } store)
        {
            service.RequestedAppearance =
                ThemeSelectionMap.Appearance(store.Get(PreferenceKeys.AppearanceMode));
        }
    }

    /// <summary>Set by the host from the shell before pages are composed.</summary>
    internal bool ReducedMotion { get; set; }

    /// <summary>The tray icon is bound to this window's HWND; the App wires its events to the controller.</summary>
    internal TrayIcon? Tray => trayIcon;

    private readonly SignInCoordinator? signIn;
    private readonly InteractiveSignInHost? interactiveSignIn;
    private readonly InteractiveSignInHost? remoteSignIn;
    private readonly VehicleSessionHost? session;
    private CommandRouter? commandRouter;
    private IOwnerVerifier? ownerVerifier;
    private IProviderCommandSink? commandSink;
    private VehicleHistoryStore? historyStore;
    private readonly IUriLauncher uriLauncher = new SystemUriLauncher();
    private readonly SemaphoreSlim commandDispatchGate = new(1, 1);
    private static string SignInReason(string key, string fallback) => key;
    private SignInBrowserWindow? signInBrowser;
    private bool remoteAuthorizationInProgress;
    private TaskCompletionSource<Uri?>? remoteProtocolCallback;
    private SetupPassPage? setupPassPage;
    private SettingsHostServices? settingsServices;

    /// <summary>Host-owned services and action delegates for the Settings surfaces. Every delegate
    /// is optional: an absent one makes the corresponding control report an honest unavailable
    /// result rather than claiming success.</summary>
    internal sealed record SettingsHostServices(
        IReadOnlyList<ConnectedAccount> Accounts,
        IReadOnlyList<FleetVehicle> Vehicles,
        AutomationRuleStore? AutomationRules,
        IReadOnlyList<string> DatabaseStatistics,
        IReadOnlyList<string> ApiLogEntries,
        Func<AccountActionArgs, Task<SettingsActionResult>>? OnAccountAction = null,
        Func<HomeAssistantRequestArgs, Task<SettingsActionResult>>? OnHomeAssistant = null,
        Func<HomeAssistantPairArgs, Task<SettingsActionResult>>? OnHomeAssistantPair = null,
        Func<GridCarbonKeyArgs, Task<SettingsActionResult>>? OnGridKey = null,
        Func<ProviderSetupArgs, Task<SettingsActionResult>>? OnProvider = null,
        Func<AutomationRunArgs, Task<SettingsActionResult>>? OnAutomationRun = null,
        Func<NotificationTestArgs, Task<SettingsActionResult>>? OnNotificationTest = null,
        Func<DataWipeArgs, Task<SettingsActionResult>>? OnDataWipe = null,
        Func<HistoryExportArgs, Task<string?>>? OnHistoryExport = null,
        Func<UpdateCheckArgs, Task<SettingsActionResult>>? OnUpdateCheck = null,
        HomeAssistantSessionHost? HomeAssistant = null,
        DiagnosticsSnapshot? DiagnosticsSnapshot = null,
        Func<IReadOnlyList<HotkeyApplyResult>>? ApplyHotkeys = null,
        bool UpdateCheckAvailable = false);

    internal void AttachSettingsServices(SettingsHostServices services)
    {
        settingsServices = services;
        if (settingsPage is not null)
        {
            ApplySettingsServices();
        }
    }

    internal void UpdateSettingsDiagnostics(DiagnosticsSnapshot snapshot)
    {
        if (settingsServices is { } services)
        {
            settingsServices = services with { DiagnosticsSnapshot = snapshot };
            if (settingsPage is { } page)
            {
                page.DiagnosticsSnapshot = snapshot;
            }
        }
    }

    internal void UpdateSettingsAccounts(IReadOnlyList<ConnectedAccount> accounts, IReadOnlyList<FleetVehicle> vehicles)
    {
        if (settingsServices is { } services
            && (!services.Accounts.SequenceEqual(accounts) || !services.Vehicles.SequenceEqual(vehicles)))
        {
            settingsServices = services with { Accounts = accounts, Vehicles = vehicles };
            ApplySettingsServices();
        }
    }

    private void ApplySettingsServices()
    {
        if (settingsPage is null || settingsServices is not { } services)
        {
            return;
        }

        var context = settingsPage.ServiceContext;
        context.Accounts = services.Accounts;
        context.Vehicles = services.Vehicles;
        context.SelectedScope = () => session?.SelectedScope();
        if (Application.Current is App app)
        {
            context.ApplyGarageVisibility = app.ApplyGarageVisibility;
            context.RefreshEnergyPrices = () => _ = app.RefreshEnergySettingsAsync();
            context.ApplyGaragePreferences = () =>
            {
                ApplyTheme();
                app.ApplyGaragePreferences();
            };
            context.ReadRemoteStatus = app.ReadSettingsRemoteStatus;
            context.ReadVehicleCapabilities = app.ReadVehicleCapabilities;
        }
        context.AutomationRules = services.AutomationRules;
        context.DatabaseStatistics = services.DatabaseStatistics;
        context.ApiLogEntries = services.ApiLogEntries;
        context.HomeAssistant = services.HomeAssistant;
        settingsPage.DiagnosticsSnapshot = services.DiagnosticsSnapshot;
        settingsPage.ApplyHotkeys = services.ApplyHotkeys;
        context.UpdateCheckAvailable = services.UpdateCheckAvailable;
        settingsPage.RefreshServices();
    }

    internal void RefreshSettingsRemoteStatus() => settingsPage?.RefreshRemoteStatus();

    // Documented provider authorization endpoints. They are public sign-in URLs, not secrets;
    // the redirect URIs come from the provider flow catalog in Hisingen.Persistence. The Volvo
    // host is chosen per client in VolvoAuthorization, so it is not repeated here.
    private const string PolestarAuthorizeUrl =
        "https://polestarid.eu.polestar.com/as/authorization.oauth2";

    public MainWindow(
        PreferencesStore? preferences = null,
        SignInCoordinator? signIn = null,
        VehicleSessionHost? session = null,
        CommandRouter? commandRouter = null,
        IOwnerVerifier? ownerVerifier = null,
        IProviderCommandSink? commandSink = null,
        InteractiveSignInHost? interactiveSignIn = null,
        LaunchAtLoginController? launchAtLogin = null,
        FileLog? diagnostics = null,
        VolvoSignInHost? volvoSignIn = null,
        InteractiveSignInHost? remoteSignIn = null)
    {
        InitializeComponent();
        this.launchAtLogin = launchAtLogin;
        this.diagnostics = diagnostics;
        this.volvoSignIn = volvoSignIn;
        this.preferences = preferences;
        this.signIn = signIn;
        this.session = session;
        this.interactiveSignIn = interactiveSignIn;
        this.remoteSignIn = remoteSignIn;
        this.commandRouter = commandRouter;
        this.ownerVerifier = ownerVerifier;
        this.commandSink = commandSink;

        try
        {
            var resources = new ResourceLoader();
            trayResources = resources;
            LocalizeShell();
            staticTrayTooltip = AppStrings.Get("TrayTooltipFallback", "Hisingen");
            var hwnd = WindowNative.GetWindowHandle(this);
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Hisingen.ico");
            AppWindow.SetIcon(iconPath);
            trayIcon = new TrayIcon(
                hwnd,
                iconPath,
                Localized("TrayMenuOpenHisingen", "Open Hisingen"),
                Localized("QuitHisingen", "Quit Hisingen"),
                staticTrayTooltip,
                Localized("OpenCompactPanel", "Open compact panel"),
                Localized("RefreshHisingen", "Refresh"),
                Localized("TrayMenuSettings", "Settings…"),
                Localized("TrayMenuCheckForUpdates", "Check for Updates…"),
                Localized("TrayMenuQuickControls", "Quick Controls"),
                Localized("TrayMenuSwitchCar", "Switch Vehicle"));
            trayIcon.SetMenuSource(ComposeTrayMenu);
            trayIcon.SetCommandSource(BuildTrayCommandModel);
            trayIcon.CommandRequested += OnTrayCommandRequested;
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray", exception);
        }

        if (Application.Current is App host)
        {
            host.SetupPassRequested += OnSetupPassRequested;
            host.RemoteAuthorizationRequested += OnRemoteAuthorizationRequested;
            host.SessionExpired += OnSessionExpired;
        }

        trayRestartProcedure = OnTrayRestartMessage;
        InstallTrayRestartHook();
        ConfigureTitleBar();
        InstallShortcuts();

        // No theme work here. The palette is applied by Start() once XAML construction succeeds,
        // so a resource lookup failure cannot stop the window from opening.

        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
            if (appearance is { } service)
            {
                service.AppearanceChanged -= OnAppearanceChanged;
                service.Dispose();
                appearance = null;
            }

            trayStatusTimer?.Stop();
            trayIcon?.Dispose();
            RemoveTrayRestartHook();
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (expandedPresenter.State == OverlappedPresenterState.Minimized)
                {
                    FindPage<NowPage>()?.SetAmbientMotionAllowed(false);
                }
                WindowDeactivated?.Invoke();
            }
            else
            {
                FindPage<NowPage>()?.SetAmbientMotionAllowed(true);
                WindowActivated?.Invoke();
                UpdateTrayStatus();
            }
        };
    }

    /// <summary>
    /// Supplies the command path after the window has an HWND, so Windows Hello prompts have a real
    /// owner. Until this is called the quick controls stay inert rather than sending unowned work.
    /// </summary>
    internal void AttachCommandPath(
        CommandRouter router, IOwnerVerifier verifier, IProviderCommandSink sink)
    {
        commandRouter = router;
        ownerVerifier = verifier;
        commandSink = sink;
    }

    /// <summary>Supplies the host's history store so Log purpose/hide requests can be persisted.</summary>
    internal void AttachHistoryStore(VehicleHistoryStore store) => historyStore = store;

    /// <summary>
    /// Hosts the one-time pass the App raises after a fresh sign-in. Only an explicit Done records
    /// the applied preset and the separately granted remote consent.
    /// </summary>
    private void OnSetupPassRequested(SetupPassLaunch launch)
    {
        try
        {
            var page = new SetupPassPage();
            page.Configure(launch.Provider, launch.AccountLabel);
            page.AuthorizeRequested += (_, _) => OnRemoteAuthorizationRequested();
            page.DoneRequested += (_, _) =>
            {
                var preset = page.AppliedPresetWire;
                var consent = page.RemoteConsentGranted;
                OnboardingHost.Content = null;
                setupPassPage = null;
                if (Application.Current is App host)
                {
                    host.CompleteSetupPass(preset, consent);
                }
            };
            setupPassPage = page;
            HideOnboardingNotice();
            OnboardingHost.Content = page;
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-pass", exception);
        }
    }

    private async void OnRemoteAuthorizationRequested()
    {
        try
        {
            var result = await AuthorizeRemoteCommandsAsync();
            ShowCommandNotice(new CommandMessage(result.Message));
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-authorize", exception);
        }
    }

    /// <summary>
    /// Signs in the Polestar command client in the embedded browser, as the macOS app does. It is a
    /// second grant beside the ordinary sign-in and sends nothing to the car.
    /// </summary>
    private async Task<SettingsActionResult> AuthorizeRemoteCommandsAsync(bool forceLogin = false)
    {
        if (session?.SelectedScope() is { } volvoScope && volvoScope.Provider == ProviderRegistry.VolvoProviderName)
        {
            return await AuthorizeVolvoCommandsAsync(volvoScope, forceLogin);
        }

        if (remoteSignIn is not { } polestar
            || session?.SelectedScope() is not { } scope
            || scope.Provider != ProviderRegistry.PolestarProviderName)
        {
            return SettingsActionResult.Fail(Localized("RemoteAuthorizeNeedsPolestar",
                "Sign in and select a Polestar before authorizing remote commands."));
        }

        var failed = SettingsActionResult.Fail(Localized("RemoteAuthorizeFailed",
            "Remote commands were not authorized. Nothing was sent to the car."));
        if (remoteAuthorizationInProgress || signInBrowser is not null || polestar.HasPending)
        {
            return failed;
        }

        if (forceLogin && !WebView2Profile.Clear())
        {
            return SettingsActionResult.Fail(Localized(
                "SignInBrowserCleanupFailed",
                "The saved browser session could not be removed. Close any sign-in window and try again."));
        }

        remoteAuthorizationInProgress = true;
        SignInBrowserWindow? browser = null;
        var completion = new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var request = polestar.Begin(scope.AccountId, PolestarMode.Consumer, CredentialGrant.Write,
                PolestarFlows.Command.RedirectUri);
            var url = forceLogin ? new Uri(request.Url.AbsoluteUri + "&prompt=login") : request.Url;
            browser = new SignInBrowserWindow(url, new Uri(PolestarFlows.Command.RedirectUri));
            browser.CallbackCaptured += (_, callback) => completion.TrySetResult(callback);
            browser.BrowserUnavailable += (_, _) => completion.TrySetResult(null);
            browser.Cancelled += (_, _) => completion.TrySetResult(null);
            signInBrowser = browser;
            browser.Show();
            var address = await completion.Task.WaitAsync(InteractiveSignInHost.PendingLifetime);
            if (address is null || session?.SelectedScope() != scope)
            {
                return failed;
            }

            var outcome = await polestar.CompleteAsync(address);
            LogSignIn(outcome.Accepted ? "remote commands authorized" : "remote authorization refused");
            if (!outcome.Accepted)
            {
                return failed;
            }

            RemoteCommandsAuthorized?.Invoke();
            return SettingsActionResult.Ok(Localized("RemoteAuthorizeDone",
                "Remote commands are authorized for this account."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("remote-authorize", exception);
            return failed;
        }
        finally
        {
            remoteAuthorizationInProgress = false;
            polestar.Cancel();
            if (ReferenceEquals(signInBrowser, browser))
            {
                signInBrowser = null;
                if (browser is not null && !completion.Task.IsCompleted)
                {
                    browser.Close();
                }
            }
        }
    }

    private async Task<SettingsActionResult> AuthorizeVolvoCommandsAsync(TripHistoryScope scope, bool forceLogin)
    {
        var failed = SettingsActionResult.Fail(Localized("RemoteAuthorizeFailed",
            "Remote commands were not authorized. Nothing was sent to the car."));
        if (volvoSignIn is not { } host || RootPanel.XamlRoot is not { } root
            || remoteAuthorizationInProgress || host.HasPending || signInBrowser is not null)
        {
            return failed;
        }

        if (forceLogin && !WebView2Profile.Clear())
        {
            return SettingsActionResult.Fail(Localized(
                "SignInBrowserCleanupFailed",
                "The saved browser session could not be removed. Close any sign-in window and try again."));
        }

        remoteAuthorizationInProgress = true;
        using var timeout = new CancellationTokenSource(VolvoSignInHost.PendingLifetime);
        TaskCompletionSource<Uri?>? protocol = null;
        try
        {
            var url = await host.BeginCommandsAsync(scope.AccountId, scope.Vin, timeout.Token);
            if (url is null || session?.SelectedScope() != scope) return failed;
            if (forceLogin) url = new Uri(url.AbsoluteUri + "&prompt=login");
            protocol = new TaskCompletionSource<Uri?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            remoteProtocolCallback = protocol;
            var opened = await uriLauncher.Open(url);
            if (!opened && !protocol.Task.IsCompleted) return failed;

            var callback = new PasswordBox { Header = Localized("VolvoCommandCallback", "Paste the Volvo callback URL") };
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Localized("VolvoCommandAuthorization", "Authorize Volvo remote commands"),
                Content = callback,
                PrimaryButtonText = Localized("Continue", "Continue"),
                CloseButtonText = Localized("Cancel", "Cancel")
            };
            var dialogTask = dialog.ShowAsync().AsTask();
            var first = await Task.WhenAny(dialogTask, protocol.Task).WaitAsync(timeout.Token);
            Uri? address;
            if (first == protocol.Task)
            {
                dialog.Hide();
                address = await protocol.Task;
            }
            else
            {
                var choice = await dialogTask;
                var entered = callback.Password.Trim();
                callback.Password = string.Empty;
                address = choice == ContentDialogResult.Primary
                    && Uri.TryCreate(entered, UriKind.Absolute, out var pasted)
                        ? pasted
                        : null;
            }

            if (address is null || session?.SelectedScope() != scope) return failed;
            var outcome = await host.CompleteAsync(address, timeout.Token);
            if (!outcome.Accepted || session?.SelectedScope() != scope) return failed;

            RemoteCommandsAuthorized?.Invoke();
            return SettingsActionResult.Ok(Localized("RemoteAuthorizeDone",
                "Remote commands are authorized for this account."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("volvo-remote-authorize", exception);
            return failed;
        }
        finally
        {
            if (protocol is not null && ReferenceEquals(remoteProtocolCallback, protocol))
            {
                remoteProtocolCallback = null;
            }

            protocol?.TrySetCanceled();
            host.Cancel();
            remoteAuthorizationInProgress = false;
        }
    }

    private void OnSessionExpired()
    {
        try
        {
            StartOnboarding();
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-expired", exception);
        }
    }

    public void Start()
    {
        // Size first, so the first Activate shows the finished window instead of a jump.
        ApplyInitialSizeFromMonitor();

        // XAML uses static fallback colours so construction cannot fail on a resource lookup.
        // Apply the system palette only now that the window exists and appearance is tracked.
        SubscribeAppearanceChanges();
        ApplyTheme();

        // The host injected one PreferencesStore; reuse it for the first-launch decision.
        var needsOnboarding = preferences?.Get(PreferenceKeys.OnboardingComplete) is not true;
        if (needsOnboarding)
        {
            StartOnboarding();
        }
        else
        {
            ComposePages();
        }

        UpdateTrayStatus();
        if (trayIcon?.IsRegistered == true && !needsOnboarding)
        {
            // A working tray keeps the app resident there until the reader asks for a surface.
            // First launch still shows the window so onboarding can be completed.
            return;
        }

        try
        {
            ShowExpanded();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-fallback", exception);
        }
    }

    private TripHistoryScope? themedVehicle;

    private void ApplyTheme(AppearanceSnapshot? snapshot = null)
    {
        var appearanceSnapshot = snapshot ?? appearance?.Current
            ?? new AppearanceSnapshot(ThemeService.IsSystemDark(), AppearanceService.IsSystemHighContrast());
        themedVehicle = session?.SelectedScope();
        var tokens = VehicleThemeTokens(themedVehicle);
        ThemeService.ApplyAll(tokens, appearanceSnapshot, themeBrushes);

        // Pages resolve ThemeResource keys through the application. Keep one dictionary so a
        // system appearance change updates its brushes in place instead of stacking merged
        // dictionaries. High contrast leaves the theme at Default so the system dictionary wins.
        if (!appBrushesRegistered)
        {
            Application.Current.Resources.MergedDictionaries.Add(themeBrushes);
            appBrushesRegistered = true;
        }

        // The requested theme switches the theme dictionaries and the lightweight control keys
        // under the root, and carries the Mica backdrop with it.
        RootPanel.RequestedTheme = appearanceSnapshot.HighContrast
            ? ElementTheme.Default
            : appearanceSnapshot.Dark ? ElementTheme.Dark : ElementTheme.Light;

        // Drop the material under High Contrast or battery saver; the flat canvas carries the
        // Hisingen content and the system draws the window chrome either way.
        SystemBackdrop = BackdropPolicy.UseSolid(
            appearanceSnapshot.HighContrast, appearanceSnapshot.BatterySaver)
            ? null
            : MainMica;

        // The header sits on the same flat canvas as the pages.
        HeaderRoot.Background = themeBrushes.TryGetValue(ThemeService.CanvasKey, out var canvas)
            && canvas is Brush canvasBrush
                ? canvasBrush
                : new SolidColorBrush(Colors.Transparent);

        ApplyCaptionColours(appearanceSnapshot);
    }

    private ThemeTokens VehicleThemeTokens(TripHistoryScope? scope)
    {
        if (preferences is not { } store)
        {
            return ThemeSelectionMap.TokensFor(ThemeSelection.ForShipped(ThemeId.Hisingen));
        }

        ThemeTokens? Tokens(string? id)
        {
            var selection = ThemeCatalog.ResolveSelection(id);
            if (selection is not { } choice)
            {
                return null;
            }

            if (choice.CustomId is { } customId)
            {
                return new ThemeDefinitionStore(store).Find(customId) is { } definition
                    ? ThemeSelectionMap.TokensFor(choice, definition) : null;
            }

            return ThemeSelectionMap.TokensFor(choice);
        }

        var perVehicle = scope is null ? null : Tokens(VehiclePreferenceStore.Theme(store, scope.Vin));
        return perVehicle ?? Tokens(store.Get(PreferenceKeys.AppTheme))
            ?? ThemeSelectionMap.TokensFor(ThemeSelection.ForShipped(ThemeId.Hisingen));
    }

    private void ConfigureTitleBar()
    {
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(HeaderRoot);
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            }

            HeaderRoot.SizeChanged += (_, _) => UpdateTitleBarLayout();
            MainTabs.SizeChanged += (_, _) => UpdateTitleBarLayout();
            SettingsButton.SizeChanged += (_, _) => UpdateTitleBarLayout();
            RefreshButton.SizeChanged += (_, _) => UpdateTitleBarLayout();
            RootPanel.Loaded += (_, _) =>
            {
                if (Content.XamlRoot is { } root)
                {
                    root.Changed += (_, _) => UpdateTitleBarLayout();
                }

                UpdateTitleBarLayout();
            };
        }
        catch (Exception exception)
        {
            StartupLog.Write("title-bar", exception);
        }
    }

    /// <summary>
    /// Keeps the caption buttons clear of the gear and carves the tabs and the gear out of the
    /// drag region so they stay clickable. Rectangles are physical pixels in client space.
    /// </summary>
    private void UpdateTitleBarLayout()
    {
        try
        {
            if (Content?.XamlRoot is not { } root)
            {
                return;
            }

            var scale = root.RasterizationScale;
            if (!double.IsFinite(scale) || scale <= 0)
            {
                return;
            }

            var inset = AppWindowTitleBar.IsCustomizationSupported()
                ? AppWindow.TitleBar.RightInset / scale
                : 0;
            // The wordmark lines up with the page's gutter, which grows on a large window.
            var gutter = 32d * Views.PageCanvas.ScaleFor(HeaderRoot.ActualWidth);
            if (!double.IsFinite(gutter) || !double.IsFinite(inset))
            {
                return;
            }
            if (Math.Abs(CaptionInsetColumn.Width.Value - inset) > 0.5
                || Math.Abs(HeaderRoot.Padding.Left - gutter) > 0.5)
            {
                CaptionInsetColumn.Width = new GridLength(inset);
                HeaderRoot.Padding = new Thickness(gutter, 0, 0, 0);
                // The header buttons move with the inset without changing size, so lay out now
                // or their passthrough regions would be read from the old positions.
                HeaderRoot.UpdateLayout();
            }

            Wordmark.Visibility = HeaderRoot.ActualWidth > 0 && HeaderRoot.ActualWidth < WordmarkMinimumWidthDip
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (!AppWindowTitleBar.IsCustomizationSupported())
            {
                return;
            }

            var regions = new List<RectInt32>();
            foreach (var element in new FrameworkElement[] { MainTabs, RefreshButton, SettingsButton })
            {
                if (element.Visibility != Visibility.Visible
                    || !double.IsFinite(element.ActualWidth) || element.ActualWidth <= 0
                    || !double.IsFinite(element.ActualHeight) || element.ActualHeight <= 0
                    || !double.IsFinite(scale) || scale <= 0)
                {
                    continue;
                }

                var bounds = element.TransformToVisual(null)
                    .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y)
                    || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)
                    || bounds.Width <= 0 || bounds.Height <= 0)
                {
                    continue;
                }

                regions.Add(new RectInt32(
                    (int)Math.Floor(bounds.X * scale),
                    (int)Math.Floor(bounds.Y * scale),
                    (int)Math.Ceiling(bounds.Width * scale),
                    (int)Math.Ceiling(bounds.Height * scale)));
            }

            var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (regions.Count == 0)
            {
                source.ClearRegionRects(NonClientRegionKind.Passthrough);
            }
            else
            {
                source.SetRegionRects(NonClientRegionKind.Passthrough, regions.ToArray());
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("title-bar-layout", exception);
        }
    }

    /// <summary>Caption buttons follow the palette; high contrast hands them back to the system.</summary>
    private void ApplyCaptionColours(AppearanceSnapshot snapshot)
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported())
            {
                return;
            }

            var bar = AppWindow.TitleBar;
            if (snapshot.HighContrast
                || !TryColour(ThemeService.InkKey, out var ink)
                || !TryColour(ThemeService.MutedKey, out var muted)
                || !TryColour(ThemeService.StudioKey, out var studio)
                || !TryColour(ThemeService.HairlineKey, out var hairline))
            {
                bar.ButtonBackgroundColor = null;
                bar.ButtonInactiveBackgroundColor = null;
                bar.ButtonForegroundColor = null;
                bar.ButtonInactiveForegroundColor = null;
                bar.ButtonHoverBackgroundColor = null;
                bar.ButtonHoverForegroundColor = null;
                bar.ButtonPressedBackgroundColor = null;
                bar.ButtonPressedForegroundColor = null;
                return;
            }

            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = ink;
            bar.ButtonInactiveForegroundColor = muted;
            bar.ButtonHoverBackgroundColor = studio;
            bar.ButtonHoverForegroundColor = ink;
            bar.ButtonPressedBackgroundColor = hairline;
            bar.ButtonPressedForegroundColor = ink;
        }
        catch (Exception exception)
        {
            StartupLog.Write("caption-colours", exception);
        }
    }

    private bool TryColour(string key, out Windows.UI.Color colour)
    {
        if (themeBrushes.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            colour = brush.Color;
            return true;
        }

        colour = default;
        return false;
    }

    /// <summary>Names and tooltips that live in resources but not on a XAML x:Uid.</summary>
    private void LocalizeShell()
    {
        var settingsName = Localized("Tab.Settings.Header", BuiltInTabs.Title(BuiltInTab.Settings));
        AutomationProperties.SetName(SettingsButton, settingsName);
        ToolTipService.SetToolTip(SettingsButton, settingsName);
        AutomationProperties.SetName(
            CommandNotice, Localized("CommandNotice.Name", "Command result"));
    }

    private void SubscribeAppearanceChanges()
    {
        try
        {
            var service = new AppearanceService();
            service.AppearanceChanged += OnAppearanceChanged;
            service.AttachWindow(this);
            appearance = service;
            ApplyAppearancePreference();
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-subscribe", exception);
        }
    }

    private void OnAppearanceChanged(object? sender, AppearanceSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                ApplyTheme(snapshot);
            }
            catch (Exception exception)
            {
                StartupLog.Write("appearance-change", exception);
            }
        });
    }

    /// <summary>Sizes the expanded window from the monitor it will open on, before it is shown.</summary>
    private void ApplyInitialSizeFromMonitor()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var monitor = MonitorFromWindow(hwnd, 2);
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
            {
                return;
            }

            ApplyInitialSize(
                new ShellRect(
                    info.Work.Left,
                    info.Work.Top,
                    info.Work.Right - info.Work.Left,
                    info.Work.Bottom - info.Work.Top),
                TrayIcon.GetWindowDpi(hwnd));
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-size", exception);
        }
    }

    /// <summary>Opens at the instrument size, centred and clamped to the monitor's work area.</summary>
    internal void ApplyInitialSize(ShellRect workArea, int dpi)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        var bounds = ShellViewModel.ResolveInitialBounds(workArea, dpi, null, ShellWindowPreset.Standard);

        try
        {
            AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-size", exception);
        }
    }

    private void StartOnboarding(FleetVehicle? reconnect = null)
    {
        try
        {
            onboardingFlow = new WelcomePage.WelcomeViewModel();
            var page = new WelcomePage(onboardingFlow);
            // BUG-30: a relaunch, an Add account tap after Skip and a cancelled sign-in all start
            // from the choices the reader actually saved, never from a default that grants consent.
            var brand = BrandOf(reconnect?.Provider ?? preferences?.Get(OnboardingBrand));
            page.ApplyPersisted(
                brand,
                PresetOf(preferences?.Get(PreferenceKeys.OnboardingPreset)),
                preferences?.Get(PreferenceKeys.RemoteControlsConsent) ?? false);
            page.SignInRequested += OnSignInRequested;
            page.AuthorizeRemoteRequested += OnOnboardingUnavailable;
            page.RetryRequested += OnOnboardingRetry;
            page.CompleteRequested += OnOnboardingComplete;
            welcomePage = page;

            MainTabs.Visibility = Visibility.Collapsed;
            SettingsButton.Visibility = Visibility.Collapsed;
            RefreshButton.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Collapsed;
            OnboardingHost.Content = page;
            OnboardingHost.Visibility = Visibility.Visible;
            onboardingActive = true;
            UpdateTitleBarLayout();
            if (reconnect is { } vehicle)
            {
                onboardingFlow.SetAccountLabel(vehicle.AccountId);
                onboardingFlow.OpenSignIn();
                OnSignInRequested(page, brand, vehicle.Vin);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding", exception);
            FinishOnboarding();
            if (surfaceTabs.Count == 0)
            {
                ComposePages();
            }
        }
    }

    private void OnSignInRequested(object? sender, WelcomePage.VehicleBrandChoice brand) =>
        OnSignInRequested(sender, brand, null);

    private void OnSignInRequested(object? sender, WelcomePage.VehicleBrandChoice brand, string? vin)
    {
        if (!onboardingActive || onboardingFlow is null)
        {
            return;
        }

        if (brand == WelcomePage.VehicleBrandChoice.None)
        {
            // Add account has no provider to open until a brand is chosen. Nothing is guessed.
            ShowOnboardingNotice(Localized("WelcomeChooseBrand", "Choose a car brand first."));
            return;
        }

        try
        {
            if (signInPage is null)
            {
                var page = new SignInPage(onboardingFlow, vin);
                page.ConnectRequested += OnConnectRequested;
                page.CallbackPasteRequested += OnCallbackPasteRequested;
                page.DisconnectRequested += OnDisconnectRequested;
                page.RetryRequested += OnOnboardingRetry;
                page.BackRequested += OnBackRequested;
                signInPage = page;
            }

            HideOnboardingNotice();
            OnboardingHost.Content = signInPage;
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-signin", exception);
        }
    }

    private async void OnConnectRequested(object? sender, SignInPage.SignInRequest request)
    {
        try
        {
            var account = string.IsNullOrWhiteSpace(request.AccountLabel)
                ? AccountSessions.DefaultAccountId : request.AccountLabel.Trim();
            pendingAccountId = account;
            AbandonSignIn();
            if (request.Variant == WelcomePage.SignInVariantChoice.DataPortal)
            {
                RefuseSignIn("OnboardingDeveloperUnavailable",
                    "Developer account sign-in is not available on Windows yet. Choose Regular account.");
                return;
            }

            if (request.Brand == WelcomePage.VehicleBrandChoice.Polestar)
            {
                if (AccountSessions.NormalizePolestarVin(request.PolestarVin) is not { } vin)
                {
                    RefuseSignIn("SignInNeedPolestarVin", "Enter your Polestar’s 17-character VIN.");
                    return;
                }

                if (interactiveSignIn is not { } polestar)
                {
                    RefuseSignIn("OnboardingPolestarUnavailable", "Polestar sign-in could not start.");
                    return;
                }

                pendingPolestarVin = vin;
                polestar.Begin(account, PolestarMode.Consumer, CredentialGrant.Read);
                var url = polestar.AuthorizationUrl!;
                signInPage?.ShowCallbackState(
                    StateOf(url), polestar.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                    DateTimeOffset.UtcNow);
                LogSignIn("polestar sign-in started");
                // The embedded window intercepts the callback; without WebView2 it falls back to
                // the system browser and the paste field.
                TryOpenEmbeddedSignIn(url);
                return;
            }

            if (volvoSignIn is not { } volvo)
            {
                RefuseSignIn("OnboardingVolvoUnavailable",
                    "Volvo sign-in needs VOLVO_CLIENT_ID, VOLVO_CLIENT_SECRET and VOLVO_VCC_API_KEY.");
                return;
            }

            var volvoUrl = volvo.Begin(account);
            signInPage?.ShowCallbackState(
                StateOf(volvoUrl), volvo.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                DateTimeOffset.UtcNow);
            LogSignIn("volvo sign-in started");
            if (!await uriLauncher.Open(volvoUrl))
            {
                signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-begin", exception);
            signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
        }
    }

    private void RefuseSignIn(string key, string fallback)
    {
        LogSignIn("refused: " + key);
        signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
        ShowOnboardingNotice(Localized(key, fallback));
    }

    private void LogSignIn(string message) => diagnostics?.Info("signin", message);

    /// <summary>The host and path of a sign-in page. Long segments are session identifiers and are
    /// dropped, as are the query and fragment.</summary>
    private static string PageOf(Uri address) =>
        address.Scheme + "://" + address.Host + string.Join('/',
            address.AbsolutePath.Split('/').Select(part => part.Length > 24 ? "..." : part));

    /// <summary>Opens the embedded sign-in window; a browser failure falls back to the system browser
    /// and the paste field. The callback is never logged or stored here.</summary>
    private async void TryOpenEmbeddedSignIn(Uri url)
    {
        try
        {
            var browser = new SignInBrowserWindow(url, new Uri(PolestarFlows.Read.RedirectUri));
            browser.Navigating += (_, address) => LogSignIn("page " + PageOf(address));
            browser.CallbackCaptured += (_, callback) =>
            {
                signInBrowser = null;
                LogSignIn("callback captured");
                _ = CompleteSignInAsync(callback);
            };
            browser.BrowserUnavailable += async (_, _) =>
            {
                signInBrowser = null;
                LogSignIn("embedded browser unavailable");
                try
                {
                    if (!await uriLauncher.Open(url))
                    {
                        signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
                    }
                }
                catch (Exception exception)
                {
                    StartupLog.Write("signin-browser-fallback", exception);
                    signInPage?.ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable);
                }
            };
            browser.Cancelled += (_, _) =>
            {
                if (!ReferenceEquals(signInBrowser, browser))
                {
                    return;
                }

                signInBrowser = null;
                interactiveSignIn?.Cancel();
                LogSignIn("sign-in window closed before a callback");
                signInPage?.ReportFailure(WelcomePage.OnboardingFailure.SignInFailed);
                ShowOnboardingNotice(Localized("OnboardingWindowClosed",
                    "The sign-in window closed before sign-in finished."));
            };
            signInBrowser = browser;
            browser.Show();
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-browser", exception);
            signInBrowser = null;
            try
            {
                if (!await uriLauncher.Open(url))
                {
                    DispatcherQueue.TryEnqueue(() => signInPage?.ReportFailure(
                        WelcomePage.OnboardingFailure.ConnectionUnavailable));
                }
            }
            catch (Exception fallbackException)
            {
                StartupLog.Write("signin-browser-fallback", fallbackException);
                DispatcherQueue.TryEnqueue(() => signInPage?.ReportFailure(
                    WelcomePage.OnboardingFailure.ConnectionUnavailable));
            }
        }
    }

    internal async Task<bool> HandleProtocolActivationAsync(Uri callback)
    {
        if (remoteAuthorizationInProgress
            && remoteProtocolCallback is { } pending
            && volvoSignIn?.MatchesPendingCallback(callback) == true)
        {
            return pending.TrySetResult(callback);
        }

        return volvoSignIn is { HasPending: true } active && active.Handles(callback)
            ? await CompleteSignInAsync(callback)
            : false;
    }

    private async Task<bool> CompleteSignInAsync(Uri callback)
    {
        if (remoteAuthorizationInProgress && volvoSignIn?.Handles(callback) == true)
        {
            return false;
        }

        try
        {
            string provider;
            string account = pendingAccountId;
            string? vin = null;
            if (volvoSignIn is { } volvo && volvo.Handles(callback))
            {
                var result = await volvo.CompleteAsync(callback);
                if (result.RetryUrl is { } retry)
                {
                    LogSignIn("volvo asks for narrower scopes");
                    signInPage?.ShowCallbackState(
                        StateOf(retry), volvo.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                        DateTimeOffset.UtcNow);
                    if (!await uriLauncher.Open(retry))
                    {
                        FailSignIn(SignInReason(
                            "retry-launch-failed", "retry launch failed"));
                    }

                    return true;
                }

                if (!result.Accepted)
                {
                    FailSignIn(result.Reason);
                    return true;
                }

                provider = ProviderRegistry.VolvoProviderName;
                account = result.Account?.AccountId ?? account;
            }
            else if (interactiveSignIn is { } polestar)
            {
                vin = pendingPolestarVin;
                var result = await polestar.CompleteAsync(callback);
                if (!result.Accepted)
                {
                    FailSignIn(result.Reason);
                    return true;
                }

                provider = ProviderRegistry.PolestarProviderName;
            }
            else
            {
                FailSignIn("no-sign-in-host");
                return false;
            }

            LogSignIn("accepted for " + provider);
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    HideOnboardingNotice();
                    signInPage?.ShowCallbackState(string.Empty, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                    onboardingFlow?.Complete();
                    pendingPolestarVin = null;
                    AccountSignedIn?.Invoke(provider, account, vin);
                    OnOnboardingComplete(this, EventArgs.Empty);
                }
                catch (Exception exception)
                {
                    StartupLog.Write("signin-finish", exception);
                }
            });
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("signin-complete", exception);
            FailSignIn("error");
            return true;
        }
    }

    /// <summary>Provider reasons name a refusal kind, never a code, state or token.</summary>
    private void FailSignIn(string? reason) => DispatcherQueue.TryEnqueue(() =>
    {
        LogSignIn("failed: " + (reason ?? "unknown"));
        signInPage?.ReportFailure(WelcomePage.OnboardingFailure.SignInFailed);
        ShowOnboardingNotice(Localized("OnboardingSignInRefused", "Sign-in did not finish.")
            + " (" + (reason ?? "unknown") + ")");
    });

    private async void OnCallbackPasteRequested(object? sender, string callback)
    {
        if (!Uri.TryCreate(callback.Trim(), UriKind.Absolute, out var uri))
        {
            FailSignIn("not-an-address");
            return;
        }

        _ = await CompleteSignInAsync(uri);
    }

    /// <summary>Reads only the state query value for display; nothing is logged or persisted.</summary>
    private static string StateOf(Uri url)
    {
        var value = url.Query.TrimStart('?').Split('&')
            .FirstOrDefault(part => part.StartsWith("state=", StringComparison.Ordinal));
        return value is null ? string.Empty : Uri.UnescapeDataString(value["state=".Length..]);
    }

    private void OnOnboardingUnavailable(object? sender, EventArgs args) =>
        ShowOnboardingNotice(Localized(
            "OnboardingRemoteNotice",
            "Remote commands can't be allowed from here yet. You can allow them later in Settings."));

    private void OnOnboardingRetry(object? sender, EventArgs args) => HideOnboardingNotice();

    private void OnDisconnectRequested(object? sender, EventArgs args)
    {
        AbandonSignIn();
        HideOnboardingNotice();
    }

    /// <summary>Drops any started flow, so the next attempt gets a fresh request.</summary>
    private void AbandonSignIn()
    {
        pendingPolestarVin = null;
        interactiveSignIn?.Cancel();
        remoteSignIn?.Cancel();
        volvoSignIn?.Cancel();
        var browser = signInBrowser;
        signInBrowser = null;
        browser?.Close();
    }

    private void OnBackRequested(object? sender, EventArgs args)
    {
        if (welcomePage is null)
        {
            return;
        }

        HideOnboardingNotice();
        // SignInPage's Cancel raises BackRequested. ReturnToWelcome drops only the transient
        // sign-in state; the brand, preset and consent the reader chose stay on the welcome page.
        onboardingFlow?.ReturnToWelcome();
        OnboardingHost.Content = welcomePage;
    }

    /// <summary>A failure notice appears only when there is a real message to show.</summary>
    private void ShowOnboardingNotice(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            HideOnboardingNotice();
            return;
        }

        OnboardingNoticeText.Text = message;
        OnboardingNotice.Visibility = Visibility.Visible;
    }

    private void HideOnboardingNotice()
    {
        OnboardingNoticeText.Text = string.Empty;
        OnboardingNotice.Visibility = Visibility.Collapsed;
    }

    private void OnOnboardingComplete(object? sender, EventArgs args)
    {
        if (!onboardingActive)
        {
            return;
        }

        // Skip and Done both end here, but only Done is a completion the reader chose. Capture the
        // page and flow before FinishOnboarding releases them.
        var page = sender as WelcomePage ?? welcomePage;
        var choices = onboardingFlow?.Flow;
        var skipped = OnboardingWasSkipped(page, choices);
        FinishOnboarding();

        // A reader who re-entered setup from Now already has tabs; composing again would duplicate them.
        if (surfaceTabs.Count == 0)
        {
            ComposePages();
        }

        if (skipped)
        {
            // BUG-30: Skip leaves no persisted completion or consent. The account stays reachable
            // through Settings and the Now empty state, which reopen setup on request.
            return;
        }

        try
        {
            preferences?.Set(PreferenceKeys.OnboardingComplete, true);
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-complete", exception);
        }

        SaveOnboardingChoices(page);
    }

    /// <summary>
    /// Detects Skip without touching the Views project. A Views owner may add an explicit flag on
    /// the page, the view model or the flow; any of those wins. Until then the welcome screen is
    /// the only place Skip is offered, so a flow with neither a brand nor a preset was skipped.
    /// </summary>
    private static bool OnboardingWasSkipped(object? sender, WelcomePage.OnboardingFlow? flow)
    {
        // The page and the flow both expose an explicit Skipped flag; read it directly before the
        // heuristic fallback. The reflection below stays as a compatibility path for older flows.
        if (sender is WelcomePage page && page.Skipped)
        {
            return true;
        }

        if (flow is { Skipped: true })
        {
            return true;
        }

        foreach (var candidate in new object?[] { sender, flow })
        {
            if (candidate is null)
            {
                continue;
            }

            var type = candidate.GetType();
            foreach (var name in new[] { "Skipped", "WasSkipped" })
            {
                if (type.GetProperty(name)?.GetValue(candidate) is bool skipped)
                {
                    return skipped;
                }
            }

            if (type.GetProperty("CompletionKind")?.GetValue(candidate)?.ToString()
                is { } kind && kind.Equals("skip", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (type.GetProperty("ExplicitlyCompleted")?.GetValue(candidate) is bool explicitCompletion
                && !explicitCompletion)
            {
                return true;
            }
        }

        return flow is
        {
            Preset: WelcomePage.FeaturePresetChoice.None,
            Brand: WelcomePage.VehicleBrandChoice.None
        };
    }

    /// <summary>
    /// Persists only an explicit completion's choices. The page getters are the Views contract; a
    /// skipped flow never reaches this method, so consent is never granted by Skip.
    /// </summary>
    private void SaveOnboardingChoices(WelcomePage? page)
    {
        if (preferences is null || page is null)
        {
            return;
        }

        try
        {
            preferences.Set(OnboardingBrand, BrandWire(page.SelectedBrand));
            // The preset and remote-command consent are chosen in Settings. Setup only fills in the
            // recommended preset when none is saved, and never grants or revokes consent.
            if (PresetOf(preferences.Get(PreferenceKeys.OnboardingPreset)) == WelcomePage.FeaturePresetChoice.None)
            {
                preferences.Set(PreferenceKeys.OnboardingPreset, PresetWire(page.SelectedPreset));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-choices", exception);
        }
    }

    private void FinishOnboarding()
    {
        onboardingActive = false;
        HideOnboardingNotice();
        OnboardingHost.Content = null;
        OnboardingHost.Visibility = Visibility.Collapsed;
        PageHost.Visibility = Visibility.Visible;
        MainTabs.Visibility = Visibility.Visible;
        RefreshButton.Visibility = Visibility.Visible;
        SettingsButton.Visibility = settingsPage is null ? Visibility.Collapsed : Visibility.Visible;
        welcomePage = null;
        signInPage = null;
        onboardingFlow = null;
    }

    /// <summary>
    /// Opens the sign-in part of setup again when no car is connected, so Skip never leaves the
    /// reader without a way to add an account. The setup welcome page leads to the same sign-in.
    /// </summary>
    private void OpenAccountSetup()
    {
        if (onboardingActive)
        {
            return;
        }

        StartOnboarding();
    }

    private void ComposePages()
    {
        TryAddSurfaceTab(ViewSurface.Now, () => new NowPage());
        TryAddSurfaceTab(ViewSurface.Plan, () => new PlanPage());
        TryAddSurfaceTab(ViewSurface.Log, () => new LogPage());
        TryAddSurfaceTab(ViewSurface.Car, () => new CarPage());

        try
        {
            settingsPage = preferences is null
                ? new SettingsPage()
                : new SettingsPage(preferences, launchAtLogin);
            settingsPage.Diagnostics = diagnostics;
            settingsPage.PreferencesChanged += OnSettingsPreferencesChanged;
            settingsPage.VehicleDataEnabled += () => RefreshRequested?.Invoke();
            settingsPage.FloatingAutoShowChanged += () => FloatingAutoShowChanged?.Invoke();
            // BUG-30: the account destination raises this with its stable id, so Cancel/Skip is
            // never the end of the road. The host owns the HWND used by import/export pickers.
            settingsPage.SignInRequested += OnSettingsSignInRequested;
            settingsPage.WindowHandle = WindowNative.GetWindowHandle(this);
            WireSettingsActions();
            // SignedIn and EnabledFeatures are set by App's projection, not assumed here.
            SettingsButton.Visibility = Visibility.Visible;
            RefreshButton.Visibility = Visibility.Visible;
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-settings", exception);
        }

        if (surfaceTabs.TryGetValue(ViewSurface.Now, out var nowTab))
        {
            MainTabs.SelectedItem = nowTab;
        }
        else if (surfaceTabs.Count > 0)
        {
            MainTabs.SelectedItem = MainTabs.Items[0];
        }
        else
        {
            SelectSettings();
        }

        UpdateTitleBarLayout();
    }

    /// <summary>Settings' account destination asks to add an account; onboarding is the way back in.</summary>
    private void OnSettingsSignInRequested(object? sender, string stableId)
    {
        if (string.IsNullOrWhiteSpace(stableId)
            || string.Equals(stableId, "account", StringComparison.Ordinal))
        {
            OpenAccountSetup();
        }
    }

    private void TryAddSurfaceTab(ViewSurface surface, Func<UIElement> create)
    {
        try
        {
            var page = create();
            var item = new SelectorBarItem
            {
                Text = Localized("Tab." + ViewSurfaces.Token(surface) + ".Header",
                    BuiltInTabs.Title(ViewSurfaces.Tab(surface))),
                Tag = ViewSurfaces.Token(surface)
            };
            if (Application.Current.Resources.TryGetValue("HisTabStripItemStyle", out var style)
                && style is Style tabStyle)
            {
                item.Style = tabStyle;
            }

            AutomationProperties.SetName(item, ViewSurfaces.AccessibleName(surface));
            WirePage(page);
            MainTabs.Items.Add(item);
            tabPages[item] = page;
            surfaceTabs[surface] = item;
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-" + ViewSurfaces.Token(surface), exception);
        }
    }

    private void OnTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (suppressTabSelection)
        {
            return;
        }

        if (sender.SelectedItem is SelectorBarItem item && tabPages.TryGetValue(item, out var page))
        {
            ShowPage(page, settings: false);
        }
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs args) => SelectSettings();

    private void OnRefreshButtonClick(object sender, RoutedEventArgs args) => RequestRefresh();

    /// <summary>Pages are kept alive and swapped in place, so each tab keeps its own state.</summary>
    private void ShowPage(UIElement page, bool settings)
    {
        PageHost.Content = page;
        SettingsUnderline.Opacity = settings ? 1 : 0;
    }

    private void SelectSettings()
    {
        if (settingsPage is null)
        {
            return;
        }

        suppressTabSelection = true;
        try
        {
            MainTabs.SelectedItem = null;
        }
        finally
        {
            suppressTabSelection = false;
        }

        ShowPage(settingsPage, settings: true);
    }

    /// <summary>The nth tab in reading order, Settings last, as the Ctrl+number shortcuts count them.</summary>
    private void SelectTabByIndex(int index)
    {
        if (onboardingActive)
        {
            return;
        }

        var order = new[] { ViewSurface.Now, ViewSurface.Plan, ViewSurface.Log, ViewSurface.Car }
            .Where(surfaceTabs.ContainsKey)
            .ToList();
        if (index < order.Count)
        {
            SelectSurface(order[index]);
        }
        else if (index == order.Count)
        {
            SelectSettings();
        }
    }

    private void InstallShortcuts()
    {
        try
        {
            RootPanel.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
            for (var number = 1; number <= 9; number++)
            {
                var index = number - 1;
                AddShortcut(VirtualKey.Number1 + index, VirtualKeyModifiers.Control, () => SelectTabByIndex(index));
            }

            AddShortcut(VirtualKey.R, VirtualKeyModifiers.Control, RequestRefresh);
            AddShortcut(VirtualKey.F5, VirtualKeyModifiers.None, RequestRefresh);
            AddShortcut((VirtualKey)0xBC, VirtualKeyModifiers.Control, () =>
            {
                if (!onboardingActive)
                {
                    SelectSettings();
                }
            });
        }
        catch (Exception exception)
        {
            StartupLog.Write("shortcuts", exception);
        }
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            try
            {
                action();
            }
            catch (Exception exception)
            {
                StartupLog.Write("shortcut", exception);
            }
        };
        RootPanel.KeyboardAccelerators.Add(accelerator);
    }

    private void RequestRefresh()
    {
        if (!onboardingActive)
        {
            RefreshRequested?.Invoke();
        }
    }

    private void WirePage(object page)
    {
        switch (page)
        {
            case NowPage now:
                now.SetAmbientMotionAllowed(AppWindow.IsVisible);
                now.NavigateRequested += OnNavigateRequested;
                now.SettingsRequested += OnSettingsRequested;
                now.CommandRequested += OnCommandRequested;
                now.CarSelected += (_, id) => NowCarSelected?.Invoke(id);
                now.LimitEditRequested += OnNowLimitEditRequested;
                now.PlannerOpenPlanRequested += (_, _) => SelectSurface(ViewSurface.Plan);
                now.HomeChargerActionRequested += async (_, action) =>
                {
                    if (action == NowHomeChargerAction.SignIn)
                    {
                        OnSettingsRequested(now, "homeCharging");
                    }
                    else if (action is NowHomeChargerAction.OpenPlan or NowHomeChargerAction.EditPlan)
                    {
                        SelectSurface(ViewSurface.Plan);
                    }
                    else if (lastNowSnapshot?.SelectedCarId is { } selected && Application.Current is App app)
                    {
                        await app.RequestNowChargerActionAsync(selected, action);
                    }
                };
                now.ReceiptActionRequested += (_, action) =>
                {
                    if (action == NowReceiptAction.Verify)
                    {
                        RefreshRequested?.Invoke();
                    }
                    else if (action == NowReceiptAction.Dismiss && lastNowSnapshot?.Receipt?.ReceiptId is { } receiptId
                        && session?.SelectedScope() is { } scope && lastNowSnapshot.SelectedCarId == VehicleId(scope))
                    {
                        DismissCommandReceipt?.Invoke(receiptId);
                    }
                };
                ApplyNow(now, new NowVehicleSnapshot(
                    new NowPlacementContext(null, default(NowCardTelemetry), false),
                    IsSignedIn: false,
                    ReducedMotion: ReducedMotion));
                break;
            case PlanPage plan:
                plan.NavigateRequested += OnNavigateRequested;
                plan.SettingsRequested += OnSettingsRequested;
                plan.HomeChargerActionRequested += async (vehicle, action) =>
                {
                    if (Application.Current is App app)
                    {
                        await app.RequestNowChargerActionAsync(vehicle, action);
                    }
                };
                plan.ApplyAvailability(false, false, false, false);
                plan.ApplySchedules(null, DateTimeOffset.UtcNow);
                plan.ConfigureClimateTemperature(null, null);
                plan.ConfigureClimateHeat(null, null, null, null);
                plan.ApplyFigures(null);
                plan.ApplyError(null);
                break;
            case LogPage log:
                log.NavigateRequested += OnNavigateRequested;
                log.SettingsRequested += OnSettingsRequested;
                log.HistoryRefreshRequested += OnHistoryRefreshRequested;
                log.WindowHandle = WindowNative.GetWindowHandle(this);
                log.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                log.TripPurposeRequested += OnTripPurposeRequested;
                log.TripVisibilityRequested += OnTripVisibilityRequested;
                log.ApplySamples(null);
                log.ApplyTrips(null);
                log.ApplyChargingSessions(null);
                break;
            case CarPage car:
                car.NavigateRequested += OnNavigateRequested;
                car.SettingsRequested += OnSettingsRequested;
                car.ApplyContext(false, false, false, null);
                car.ApplySpecifications(null);
                break;
        }
    }

    private string Localized(string key, string fallback)
    {
        var value = LookUp(trayResources, key);
        return string.IsNullOrEmpty(value) ? fallback : value;
    }

    // The action yields null when the host wired no delegate for it.
    private static async Task<T> InvokeOrDefault<T>(Func<Task<T>?> action, T fallback)
    {
        try
        {
            var pending = action();
            return pending is null ? fallback : await pending.ConfigureAwait(false);
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static SettingsActionResult Unavailable(string what) =>
        SettingsActionResult.Fail($"{what} is not available in this build.");

    /// <summary>
    /// Settings only asks for work; the host's delegates own persistence, transports and updates.
    /// No delegate means an explicit failure, never a claimed success.
    /// </summary>
    private void WireSettingsActions()
    {
        if (settingsPage is null)
        {
            return;
        }

        settingsPage.AccountActionRequested += async (_, args) =>
        {
            if (args.Action == SettingsAccountAction.SignOut && args.Scope == SettingsSignOutScope.Account)
            {
                AbandonSignIn();
            }

            SettingsActionResult result;
            if (args.Action is SettingsAccountAction.Reauthorize or SettingsAccountAction.ForceLogin)
            {
                result = session?.SelectedScope() is { } scope && scope.Provider == args.Provider
                    && scope.AccountId == args.AccountId
                    ? await AuthorizeRemoteCommandsAsync(forceLogin: args.Action == SettingsAccountAction.ForceLogin)
                    : SettingsActionResult.Fail(Localized("Settings.RemoteFeatures.SelectCar",
                        "Sign in and select a car to authorize remote commands."));
            }
            else
            {
                result = await InvokeOrDefault(
                    () => settingsServices?.OnAccountAction?.Invoke(args), Unavailable("Account action"));
            }
            if (args.Action == SettingsAccountAction.SignOut
                && args.Scope == SettingsSignOutScope.Account && !WebView2Profile.Clear())
            {
                result = SettingsActionResult.Fail(result.Message + " Browser data could not be removed yet; it will be cleared before the next embedded sign-in.");
            }
            args.Completion?.TrySetResult(result);
        };
        settingsPage.HomeAssistantRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnHomeAssistant?.Invoke(args), Unavailable("Home Assistant"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.HomeAssistantPairRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnHomeAssistantPair?.Invoke(args), Unavailable("Charger pairing"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.GridKeyRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnGridKey?.Invoke(args), Unavailable("Grid key storage"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.ProviderRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnProvider?.Invoke(args), Unavailable("Provider setup"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.AutomationRunRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnAutomationRun?.Invoke(args), Unavailable("Automation run"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.NotificationTestRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnNotificationTest?.Invoke(args), Unavailable("Test notification"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.DataWipeRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnDataWipe?.Invoke(args), Unavailable("Local data erase"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.HistoryExportRequested += async (_, args) =>
        {
            var fallback = Unavailable("History export");
            var result = await InvokeOrDefault(
                () => settingsServices?.OnHistoryExport?.Invoke(args), fallback.Message);
            args.Completion?.TrySetResult(result);
        };
        settingsPage.UpdateCheckRequested += async (_, args) =>
        {
            var result = await InvokeOrDefault(
                () => settingsServices?.OnUpdateCheck?.Invoke(args), Unavailable("Update check"));
            args.Completion?.TrySetResult(result);
        };
        settingsPage.VehicleSwitchRequested += (_, vehicle) =>
        {
            NowCarSelected?.Invoke(VehicleId(vehicle.Scope));
        };
        settingsPage.VehicleReconnectRequested += (_, vehicle) => StartOnboarding(vehicle);
    }

    /// <summary>The shell and host lookup. The loader argument is unused: see AppStrings.</summary>
    internal static string? LookUp(ResourceLoader? loader, string key) => AppStrings.Find(key);

    private void OnHistoryRefreshRequested(object? sender, EventArgs args) =>
        HistoryRefreshRequested?.Invoke();

    private void OnNavigateRequested(object? sender, ViewSurface surface) =>
        SelectSurface(surface);

    private void OnSettingsRequested(object? sender, string stableId)
    {
        // Now's empty state asks for the account destination. With no car connected, the way to
        // add an account is the sign-in, so it opens there rather than an account list.
        if (stableId == "account" && session is { } host && host.SelectedScope() is null)
        {
            OpenAccountSetup();
            return;
        }

        if (settingsPage is null)
        {
            return;
        }

        SelectSettings();
        settingsPage.SelectDestination(stableId);
    }

    internal void RequestQuickControl(NowCommandRequest request)
    {
        if (lastNowSnapshot is { } snapshot && snapshot.SelectedCarId == request.VehicleId
            && snapshot.CommandIntents?.GetValueOrDefault(request.Control) is { } current
            && current.Command == request.Command && current.Parameters.Count == request.Parameters.Count
            && request.Parameters.All(pair => current.Parameters.GetValueOrDefault(pair.Key) == pair.Value))
        {
            OnCommandRequested(this, request);
            return;
        }

        ShowControlReceipt(request.Control, Localized("QuickControlCapability",
            "This car or account does not allow this command. Nothing was sent."));
    }

    private static readonly string[] TrayCommandKeys =
    [
        TrayCommandCatalog.Lock, TrayCommandCatalog.Unlock, TrayCommandCatalog.StartClimate,
        TrayCommandCatalog.StopClimate, TrayCommandCatalog.StartAirCleaning, TrayCommandCatalog.Flash, TrayCommandCatalog.Honk,
        TrayCommandCatalog.HonkFlash, TrayCommandCatalog.UnlockTrunk,
        TrayCommandCatalog.OpenTailgate, TrayCommandCatalog.CloseTailgate,
        TrayCommandCatalog.CloseWindows, TrayCommandCatalog.VentWindows,
        TrayCommandCatalog.ChargeNow, TrayCommandCatalog.StopCharging,
        TrayCommandCatalog.ChargeTimer, TrayCommandCatalog.ClimateTimer,
        TrayCommandCatalog.DeleteClimateTimer, TrayCommandCatalog.ScheduleOtaTwoHours,
        TrayCommandCatalog.ScheduleOtaEightHours, TrayCommandCatalog.ScheduleOtaTwelveHours,
        TrayCommandCatalog.InstallOta, TrayCommandCatalog.CancelOta,
        TrayCommandCatalog.SaveCurrentLocation
    ];

    private string TrayCommandLabel(string key) => key switch
    {
        TrayCommandCatalog.Lock => Localized("RemoteCommand.Lock", "Lock"),
        TrayCommandCatalog.Unlock => Localized("RemoteCommand.Unlock", "Unlock"),
        TrayCommandCatalog.StartClimate => Localized(
            "RemoteCommand.StartClimate", "Start climate"),
        TrayCommandCatalog.StopClimate => Localized(
            "RemoteCommand.StopClimate", "Stop climate"),
        TrayCommandCatalog.StartAirCleaning => Localized("RemoteCommand.StartPreCleaning", "Start air cleaning"),
        TrayCommandCatalog.Flash => Localized("RemoteCommand.FlashLights", "Flash lights"),
        TrayCommandCatalog.Honk => Localized("RemoteCommand.HonkHorn", "Honk"),
        TrayCommandCatalog.HonkFlash => Localized("RemoteCommand.HonkAndFlash", "Honk and flash"),
        TrayCommandCatalog.UnlockTrunk => Localized("RemoteCommand.UnlockTrunk", "Unlock trunk"),
        TrayCommandCatalog.OpenTailgate => Localized("RemoteCommand.OpenTailgate", "Open tailgate"),
        TrayCommandCatalog.CloseTailgate => Localized("RemoteCommand.CloseTailgate", "Close tailgate"),
        TrayCommandCatalog.CloseWindows => Localized("RemoteCommand.CloseWindows", "Close windows"),
        TrayCommandCatalog.VentWindows => Localized("RemoteCommand.OpenWindows", "Open windows"),
        TrayCommandCatalog.ChargeNow => Localized(
            "RemoteCommand.StartChargingOverride", "Charge now"),
        TrayCommandCatalog.StopCharging => Localized(
            "RemoteCommand.StopChargingOverride", "Stop charging"),
        TrayCommandCatalog.ChargeTimer => Localized(
            "RemoteCommand.SetGlobalChargeTimer", "Set charge timer"),
        TrayCommandCatalog.ClimateTimer => Localized(
            "RemoteCommand.SetClimateTimer", "Set climate timer"),
        TrayCommandCatalog.DeleteClimateTimer => Localized(
            "RemoteCommand.DeleteClimateTimer", "Delete climate timer"),
        TrayCommandCatalog.ScheduleOtaTwoHours =>
            Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 2 h",
        TrayCommandCatalog.ScheduleOtaEightHours =>
            Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 8 h",
        TrayCommandCatalog.ScheduleOtaTwelveHours =>
            Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 12 h",
        TrayCommandCatalog.InstallOta => Localized(
            "RemoteCommand.InstallOtaNow", "Install software now"),
        TrayCommandCatalog.CancelOta => Localized(
            "RemoteCommand.CancelOta", "Cancel software installation"),
        _ => Localized(
            "RemoteCommand.CreateChargeLocationAtCar", "Save current location")
    };

    /// <summary>Rebuilt on every menu open so a row's reason and target follow the live session.</summary>
    private Hisingen.App.Platform.TrayMenuModel BuildTrayCommandModel()
    {
        var scope = session?.SelectedScope();
        if (scope is null || lastNowSnapshot?.IsSignedIn != true || lastNowSnapshot.SelectedCarId != VehicleId(scope))
        {
            return Hisingen.App.Platform.TrayMenuModel.Empty;
        }

        var vehicleId = VehicleId(scope);
        var rows = TrayCommandKeys.Select(key =>
        {
            var fallback = TrayCommandLabel(key);
            var definition = TrayCommandCatalog.Find(key)!;
            var label = definition.Command == CommandCase.ScheduleOta
                ? fallback
                : Localized($"RemoteCommand.{definition.Command}", fallback);
            var row = TrayCommandCatalog.Create(key, vehicleId, label);
            string? reason = row.DisabledReason;
            if (reason is null && (commandRouter is null || ownerVerifier is null || commandSink is null
                || CommandFeature.For(row.Command) is null))
            {
                reason = Localized("QuickControlUnavailable", "Remote commands aren't connected in this session. Nothing was sent.");
            }
            else if (reason is null && commandRouter is { } router && CommandFeature.For(row.Command) is { } mapped)
            {
                try
                {
                    var request = new CommandRequest(row.Command, scope, row.Parameters,
                        AppFeatures.Id(mapped), row.Command.ToString(), false);
                    var availability = router.Describe(request);
                    if (commandSink?.Supports(row.Command, scope) != true)
                    {
                        reason = Localized("QuickControlProviderUnavailable",
                            "The selected car service cannot send this command in this build. Nothing will be sent.");
                    }
                    else
                    {
                        reason = availability.BlockingStatus == CommandStatus.DeniedCapability && availability.GrantAvailable
                            ? (Application.Current as App)?.CommandDiscoveryBlocker() ?? availability.Reason
                            : availability.Blocked ? availability.Reason : null;
                    }
                }
                catch (Exception exception)
                {
                    StartupLog.Write("tray-command-availability", exception);
                    reason = Localized("QuickControlUnavailable", "Remote commands aren't connected in this session. Nothing was sent.");
                }
            }

            return new TrayCommandRequest(row.Command, row.VehicleId, row.Label, row.Parameters,
                reason, row.KeyHint, row.HelpText, row.AccessibilityName);
        }).ToArray();
        return new Hisingen.App.Platform.TrayMenuModel(
            (TrayCommandGroup[])[new TrayCommandGroup(Localized("TrayMenuQuickControls", "Quick Controls"), rows)], [], []);
    }

    /// <summary>The tray only requests work; the same authority and sink handle it as a Now tap.</summary>
    private async void OnTrayCommandRequested(TrayCommandRequest request)
    {
        if (!request.IsEnabled || commandRouter is null || ownerVerifier is null || commandSink is null
            || session?.SelectedScope() is not { } scope || VehicleId(scope) != request.VehicleId)
        {
            ShowCommandNotice(new CommandMessage(Localized("QuickControlNoCar",
                "Select a car first. Nothing was sent.")));
            return;
        }

        if (CommandFeature.For(request.Command) is not { } feature)
        {
            return;
        }

        var commandRequest = new CommandRequest(
            request.Command, scope,
            new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal),
            AppFeatures.Id(feature), request.Command.ToString(),
            RequiresConfirmation: false);
        if (!commandDispatchGate.Wait(0))
        {
            ShowCommandNotice(new CommandMessage(Localized(
                "QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again.")));
            return;
        }

        var sink = new DeliveryRecordingSink(commandSink);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            StartupLog.Write("tray-command", new InvalidOperationException(
                $"command {request.Command} -> {result.Status}"));
            if (session.SelectedScope() == scope)
            {
                ShowCommandNotice(MessageFor(request.Command, result, sink.LastError));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-command", exception);
            if (session?.SelectedScope() == scope)
            {
                ShowCommandNotice(new CommandMessage(Localized("QuickControlFailed", "The command failed.")));
            }
        }
        finally
        {
            commandDispatchGate.Release();
        }
    }

    /// <summary>
    /// Preferred quick-control path. A value the reader still has to choose is never guessed; every
    /// other intent goes through the same authority, verifier and sink as the tray and CLI.
    /// </summary>
    private async void OnCommandRequested(object? sender, NowCommandRequest request)
    {
        if (request.RequiresValue)
        {
            ShowControlReceipt(request.Control, Localized("QuickControlNeedsValue",
                "Choose the setting in Car first. Nothing was sent."));
            return;
        }

        if (commandRouter is null || ownerVerifier is null || commandSink is null || session is null)
        {
            ShowControlReceipt(request.Control, Localized("QuickControlUnavailable",
                "Remote commands aren't connected in this session. Nothing was sent."));
            return;
        }

        var scope = session.SelectedScope();
        if (scope is null || request.VehicleId != VehicleId(scope))
        {
            ShowControlReceipt(request.Control, Localized("QuickControlNoCar",
                "Select a car first. Nothing was sent."));
            return;
        }

        var commandRequest = new CommandRequest(
            request.Command, scope,
            new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal),
            AppFeatures.Id(request.Control switch
            {
                NowQuickControl.Climate => AppFeature.RemoteClimate,
                NowQuickControl.AirCleaning => AppFeature.RemotePreCleaning,
                NowQuickControl.Charging or NowQuickControl.ChargeLimit or NowQuickControl.CurrentLimit
                    => AppFeature.RemoteCharging,
                NowQuickControl.Windows => AppFeature.RemoteWindows,
                NowQuickControl.Locate => AppFeature.RemoteHonkFlash,
                _ => AppFeature.RemoteLocks
            }), request.Command.ToString(),
            RequiresConfirmation: false);
        if (!commandDispatchGate.Wait(0))
        {
            ShowControlReceipt(request.Control, Localized(
                "QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again."));
            return;
        }

        var sink = new DeliveryRecordingSink(commandSink);
        SetControlSending(request.Control, true);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            StartupLog.Write("command", new InvalidOperationException(
                $"command {request.Command} -> {result.Status}"));
            if (session?.SelectedScope() == scope)
            {
                ShowControlReceipt(request.Control, MessageFor(request.Command, result, sink.LastError));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("command", exception);
            if (session?.SelectedScope() == scope)
            {
                ShowControlReceipt(request.Control, Localized("QuickControlFailed",
                    "Hisingen could not send this. Nothing is confirmed."));
            }
        }
        finally
        {
            SetControlSending(request.Control, false);
            commandDispatchGate.Release();
        }
    }

    private static string VehicleId(TripHistoryScope scope) =>
        string.Join((char)31, scope.Provider, scope.AccountId, scope.Vin);

    private async void OnNowLimitEditRequested(object? sender, NowQuickControl control)
    {
        if (lastNowSnapshot is not { SelectedCarId: { } vehicleId } snapshot
            || snapshot.CommandIntents?.GetValueOrDefault(control) is not { NumericRange: { } limits } request)
        {
            return;
        }

        var target = control == NowQuickControl.ChargeLimit;
        var label = target ? Localized("NowControlChargeLimit.Text", "Charge limit")
            : Localized("NowControlCurrentLimit.Text", "Current limit");
        var field = new TextBox
        {
            Header = target ? $"{label} ({limits.Lower}–{limits.Upper}%)" : $"{label} ({limits.Lower}–{limits.Upper} A)",
            InputScope = new InputScope
            {
                Names = { new InputScopeName { NameValue = InputScopeNameValue.Number } }
            }
        };
        var dialog = new ContentDialog
        {
            XamlRoot = RootPanel.XamlRoot,
            Title = label,
            Content = field,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            IsPrimaryButtonEnabled = false
        };
        field.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = LimitStepping.Entry(field.Text, limits) is not null;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && LimitStepping.Entry(field.Text, limits) is { } value)
            {
                OnCommandRequested(this, request with
                {
                    VehicleId = vehicleId,
                    Parameters = new Dictionary<string, string>
                    {
                        [target ? "percent" : "amps"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    }
                });
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-limit-entry", exception);
        }
    }

    private void OnTripPurposeRequested(object? sender, (string TripId, string Purpose) value)
    {
        if (historyStore is null || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        try
        {
            historyStore.Append(scope, HistoryKind.TripPurpose, DateTimeOffset.UtcNow,
                JsonSerializer.Serialize(new { id = value.TripId, purpose = value.Purpose }));
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-purpose", exception);
        }
    }

    private void OnTripVisibilityRequested(object? sender, (string TripId, bool Hidden) value)
    {
        if (historyStore is null || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        try
        {
            historyStore.Append(scope,
                value.Hidden ? HistoryKind.HiddenTrip : HistoryKind.TripPurpose, DateTimeOffset.UtcNow,
                JsonSerializer.Serialize(new { id = value.TripId, hidden = value.Hidden }));
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-visibility", exception);
        }
    }

    /// <summary>
    /// BUG-31: a tap's real outcome is both kept on its control and announced in the shell notice.
    /// Nothing is marked sent unless the authority actually admitted and delivered it.
    /// </summary>
    private void ShowControlReceipt(NowQuickControl control, string text) =>
        ShowControlReceipt(control, new CommandMessage(text));

    private void ShowControlReceipt(NowQuickControl control, CommandMessage message)
    {
        controlReceipts[control] = message;
        ShowCommandNotice(message);
        if (FindPage<NowPage>() is { } now && lastNowSnapshot is { } current)
        {
            ApplyNow(now, current);
        }
    }

    private void ShowCommandNotice(CommandMessage? message)
    {
        noticeMessage = message;
        try
        {
            CommandNoticeText.Text = message?.Text ?? string.Empty;
            CommandNotice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception exception)
        {
            StartupLog.Write("command-notice", exception);
        }
    }

    private CommandMessage MessageFor(CommandCase command, CommandResult result, string? providerError)
    {
        var observable = CommandObservation.CanObserve(command);
        var text = result.Status == CommandStatus.Delivered && !observable
            ? Localized("QuickControlAccepted",
                "The car service accepted this. Hisingen cannot confirm it from the car.")
            : ReceiptWords(result.Status, providerError);
        return observable && result.Status is CommandStatus.Delivered or CommandStatus.UnknownOutcome
            ? new CommandMessage(text, result.ReceiptId, result.Status == CommandStatus.Delivered)
            : new CommandMessage(text);
    }

    /// <summary>
    /// A confirmed send needs no message. One whose window closed stops saying "not yet"; an
    /// uncertain send keeps its own warning.
    /// </summary>
    private CommandMessage? Settled(CommandMessage message) =>
        message.ReceiptId is not { } id ? message : SettlementOf?.Invoke(id) switch
        {
            CommandSettlement.Confirmed => null,
            CommandSettlement.Unconfirmed when message.AwaitsProof => new CommandMessage(
                Localized("QuickControlNotConfirmed",
                    "The car did not confirm this. Check the car before sending it again.")),
            _ => message
        };

    private void SettleCommandMessages()
    {
        foreach (var (control, message) in controlReceipts.ToArray())
        {
            if (Settled(message) is not { } next)
            {
                controlReceipts.Remove(control);
            }
            else
            {
                controlReceipts[control] = next;
            }
        }

        if (noticeMessage is { } shown && Settled(shown) is var settled && settled != shown)
        {
            ShowCommandNotice(settled);
        }
    }

    // The reason the Volvo and Polestar sinks give while no vendor command transport exists.
    private const string VendorTransportUnavailable = "command_transport_unavailable";

    /// <summary>What a command outcome means for the reader. Refusals say why, in words.</summary>
    private string ReceiptWords(CommandStatus status, string? providerError) => status switch
    {
        CommandStatus.UnknownOutcome => Localized("QuickControlUnknown",
            "The command may have reached the car. Check the car before sending it again."),
        CommandStatus.TransportFailed
            when providerError?.StartsWith("rejected:", StringComparison.Ordinal) == true =>
            providerError["rejected:".Length..],
        CommandStatus.Delivered => Localized("QuickControlSent",
            "Sent to the car. It has not confirmed yet."),
        CommandStatus.Observed => Localized("QuickControlConfirmed",
            "Confirmed by the car."),
        CommandStatus.DeniedOptIn => Localized("QuickControlOptIn",
            "Remote commands are off for this feature. Turn them on in Settings. Nothing was sent."),
        CommandStatus.DeniedCapability => Localized("QuickControlCapability",
            "This car or account does not allow this command. Nothing was sent."),
        CommandStatus.DeniedScope => Localized("QuickControlScope",
            "This command is for a different car than the one selected. Nothing was sent."),
        CommandStatus.DeniedParameters => Localized("QuickControlParameters",
            "This command is missing a value. Nothing was sent."),
        CommandStatus.DeniedCooldown => Localized("QuickControlCooldown",
            "Wait a moment before sending this again. Nothing was sent."),
        CommandStatus.DeniedConfirmation => Localized("QuickControlConfirmation",
            "Owner confirmation was not completed. Nothing was sent."),
        CommandStatus.Cancelled => Localized("QuickControlCancelled",
            "Cancelled. Nothing was sent."),
        CommandStatus.TimedOut => Localized("QuickControlTimedOut",
            "Timed out before the car answered. Check the Log before sending again."),
        CommandStatus.TransportFailed when providerError == VendorTransportUnavailable =>
            Localized("QuickControlNoVendorService",
                "The car maker's command service is not connected in this build, so nothing was sent."),
        _ => Localized("QuickControlRefused",
            "The car service refused this command. Nothing was confirmed."),
    };

    /// <summary>Passes a command to the real sink and keeps the provider's refusal reason for the tile.</summary>
    private sealed class DeliveryRecordingSink(IProviderCommandSink inner) : IProviderCommandSink
    {
        public string? LastError { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            inner.Supports(command, scope);

        public async Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters, CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            var delivery = await inner.SendAsync(command, scope, parameters, grant, cancellationToken)
                .ConfigureAwait(false);
            LastError = delivery.Error;
            return delivery;
        }
    }

    private void SelectSurface(ViewSurface surface)
    {
        if (surfaceTabs.TryGetValue(surface, out var item))
        {
            MainTabs.SelectedItem = item;
        }
    }

    /// <summary>Opens a surface from a shell activation such as a jump-list task.</summary>
    public void OpenSurface(ViewSurface surface) => DispatcherQueue.TryEnqueue(() => SelectSurface(surface));

    /// <summary>The host-owned taskbar service receives the TaskbarButtonCreated window message.</summary>
    internal TaskbarProgressService? TaskbarProgress { get; set; }

    private string TooltipFor(string key)
    {
        var localized = Localized(key, string.Empty);
        return string.IsNullOrEmpty(localized) ? staticTrayTooltip : localized;
    }

    private TrayMenuInputs trayMenuInputs = TrayMenuInputs.Empty;

    /// <summary>
    /// Takes the host's latest car, reading and gate data for the tray menu and tooltip. Safe from
    /// any thread; the shell is touched on the window's thread only.
    /// </summary>
    private TrayMenuText TrayText() => new(
        Localized("TrayMenuLocked", "Locked"),
        Localized("TrayMenuUnlocked", "Unlocked"),
        Localized("TrayMenuCheckedFormat", "Checked {0}"),
        Localized("TrayMenuLastKnownReadings", "Last known readings"),
        Localized("TrayMenuJustNow", "just now"),
        Localized("TrayMenuMinutesAgoFormat", "{0} min ago"),
        Localized("TrayMenuHoursAgoFormat", "{0} hr ago"),
        Localized("TrayMenuDaysAgoFormat", "{0} d ago"),
        Localized("TrayMenuChargingFinishFormat", "Charging, finish {0}"));

    /// <summary>Composed when the menu opens so the reading age is current. Quick controls pass the same gates as Now.</summary>
    private global::Hisingen.Domain.TrayMenuModel ComposeTrayMenu() =>
        TrayMenuComposer.Compose(trayMenuInputs, TrayText(), static _ => false, DateTimeOffset.UtcNow);

    /// <summary>
    /// Applies the host's one projection to every read surface. No page derives a value from the
    /// reading here: a missing field stays null and draws as Unavailable.
    /// </summary>
    internal void PresentSession(ShellSnapshot snapshot)
    {
        try
        {
            if (themedVehicle != session?.SelectedScope())
            {
                ApplyTheme();
            }

            trayMenuInputs = snapshot.TrayMenu;
            UpdateTrayStatus(snapshot.Tray, snapshot.Result.Scope);
            if (lastNowSnapshot?.SelectedCarId != snapshot.Now.SelectedCarId)
            {
                controlReceipts.Clear();
                sendingControls.Clear();
            }

            lastNowSnapshot = snapshot.Now;
            if (settingsPage is { } settings)
            {
                settings.SignedIn = snapshot.SignedIn;
                settings.EnabledFeatures = snapshot.EnabledFeatures;
            }

            if (surfaceTabs.Count == 0)
            {
                return;
            }

            if (FindPage<NowPage>() is { } now)
            {
                ApplyNow(now, snapshot.Now);
            }

            var redact = (Application.Current as App)?.PrivacyRedactionEnabled ?? false;
            var locationConsent = preferences?.Get(PreferenceKeys.PersistLocationHistory) ?? false;

            if (FindPage<CarPage>() is { } car)
            {
                car.ApplyContext(
                    snapshot.SignedIn,
                    snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.VehicleIdentity)),
                    snapshot.Supported.Count > 0,
                    snapshot.Supported);
                car.ApplySpecifications(snapshot.Specifications, snapshot.Build);
                car.ApplyPrivacy(redact);
                car.ApplyDetails(snapshot.CarDetails);
                car.ApplyLocationConsent(snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.VehicleLocation)));
            }

            if (FindPage<PlanPage>() is { } plan)
            {
                plan.ApplyAvailability(
                    snapshot.SignedIn,
                    snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.ChargingSchedule))
                        || snapshot.Figures is not null,
                    snapshot.Figures is not null,
                    snapshot.Figures is not null);
                plan.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                if (Application.Current is App scheduleApp)
                {
                    plan.ConfigureScheduleActions(schedule => scheduleApp.MayChangePlanSchedule(schedule, false),
                        schedule => scheduleApp.MayChangePlanSchedule(schedule, true));
                }
                plan.SetCommandDispatcher(snapshot.Now.SelectedCarId is { } planVehicle && Application.Current is App app
                    ? (command, schedule) => app.EditDepartureScheduleAsync(plan, planVehicle, command, schedule) : null);
                plan.ApplySchedules(snapshot.Schedules, DateTimeOffset.UtcNow);
                var climateScope = session?.SelectedScope();
                if (climateScope?.Provider == ProviderRegistry.PolestarProviderName && preferences is { } climatePreferences)
                {
                    plan.ConfigureClimateTemperature(climatePreferences.Get(PreferenceKeys.RemoteClimateTemperature), degrees =>
                    {
                        if (session?.SelectedScope() != climateScope) return;
                        climatePreferences.Set(PreferenceKeys.RemoteClimateTemperature, degrees);
                        SettingsChanged?.Invoke();
                    });
                }
                else
                {
                    plan.ConfigureClimateTemperature(null, null);
                }
                (Application.Current as App)?.ConfigurePlanClimateHeat(plan, climateScope);
                plan.ApplyFigures(snapshot.Figures);
                plan.ApplyError(snapshot.Notice);
                plan.ApplyPlanner(snapshot.Planner);
                plan.ApplyHomeCharger(snapshot.HomeCharger, snapshot.Now.SelectedCarId);
                plan.ApplyReceipt(snapshot.Receipt);
                plan.ApplyReadiness(snapshot.Readiness);
                plan.ApplyPrivacyRedaction(redact);
            }

            if (FindPage<LogPage>() is { } log)
            {
                log.ApplySamples(snapshot.History.Samples);
                log.ApplyTrips(snapshot.History.Trips);
                log.ApplyChargingSessions(snapshot.History.Sessions);
                if (snapshot.History.ReadError is { } error)
                {
                    log.ApplyHistoryReadError(error);
                }

                log.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                log.HistoryRetentionDays = preferences?.Get(PreferenceKeys.HistorySampleRetentionDays);
                log.ApplyHistoryContext(new LogHistoryContext
                {
                    Vin = session?.SelectedScope()?.Vin,
                    VehicleName = snapshot.Build?.ModelName,
                    LocationConsent = locationConsent,
                    SessionDetails = snapshot.History.SessionDetails ?? [],
                    OdometerSamples = snapshot.History.OdometerSamples ?? [],
                    BatteryHealthReadings = snapshot.History.BatteryHealthReadings ?? [],
                    Offline = snapshot.Now.IsOffline,
                    LastRefreshAt = snapshot.Result.Reading is { Snapshot: { } observed }
                        ? observed.FetchedAt
                        : null,
                    StaleReason = snapshot.Now.FreshnessText
                });
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-projection", exception);
        }
    }

    private T? FindPage<T>() where T : UIElement
    {
        foreach (var pair in tabPages)
        {
            if (pair.Value is T typed)
            {
                return typed;
            }
        }

        return null;
    }

    /// <summary>
    /// Shows a Now snapshot with the command receipts this window holds. Every snapshot passes
    /// through here so a receipt survives the next refresh until it is replaced.
    /// </summary>
    private void ApplyNow(NowPage now, NowVehicleSnapshot snapshot)
    {
        if (lastNowSnapshot?.SelectedCarId != snapshot.SelectedCarId)
        {
            controlReceipts.Clear();
            sendingControls.Clear();
        }

        SettleCommandMessages();
        lastNowSnapshot = snapshot with
        {
            ControlFeedback = controlReceipts.Count == 0
                ? null
                : controlReceipts.ToDictionary(pair => pair.Key, pair => pair.Value.Text),
            SendingControls = sendingControls.Count == 0 ? null : sendingControls.ToHashSet(),
            AwaitingControls = controlReceipts.Any(pair => pair.Value.AwaitsProof)
                ? controlReceipts.Where(pair => pair.Value.AwaitsProof)
                    .Select(pair => pair.Key).ToHashSet()
                : null
        };
        now.ApplySnapshot(lastNowSnapshot);
    }

    private void SetControlSending(NowQuickControl control, bool sending)
    {
        var changed = sending ? sendingControls.Add(control) : sendingControls.Remove(control);
        if (!changed)
        {
            return;
        }

        if (lastNowSnapshot is { } current)
        {
            lastNowSnapshot = current with
            {
                SendingControls = sendingControls.Count == 0 ? null : sendingControls.ToHashSet()
            };
        }

        FindPage<NowPage>()?.SetControlSending(control, sending);
    }

    /// <summary>Applies one host-supplied status. A charging-to-idle change starts the completion dwell.</summary>
    private void UpdateTrayStatus(TrayStatusInputs? inputs = null, TripHistoryScope? scope = null)
    {
        if (trayIcon is null)
        {
            return;
        }

        try
        {
            // No inputs means re-evaluate (activation, show, hide), never "the car is at rest".
            var now = DateTimeOffset.UtcNow;
            var status = inputs is { } signals
                ? trayStatus.Update(signals, now, scope is null ? null : VehicleId(scope))
                : trayStatus.Current(now);
            var menu = trayMenuInputs.ChargeFinishAt <= now
                ? trayMenuInputs with { ChargeFinishAt = null }
                : trayMenuInputs;
            var showDetails = preferences?.Get(PreferenceKeys.TrayVehicleTooltip) != false;
            if (!showDetails)
            {
                menu = menu with { HasCar = false, ChargeFinishAt = null };
            }
            trayIcon.SetStatus(
                preferences?.Get(PreferenceKeys.TrayStatusIcon) != false ? status.GlyphKey : TrayGlyphKey.Normal,
                TrayMenuComposer.ComposeTooltip(
                    menu, TrayText(), status.State, TooltipFor(status.TooltipKey), staticTrayTooltip));
            trayStatusTimer?.Stop();
            var deadline = trayStatus.NextChange(now);
            if (showDetails && status.State == TrayState.Charging && menu.ChargeFinishAt is { } finish
                && finish > now && (deadline is null || finish < deadline))
            {
                deadline = finish;
            }

            if (deadline is { } next)
            {
                if (trayStatusTimer is null)
                {
                    trayStatusTimer = DispatcherQueue.CreateTimer();
                    trayStatusTimer.IsRepeating = false;
                    trayStatusTimer.Tick += (_, _) => UpdateTrayStatus();
                }

                trayStatusTimer.Interval = next - now;
                trayStatusTimer.Start();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-status", exception);
        }
    }

    /// <summary>Shows the expanded window. The host drives shell state through the controller.</summary>
    public void ShowExpanded()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                AppWindow.SetPresenter(expandedPresenter);
                AppWindow.IsShownInSwitchers = true;
                RestoreExpanded();
                FindPage<NowPage>()?.SetAmbientMotionAllowed(true);
                UpdateTrayStatus();
            }
            catch (Exception exception)
            {
                StartupLog.Write("panel-expanded", exception);
            }
        });
    }

    /// <summary>Hides the expanded window when the transient panel takes over.</summary>
    internal void HideForPanel()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (quitting || Content is null)
                {
                    return;
                }

                FindPage<NowPage>()?.SetAmbientMotionAllowed(false);
                AppWindow.Hide();
                UpdateTrayStatus();
            }
            catch (NullReferenceException)
            {
                // The native window was already released. That is a no-op, but note it once so a
                // genuine regression is still visible instead of filling the log on every hide.
                if (!panelHideAfterCloseNoted)
                {
                    panelHideAfterCloseNoted = true;
                    StartupLog.Write("panel-hide-after-close",
                        new InvalidOperationException("The expanded window was already closed."));
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("panel-hide", exception);
            }
        });
    }

    internal void CloseForQuit()
    {
        quitting = true;
        Close();
    }

    private void RestoreExpanded()
    {
        if (expandedPresenter.State == OverlappedPresenterState.Minimized)
        {
            expandedPresenter.Restore();
        }

        Activate();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (quitting || trayIcon?.IsRegistered != true)
        {
            return;
        }

        args.Cancel = true;
        TaskbarProgress?.Clear();
        HideForPanel();
    }

    private void InstallTrayRestartHook()
    {
        try
        {
            trayRestartMessage = RegisterWindowMessage("TaskbarCreated");
            if (trayRestartMessage != 0)
            {
                trayRestartHooked = SetWindowSubclass(
                    WindowNative.GetWindowHandle(this), trayRestartProcedure, 2, 0);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-restart-hook", exception);
        }
    }

    private void RemoveTrayRestartHook()
    {
        if (!trayRestartHooked)
        {
            return;
        }

        try
        {
            RemoveWindowSubclass(WindowNative.GetWindowHandle(this), trayRestartProcedure, 2);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-restart-hook", exception);
        }
        finally
        {
            trayRestartHooked = false;
        }
    }

    private nint OnTrayRestartMessage(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        TaskbarProgress?.HandleMessage(message);
        if (trayRestartMessage != 0 && message == trayRestartMessage)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    ExplorerRestarted?.Invoke();
                }
                catch (Exception exception)
                {
                    StartupLog.Write("tray-restart", exception);
                }
            });
        }

        var result = DefSubclassProc(window, message, wParam, lParam);
        if (message == WmGetMinMaxInfo && lParam != 0)
        {
            ApplyMinimumTrackSize(window, lParam);
        }

        return result;
    }

    /// <summary>Writes the minimum window size (MINMAXINFO.ptMinTrackSize) scaled for the window's monitor.</summary>
    private static void ApplyMinimumTrackSize(nint window, nint minMaxInfo)
    {
        try
        {
            var scale = TrayIcon.GetWindowDpi(window) / 96d;
            Marshal.WriteInt32(minMaxInfo, 24, (int)Math.Round(MinimumWidthDip * scale));
            Marshal.WriteInt32(minMaxInfo, 28, (int)Math.Round(MinimumHeightDip * scale));
        }
        catch (Exception exception)
        {
            StartupLog.Write("min-size", exception);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal NativeRect Monitor;
        internal NativeRect Work;
        internal uint Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private delegate nint SubclassProcedure(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure callback, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);
}
