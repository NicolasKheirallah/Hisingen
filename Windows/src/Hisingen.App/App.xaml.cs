using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App : Application
{
    private const string InstanceKey = "Hisingen.Windows";

    // Must match the SchemaVersion constants in VehicleHistoryStore and TripHistoryStore.
    private const int VehicleHistoryStoreSchemaVersion = 4;
    private const int TripHistoryStoreSchemaVersion = 2;

    // A forwarded command may wait on a confirmation prompt, so the second launch waits this long.
    private static readonly TimeSpan CliReplyTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CliDispatchTimeout = TimeSpan.FromMinutes(2);

    /// <summary>Exit code for a CLI launch. Read by a custom Main once the XAML-generated Main is disabled.</summary>
    internal static int ProcessExitCode { get; private set; }

    private MainWindow? window;
    private CompactPanelWindow? compactPanel;
    private CompactPanelController? panelController;
    private ShellViewModel? shell;
    private Window? recoveryWindow;
    private DispatcherQueue? dispatcher;
    private AppInstance? currentInstance;
    private SystemPowerWatcher? powerWatcher;
    private PolestarImageClient? carImages;
    private VehicleImageCache? carImageCache;
    private readonly HashSet<string> carImageRequests = new(StringComparer.Ordinal);
    private IAutomationOccurrenceLedger? automationOccurrences;
    private PreferencesStore? preferences;
    private VehicleHistoryStore? history;
    private TripHistoryStore? trips;
    private DpapiCredentialStore? credentials;
    private OAuthCallbackAuthority? oauthAuthority;
    private SignInCoordinator? signIn;
    private InteractiveSignInHost? interactiveSignIn;
    private PolestarProvider? polestarProvider;
    private PolestarCommandClient? polestarCommandClient;
    private PolestarCommandCapabilitySnapshot? polestarCommandCapabilities;
    private TripHistoryScope? polestarCapabilityFailure;
    private VolvoProvider? volvoProvider;
    private sealed record VolvoCommandCapabilities(TripHistoryScope Scope, DateTimeOffset ReadAt,
        IReadOnlySet<CommandCase> Commands)
    {
        public bool IsCurrent(TripHistoryScope scope, DateTimeOffset now) =>
            Scope == scope && ReadAt <= now && now - ReadAt < TimeSpan.FromMinutes(15);
    }
    private VolvoCommandCapabilities? volvoCommandCapabilities;
    private VolvoSignInHost? volvoSignIn;
    private AccountSessions? accounts;
    private HistoryRetentionPolicy? retention;
    private CommandReceiptStore? receipts;
    private HomeAssistantSessionHost? homeAssistantSession;
    private AutomationHost? automation;
    private TripHistoryScope? automationScope;
    private AutomationRuleStore? automationRules;
    private VehicleRefreshCoordinator? refresh;
    private ProviderRegistry? providers;
    private AppLifecycleCoordinator? lifecycle;
    private CommandAuthority? commands;
    private CommandRouter? commandRouter;
    private IOwnerVerifier? ownerVerifier;
    private IProviderCommandSink? commandSink;
    private VehicleSessionHost? session;
    private TelemetryRecorder? recorder;
    private NativeNotificationPublisher? notifications;
    private OAuthProtocolRegistration? protocolRegistration;
    private bool notificationRegistrationUnavailable;
    private CliCommandHost? cliCommandHost;
    private bool cliCommandHostUnavailable;
    // AppInstance registration is atomic, but two launches that arrive together can both
    // observe themselves as current. This per-user file lock closes that window before any
    // store, hotkey or pipe is opened.
    private FileStream? instanceLease;
    private readonly TaskCompletionSource<bool> startupReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Startup milestones and the UI-stall watchdog. The clock starts with the App fields,
    // before the constructor body, so the first delta covers the earliest constructor work.
    private readonly Stopwatch startupClock = Stopwatch.StartNew();
    private long startupLastMilestoneMs;
    private int firstSnapshotMilestoneLogged;
    private DispatcherTimer? uiStallTimer;
    private long uiStallNextDueTimestamp;
    private bool uiStallWindowHooked;
    private readonly SemaphoreSlim cliDispatchGate = new(1, 1);
    private KeepAwakeController? keepAwake;
    private DispatcherTimer? keepAwakeTimer;
    private FloatingChargingPanel? floatingPanel;
    private TaskbarProgressService? taskbarProgress;
    private Task startupAccountRestore = Task.CompletedTask;
    private Task startupHomeAssistantRestore = Task.CompletedTask;
    private Task startupEnergyProvidersRestore = Task.CompletedTask;
    private long jumpListGeneration = long.MinValue;
    // Roots the UISettings that owns the AnimationsEnabledChanged subscription; without a managed
    // reference the event source can be collected and reduced-motion changes stop propagating.
    private Windows.UI.ViewManagement.UISettings? animationSettings;
    private WindowsPackageUpdater? packageUpdater;
    private ResourceLoader? shellResources;
    private readonly FileLog? fileLog;
    private LaunchAtLoginController? launchAtLogin;
    private RefreshScheduler? schedule;
    private GlobalHotkey? panelHotkey;
    private HotkeyManager? hotkeyManager;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ReadingSnapshot> lastReadingByVin = new(StringComparer.Ordinal);

    // One projection per refresh. It is the only object handed to the read surfaces, so the tray,
    // the pages and the compact panel cannot disagree about which reading they are showing.
    private long refreshPresentationRevision;

    // Set only by a completed interactive sign-in. Settings must not claim an account from a
    // cached car alone, nor from a preference that could have been imported from another machine.
    private bool accountPresent;

    // A restored account is an upgrade path: it has already passed setup on an earlier launch and
    // must not be sent through the one-time pass again.
    private bool restoredAccountAtStartup;
    private bool setupPassRequested;

    // Stored only here: the pass is a one-time gate, never a sign-in or consent grant by itself.
    private static readonly PreferenceDescriptor<bool> SetupPassCompleteKey =
        new("setup_pass_complete", false, value => value, transferable: false);

    // The saved control list defaults to every case so a capability can light a tile without a
    // separate settings write. An intentional empty value still means no controls.
    internal static readonly PreferenceDescriptor<string> NowControlsKey =
        new("now_quick_controls", NowQuickControls.Serialize(NowQuickControls.Defaults),
            value => NowQuickControls.Serialize(NowQuickControls.ParseStored(value)), transferable: false);

    /// <summary>The pre-parity key. Read once at startup so an upgrade keeps the reader's order.</summary>
    internal static readonly PreferenceDescriptor<string> LegacyNowControlsKey =
        new("now_controls", string.Empty,
            value => value ?? string.Empty, transferable: false);

    internal static readonly PreferenceDescriptor<string> TrayControlsKey =
        new(Identifier("tray_controls", "tray controls preference"),
            TrayQuickControls.Serialize(TrayQuickControls.Defaults),
            value => TrayQuickControls.Serialize(TrayQuickControls.ParseStored(value)), transferable: false);

    private static string Identifier(string key, string fallback) => key;

    private void ShowNowMessage(string key, string fallback) => ShowNowText(Localized(key, fallback));

    /// <summary>For a message already localized and formatted; looking it up again by key would
    /// put the unformatted resource back.</summary>
    private void ShowNowText(string text) =>
        UpdatePresentation(previous => previous with
        {
            Now = previous.Now with { IsLoading = false, ErrorText = text }
        });

    /// <summary>Raised for a host that owns telemetry; no data is read or invented by the app.</summary>
    public event Action? RefreshRequested;

    /// <summary>
    /// Raised once after a fresh sign-in when the one-time setup pass has not been seen. The host
    /// owns the page; the app only decides whether the pass is due and records its completion.
    /// </summary>
    public event Action<SetupPassLaunch>? SetupPassRequested;

    /// <summary>Raised when the reader asks for Polestar remote-command authorization in the pass.</summary>
    public event Action? RemoteAuthorizationRequested;

    /// <summary>Raised when a restored session reports an expired sign-in at launch.</summary>
    public event Action? SessionExpired;

    /// <summary>Raised when the saved panel size or density changes. The host applies the preset.</summary>
    public event Action<ShellLayoutPreset>? ShellPresetChanged;

    public App()
    {
        // Install the crash hooks and log sink before InitializeComponent: Install needs only
        // the Application event surface (available after the base constructor) and a FileLog,
        // neither depends on the XAML resources InitializeComponent loads, so a XAML failure
        // is captured instead of falling in the pre-install blind window.
        try
        {
            var log = UnhandledExceptionHooks.Install(this, Path.Combine(DataDirectory, "Logs"));
            fileLog = log;
            StartupLog.Sink = line => log.Warning("app", line);
            StartupLog.InfoSink = line => log.Info("app", line);
        }
        catch (Exception exception)
        {
            // Without a log folder the app still runs; failures go to stderr only.
            StartupLog.Write("file-log", exception);
        }

        LogStartupMilestone("startup-hooks");
        LogStartupVersion();
        InitializeComponent();
        LogStartupMilestone("startup-xaml");

        // The Volvo sign-in asks the reader's Settings opt-in when a request starts. The closure
        // reads the store lazily, so it is valid before InitializeSubsystems opens preferences.
        VolvoSignInHost.RestrictedScopesWanted = () =>
            preferences?.Get(SettingsParityPreferences.RestrictedVolvoScopes) == true;

        // Theme brushes are applied by MainWindow.Start() / CompactPanelWindow.ShowNear(), after
        // XAML construction succeeds. RequestedTheme is deliberately left alone so the system
        // appearance stays in charge and the app still opens if a resource lookup fails.
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            // Shell jumps need a stable AppUserModelID before any window or taskbar button exists.
            JumpListService.SetAppId();

            if (window is not null || recoveryWindow is not null)
            {
                ShowExpanded();
                return;
            }

            // Single-instance first: a second launch hands off before any store is opened, migrated,
            // erased or pruned.
            var commandLine = Environment.GetCommandLineArgs().Skip(1).ToArray();
            var cliRequested = CliInvocation.IsCliInvocation(commandLine);
            if (!await RegisterSingleInstanceAsync(cliRequested))
            {
                return;
            }

            InitializeSubsystems();
            TryRun("preference-aliases", MigrateSettingsAliases);
            LogStartupMilestone("startup-subsystems");
            if (cliRequested)
            {
                // A CLI invocation is a one-shot command; no GUI window is needed.
                startupAccountRestore = RestoreAccountsAsync();
                await ObserveStartupRestoreAsync(startupAccountRestore, "account-restore");
                using var timeout = new CancellationTokenSource(CliDispatchTimeout);
                ProcessExitCode = await RunCliInvocationAsync(
                    commandLine, Console.Out, Console.Error, timeout.Token);
                Exit();
                return;
            }

            await StartCliCommandHostAsync();
            LogStartupMilestone("startup-cli-host");
            CreateWindow();
            LogStartupMilestone("startup-window");
            StartUiStallWatchdog();
            ObserveFirstSnapshot();
            ScheduleDeferredResourceCoverage();
            await ObserveStartupRestoreAsync(startupAccountRestore, "account-restore");
            await ObserveStartupRestoreAsync(
                startupHomeAssistantRestore,
                Identifier("home-charger-restore", "home charger restore"));
            await ObserveStartupRestoreAsync(
                startupEnergyProvidersRestore,
                Identifier("energy-provider-restore", "energy provider restore"));
            startupReady.TrySetResult(true);
            if (notificationRegistrationUnavailable && OAuthProtocolRegistration.HasPackagedIdentity())
            {
                ReportFailure(
                    Identifier("notification-registration", "notification registration"), Localized(
                    "NotificationRegistrationUnavailable",
                    "Windows notifications could not be registered. The app remains usable, but banner activation is unavailable."));
            }
            if (cliCommandHostUnavailable)
            {
                ReportFailure(Identifier("cli-registration", "CLI registration"), Localized(
                    "CliRegistrationUnavailable",
                    "Command-line handoff is unavailable. The app can still be used from its window."));
            }

            var activation = currentInstance?.GetActivatedEventArgs();
            if (activation is { Kind: ExtendedActivationKind.Protocol }
                && TryProtocolUri(activation, out var callback))
            {
                await HandleProtocolActivationAsync(callback);
            }
            else if (activation is { Kind: ExtendedActivationKind.Protocol })
            {
                ShowProtocolActivationFailure();
            }
            else
            {
                TryHandleJumpActivation(commandLine.FirstOrDefault(
                    token => JumpListTokens.TryParseToken(token, out _)));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("launch", exception);
            ShowRecoveryWindow();
            startupReady.TrySetResult(false);
        }
    }

    // The one data-directory resolution (see AppDataDirectory for the HISINGEN_DATA_DIR
    // override and its trust boundary); every store, log and cache path derives from here.
    private static string DataDirectory => AppDataDirectory.Current;

    /// <summary>One startup-version payload: this process and the file version of the
    /// executable image it is actually running, so a log can be chained to its binary
    /// without hashing the exe. The fallback spellings keep the line honest when the
    /// version resource cannot be read.</summary>
    internal static string FormatStartupVersion(int processId, string? fileVersion) =>
        FormattableString.Invariant(
            $"pid={processId} fileVersion={(string.IsNullOrWhiteSpace(fileVersion) ? "unknown" : fileVersion.Trim())}");

    /// <summary>
    /// Records the running exe's file version and this process id once, immediately after the
    /// log sink is installed. The version lookup is guarded separately from StartupLog.Info
    /// (which never throws) so a failure to read the version resource degrades the line to
    /// "unknown" instead of becoming a startup failure, and a logging fault reports to
    /// Debug only, exactly like LogStartupMilestone.
    /// </summary>
    private void LogStartupVersion()
    {
        try
        {
            string? fileVersion = null;
            try
            {
                var executable = Environment.ProcessPath
                    ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(executable))
                {
                    fileVersion = FileVersionInfo.GetVersionInfo(executable).FileVersion;
                }
            }
            catch (Exception)
            {
                fileVersion = null;
            }

            StartupLog.Info("startup-version",
                FormatStartupVersion(Environment.ProcessId, fileVersion));
        }
        catch (Exception exception)
        {
            Debug.WriteLine("StartupLog: startup-version failed (" + exception.GetType().Name + ")");
        }
    }

    private ResolvedHomeTimeZone AppHomeTimeZone() =>
        AppDisplayPreferences.ResolveHomeTimeZone(preferences);

    private static void TryRun(string stage, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            StartupLog.Write(stage, exception);
        }
    }

    /// <summary>
    /// Logs one startup milestone with its delta and cumulative time. StartupLog.Info never
    /// throws (a missing sink just falls back to Debug/stderr); the guard here keeps the
    /// timing arithmetic itself from ever becoming a startup failure, and reports to Debug
    /// only so a logging fault cannot recurse into the log it failed to write.
    /// </summary>
    private void LogStartupMilestone(string stage)
    {
        try
        {
            var cumulativeMs = startupClock.ElapsedMilliseconds;
            var previousMs = Interlocked.Exchange(ref startupLastMilestoneMs, cumulativeMs);
            var deltaMs = Math.Max(0, cumulativeMs - previousMs);
            StartupLog.Info(stage, StartupLog.FormatStartupMilestone(deltaMs, cumulativeMs));
        }
        catch (Exception exception)
        {
            Debug.WriteLine("StartupLog: milestone failed (" + exception.GetType().Name + ")");
        }
    }

    /// <summary>
    /// Notes the first applied snapshot once. The unavailable snapshot is enqueued at Normal
    /// priority during window creation, so a Low item queued after the window runs after it;
    /// the bounded poller is only the fallback for a dropped enqueue or no snapshot yet.
    /// </summary>
    private void ObserveFirstSnapshot()
    {
        try
        {
            if (Volatile.Read(ref firstSnapshotMilestoneLogged) != 0)
            {
                return;
            }

            var queue = dispatcher ?? DispatcherQueue.GetForCurrentThread();
            if (queue is null || !queue.TryEnqueue(DispatcherQueuePriority.Low, CheckFirstSnapshotOnDispatcher))
            {
                // The poller owns a catch-all that logs, so discarding its task loses no fault.
                _ = ObserveFirstSnapshotPolledAsync();
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine("StartupLog: first-snapshot observer failed (" + exception.GetType().Name + ")");
        }
    }

    private void CheckFirstSnapshotOnDispatcher()
    {
        try
        {
            if (lastSnapshot is not null)
            {
                LogFirstSnapshotMilestone();
            }
            else
            {
                // See ObserveFirstSnapshot: the poller's catch-all owns any fault.
                _ = ObserveFirstSnapshotPolledAsync();
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine("StartupLog: first-snapshot check failed (" + exception.GetType().Name + ")");
        }
    }

    private async Task ObserveFirstSnapshotPolledAsync()
    {
        try
        {
            // 600 x 50 ms bounds the fallback at 30 s; the unavailable snapshot normally
            // lands before this ever runs. Giving up leaves the gap between the window
            // milestone and any later refresh as the evidence.
            for (var attempt = 0; attempt < 600 && lastSnapshot is null; attempt++)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }

            if (lastSnapshot is not null)
            {
                LogFirstSnapshotMilestone();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("startup-first-snapshot", exception);
        }
    }

    private void LogFirstSnapshotMilestone()
    {
        if (Interlocked.Exchange(ref firstSnapshotMilestoneLogged, 1) == 0)
        {
            LogStartupMilestone("startup-first-snapshot");
        }
    }

    /// <summary>
    /// Starts the UI-stall watchdog after the window is shown. Every ten seconds the tick
    /// enqueues one Low-priority probe; the probe reports the tick lateness (the UI thread
    /// was blocked past the due time) and its own queue delay (Low was starved behind other
    /// work) in a single warning when either exceeds the threshold. A healthy UI logs
    /// nothing and the probe is one queue item per tick.
    /// </summary>
    private void StartUiStallWatchdog()
    {
        try
        {
            if (uiStallTimer is not null || window is null)
            {
                return;
            }

            uiStallTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            uiStallTimer.Tick += OnUiStallTimerTick;
            uiStallNextDueTimestamp = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 10;
            // Quit closes the window for real (close-to-tray cancels the close), so Closed
            // is the quit signal available from this partial; process exit ends the timer.
            window.Closed += OnUiStallWindowClosed;
            uiStallWindowHooked = true;
            uiStallTimer.Start();
        }
        catch (Exception exception)
        {
            // The watchdog is diagnostic only: it must never block or fail startup, and a
            // Debug note avoids file-log spam from a watchdog that cannot even start.
            Debug.WriteLine("StartupLog: ui-stall watchdog start failed (" + exception.GetType().Name + ")");
        }
    }

    private void OnUiStallWindowClosed(object sender, WindowEventArgs args)
    {
        try
        {
            uiStallTimer?.Stop();
            uiStallTimer = null;
            if (uiStallWindowHooked && sender is Window closedWindow)
            {
                closedWindow.Closed -= OnUiStallWindowClosed;
                uiStallWindowHooked = false;
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine("StartupLog: ui-stall watchdog stop failed (" + exception.GetType().Name + ")");
        }
    }

    private void OnUiStallTimerTick(object? sender, object? args)
    {
        try
        {
            var tickTimestamp = Stopwatch.GetTimestamp();
            var tickDelayMs = (long)Math.Max(
                0, Stopwatch.GetElapsedTime(uiStallNextDueTimestamp, tickTimestamp).TotalMilliseconds);
            uiStallNextDueTimestamp = tickTimestamp + Stopwatch.Frequency * 10;
            var enqueuedAt = DateTimeOffset.UtcNow;
            var queue = dispatcher ?? DispatcherQueue.GetForCurrentThread();
            queue?.TryEnqueue(
                DispatcherQueuePriority.Low,
                () => ReportUiStallIfDelayed(tickDelayMs, enqueuedAt, tickTimestamp));
        }
        catch (Exception exception)
        {
            // Debug only: a watchdog that reports its own faults at stall severity would
            // spam the log precisely while the UI is already struggling.
            Debug.WriteLine("StartupLog: ui-stall probe failed (" + exception.GetType().Name + ")");
        }
    }

    private void ReportUiStallIfDelayed(long tickDelayMs, DateTimeOffset enqueuedAt, long enqueuedTimestamp)
    {
        try
        {
            var queueDelayMs = (long)Math.Max(
                0, Stopwatch.GetElapsedTime(enqueuedTimestamp, Stopwatch.GetTimestamp()).TotalMilliseconds);
            if (StartupLog.ShouldLogUiStall(tickDelayMs, queueDelayMs))
            {
                StartupLog.Write(
                    "ui-stall",
                    new TimeoutException(StartupLog.FormatUiStall(
                        tickDelayMs, queueDelayMs, enqueuedAt, DateTimeOffset.UtcNow)));
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine("StartupLog: ui-stall report failed (" + exception.GetType().Name + ")");
        }
    }

    /// <summary>
    /// Runs the shared pre-open guard for one SQLite store. Only the guard's action is logged, never
    /// the path, so no user folder reaches the log.
    /// </summary>
    private static bool CanOpenStore(string path, int supportedVersion, string stage)
    {
        var preexisting = File.Exists(path);
        var guard = DatabaseGuard.Prepare(path, supportedVersion, preexisting);
        if (guard.CanOpen)
        {
            return true;
        }

        StartupLog.Write(stage, new InvalidOperationException($"Store not opened: {guard.Action}."));
        return false;
    }

    private void Enqueue(Action action)
    {
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(() => Safe(action));
            return;
        }

        Safe(action);
    }

    private static void Safe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            StartupLog.Write("dispatch", exception);
        }
    }

    /// <summary>The host's own strings, resolved through the same dotted-key helper as the shell.</summary>
    private string Localized(string key, string fallback)
    {
        var value = MainWindow.LookUp(shellResources, key);
        return string.IsNullOrEmpty(value) ? fallback : value;
    }

    /// <summary>
    /// Applies the stored language through the one Platform helper, never a parallel copy. An
    /// absent or "system" choice leaves the system language in charge.
    /// </summary>
    private void ApplyInterfaceLanguage()
    {
        string? choice;
        try
        {
            choice = preferences?.Get(PreferenceKeys.InterfaceLanguage);
        }
        catch (Exception exception)
        {
            StartupLog.Write("interface-language-read", exception);
            return;
        }

        AppLanguage.ApplyPreference(choice);
    }

    private string Localized(string key, string format, object argument)
    {
        var value = MainWindow.LookUp(shellResources, key);
        return string.IsNullOrEmpty(value)
            ? string.Format(CultureInfo.InvariantCulture, format, argument)
            : string.Format(CultureInfo.CurrentCulture, value, argument);
    }

    private string Localized(string key, string format, object first, object second)
    {
        var value = MainWindow.LookUp(shellResources, key);
        return string.IsNullOrEmpty(value)
            ? string.Format(CultureInfo.InvariantCulture, format, first, second)
            : string.Format(CultureInfo.CurrentCulture, value, first, second);
    }
}
