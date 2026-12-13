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
    private readonly Dictionary<ViewSurface, UIElement> builtInPages = new();
    private TabComposition tabComposition = TabComposition.Default;
    private string tabCompositionJson = string.Empty;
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
    private Action<string>? startupMilestoneProbe;

    // The last Now snapshot shown and the quick-control results it carries. A tap replaces its own
    // receipt; the Now page shows it in place of the control's state.
    private NowVehicleSnapshot? lastNowSnapshot;
    private readonly Dictionary<NowQuickControl, CommandMessage> controlReceipts = new();
    private readonly HashSet<NowQuickControl> sendingControls = new();
    private CommandMessage? noticeMessage;

    /// <summary>The shell notice currently drawn and the one the reader dismissed. A new
    /// condition (retained, stale, expired) gets its own banner after a dismissal.</summary>
    private string? shellNoticeKey;
    private string? dismissedShellNoticeKey;
    private NoticeContent? shellNoticeContent;

    /// <summary>Words about one send. A receipt id lets a later snapshot settle them.</summary>
    // CardText is the short form a control card shows when the shell notice carries the sentence.
    private sealed record CommandMessage(
        string Text, string? ReceiptId = null, bool AwaitsProof = false, string? CardText = null);

    /// <summary>The host's answer for a filed receipt; null when it holds none.</summary>
    internal Func<string, CommandSettlement?>? SettlementOf { get; set; }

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

    /// <summary>Set by the host: verifies Developer Portal credentials and records the account.
    /// Kept as a callback so the window never owns a provider or a client secret.</summary>
    internal Func<string, string, Task<(bool Ok, string Message)>>? ConnectDataPortalAsync;

    // Not readonly: saving a Volvo registration on the sign-in page rebuilds the host in place.
    private VolvoSignInHost? volvoSignIn;
    private string pendingAccountId = AccountSessions.DefaultAccountId;
    private string? pendingPolestarVin;

    /// <summary>Raised after Settings stores a value the host projects, such as consent.</summary>
    internal event Action? SettingsChanged;

    /// <summary>Raised when Settings changes the floating-panel auto-show preference.</summary>
    internal event Action? FloatingAutoShowChanged;

    /// <summary>Shows an actionable failure in the existing command notice area.</summary>
    internal void ShowFailureNotice(string stage, string message)
    {
        ShowCommandNotice(new CommandMessage(message));
        // P3-38: the failure notice lives above the page, so bring a scrolled page back to it.
        ScrollCurrentPageToTop();
    }

    private readonly LaunchAtLoginController? launchAtLogin;
    private readonly FileLog? diagnostics;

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
        InteractiveSignInHost? remoteSignIn = null,
        Action<string>? startupMilestone = null)
    {
        startupMilestoneProbe = startupMilestone;
        InitializeComponent();
        startupMilestoneProbe?.Invoke("startup-window-xaml");
        ShellNoticeBanner.Dismissed += OnShellNoticeDismissed;
        ShellNoticeBanner.HelpRequested += OnShellNoticeHelpRequested;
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

        startupMilestoneProbe?.Invoke("startup-window-tray");
        if (Application.Current is App host)
        {
            host.SetupPassRequested += OnSetupPassRequested;
            host.RemoteAuthorizationRequested += OnRemoteAuthorizationRequested;
            host.SessionExpired += OnSessionExpired;
        }

        trayRestartProcedure = OnTrayRestartMessage;
        InstallTrayRestartHook();
        // Install the session-end hook now, not lazily on first show (RestoreExpanded):
        // a shutdown before the first show must still quit instead of hiding to the tray.
        // EnsureSessionEndHook is idempotent, so the later call remains a no-op.
        EnsureSessionEndHook();
        ConfigureTitleBar();
        InstallShortcuts();
        startupMilestoneProbe?.Invoke("startup-window-ctor-tail");

        // No theme work here. The palette is applied by Start() once XAML construction succeeds,
        // so a resource lookup failure cannot stop the window from opening.

        AppWindow.Closing += OnClosing;
        AppWindow.Changed += OnAppWindowChanged;
        Closed += (_, _) =>
        {
            // Last chance to write a frame still waiting on the debounce (quit and
            // session-end paths flush earlier; this covers every other close). Never-throw.
            FlushPendingFrame();
            if (appearance is { } service)
            {
                service.AppearanceChanged -= OnAppearanceChanged;
                service.Dispose();
                appearance = null;
            }

            trayStatusTimer?.Stop();
            trayIcon?.Dispose();
            RemoveTrayRestartHook();
            RemoveSessionEndHook();
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                // Ambient motion belongs to the focused window; an inactive window is not a
                // reason to keep animating. Minimized and merely unfocused both stop it.
                FindPage<NowPage>()?.SetAmbientMotionAllowed(false);
                UpdateWindowMotion(active: false);
                WindowDeactivated?.Invoke();
            }
            else
            {
                FindPage<NowPage>()?.SetAmbientMotionAllowed(true);
                UpdateWindowMotion(shown: true, active: true);
                FlushHiddenPresent();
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

    public void Start()
    {
        // Size first, so the first Activate shows the finished window instead of a jump.
        ApplyInitialSizeFromMonitor();
        startupMilestoneProbe?.Invoke("startup-window-size");

        // XAML uses static fallback colours so construction cannot fail on a resource lookup.
        // Apply the system palette only now that the window exists and appearance is tracked.
        SubscribeAppearanceChanges();
        ApplyTheme();
        startupMilestoneProbe?.Invoke("startup-window-theme");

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

        startupMilestoneProbe?.Invoke("startup-window-pages");
        UpdateTrayStatus();

        // An explicit cold launch always shows the window. Tray residency begins only when the
        // reader closes the window to the tray (OnClosing); returning silently here left a
        // launched app with no visible surface whenever the tray icon registered.
        try
        {
            ShowExpanded();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-fallback", exception);
        }

        startupMilestoneProbe?.Invoke("startup-window-show-queued");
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

    /// <summary>The shell and host lookup. The loader argument is unused: see AppStrings.</summary>
    internal static string? LookUp(ResourceLoader? loader, string key) => AppStrings.Find(key);

    /// <summary>The host-owned taskbar service receives the TaskbarButtonCreated window message.</summary>
    internal TaskbarProgressService? TaskbarProgress { get; set; }
}
