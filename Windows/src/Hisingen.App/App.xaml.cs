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
    private const int VehicleHistoryStoreSchemaVersion = 3;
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
    private HomeAssistantClient? homeAssistant;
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
    private readonly TaskCompletionSource<bool> startupReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim cliDispatchGate = new(1, 1);
    private KeepAwakeController? keepAwake;
    private DispatcherTimer? keepAwakeTimer;
    private FloatingChargingPanel? floatingPanel;
    private TaskbarProgressService? taskbarProgress;
    private Task startupAccountRestore = Task.CompletedTask;
    private Task startupHomeAssistantRestore = Task.CompletedTask;
    private long jumpListGeneration = long.MinValue;
    // Roots the UISettings that owns the AnimationsEnabledChanged subscription; without a managed
    // reference the event source can be collected and reduced-motion changes stop propagating.
    private Windows.UI.ViewManagement.UISettings? animationSettings;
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
        new("now_controls", NowQuickControls.Serialize(NowQuickControls.All),
            value => NowQuickControls.Serialize(NowQuickControls.ParseStored(value)), transferable: false);

    internal static readonly PreferenceDescriptor<string> TrayControlsKey =
        new(Identifier("tray_controls", "tray controls preference"),
            TrayQuickControls.Serialize(TrayQuickControls.Defaults),
            value => TrayQuickControls.Serialize(TrayQuickControls.ParseStored(value)), transferable: false);

    private static string Identifier(string key, string fallback) => key;

    private void ShowNowMessage(string key, string fallback) =>
        UpdatePresentation(previous => previous with
        {
            Now = previous.Now with { IsLoading = false, ErrorText = Localized(key, fallback) }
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

    /// <summary>Raised when the privacy-redaction preference changes.</summary>
    public event Action<bool>? PrivacyRedactionChanged;

    public App()
    {
        InitializeComponent();
        try
        {
            var log = UnhandledExceptionHooks.Install(this, Path.Combine(DataDirectory, "Logs"));
            fileLog = log;
            StartupLog.Sink = line => log.Warning("app", line);
        }
        catch (Exception exception)
        {
            // Without a log folder the app still runs; failures go to stderr only.
            StartupLog.Write("file-log", exception);
        }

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
            CreateWindow();
            await ObserveStartupRestoreAsync(startupAccountRestore, "account-restore");
            await ObserveStartupRestoreAsync(
                startupHomeAssistantRestore,
                Identifier("home-charger-restore", "home charger restore"));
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

    private static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hisingen");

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
    /// Applies the stored interface language to the WinUI resource qualifier and the managed
    /// cultures before any string or date is formatted. An absent or "system" choice is a no-op,
    /// and a failed platform call leaves the system language in charge.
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

        if (string.IsNullOrWhiteSpace(choice) || choice == "system")
        {
            return;
        }

        TryRun("interface-language", () =>
        {
            var locale = LocaleCatalog.Resolve(choice);
            Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = locale.WindowsQualifier;
            var culture = new CultureInfo(locale.WindowsQualifier);
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        });
    }

    private void InitializeSubsystems()
    {
        TryRun(Identifier("protocol-registration", "protocol registration"), () =>
        {
            protocolRegistration = new OAuthProtocolRegistration();
            if (protocolRegistration.Register() == OAuthProtocolRegistrationStatus.Unavailable)
            {
                StartupLog.Write("protocol-registration",
                    new InvalidOperationException("Packaged protocol identity is unavailable."));
            }
        });

        TryRun("storage", () =>
        {
            Directory.CreateDirectory(DataDirectory);
            preferences = new PreferencesStore(Path.Combine(DataDirectory, "preferences.sqlite3"));
            // A store the guard refuses stays null, so the dependent wiring below fails closed.
            var historyPath = Path.Combine(DataDirectory, "history.sqlite3");
            if (CanOpenStore(historyPath, VehicleHistoryStoreSchemaVersion, "history-guard"))
            {
                history = new VehicleHistoryStore(historyPath);
            }

            var tripsPath = Path.Combine(DataDirectory, "trips.sqlite3");
            if (CanOpenStore(tripsPath, TripHistoryStoreSchemaVersion, "trips-guard"))
            {
                trips = new TripHistoryStore(tripsPath);
            }

            receipts = new CommandReceiptStore(Path.Combine(DataDirectory, "receipts.sqlite3"));
            retention = new HistoryRetentionPolicy(
                preferences.Get(PreferenceKeys.HistorySampleRetentionDays));
        });

        // The stored interface language is applied before the first ResourceLoader is built, so
        // every view resolves the same qualifier from the first frame. "system" leaves the OS alone.
        ApplyInterfaceLanguage();

        TryRun("resources", () => shellResources = new ResourceLoader());

        // A missing shell string is a packaging defect, not a launch blocker: report the gap and
        // let the callers' English fallbacks render. Never log the strings themselves.
        TryRun("resource-coverage", () =>
        {
            if (shellResources is null)
            {
                return;
            }

            var report = LocaleCatalog.CheckResourceCoverage(
                key => MainWindow.LookUp(shellResources, key) is not null);
            if (!report.IsComplete)
            {
                StartupLog.Write("resource-coverage", new InvalidOperationException(
                    $"{report.MissingCount} of {report.CheckedCount} shell resource keys are missing."));
            }
        });

        shellHistoryReader = new ShellHistoryReader(history, trips, () =>
            Localized("LogReadFailed", "History could not be read. Nothing was changed."));

        TryRun("launch-at-login", () =>
        {
            if (!OAuthProtocolRegistration.HasPackagedIdentity()
                && preferences is { } store && Environment.ProcessPath is { } executable)
            {
                var controller = new LaunchAtLoginController(new RunKeyStartupRegistry(), store, executable);
                controller.Reconcile();
                launchAtLogin = controller;
            }
        });

        TryRun("auth", () =>
        {
            Directory.CreateDirectory(Path.Combine(DataDirectory, "Credentials"));
            credentials = new DpapiCredentialStore(Path.Combine(DataDirectory, "Credentials"));
            oauthAuthority = new OAuthCallbackAuthority(() => DateTimeOffset.UtcNow);
            // No provider token exchange is wired to the UI yet. Fail closed: never store a raw
            // authorization code as if it were a token (the coordinator's default stand-in).
            TokenLifecycle.Grant FailClosedExchange(string code, string verifier, CredentialGrant grant) =>
                throw new InvalidOperationException(
                    "A provider token exchange is not wired; no authorization code is persisted.");
            signIn = new SignInCoordinator(
                oauthAuthority, credentials, () => DateTimeOffset.UtcNow, trips, preferences,
                FailClosedExchange);

            // Interactive Polestar sign-in uses the provider's own public-client PKCE exchange,
            // which needs no client secret. The transport reads endpoints/settings from the
            // environment at construction; no credential value is logged or persisted here.
            try
            {
                var transport = new PolestarHttpTransport();
                var readLifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.FromMinutes(1)));
                polestarCommandClient = new PolestarCommandClient(PolestarCommandClient.CreateHttpClient());
                var provider = new PolestarProvider(
                    transport, credentials, readLifecycle, () => DateTimeOffset.UtcNow,
                    callbacks: oauthAuthority, nowTransport: polestarCommandClient,
                    carDataDiagnostics: message => StartupLog.Write("polestar-car-data",
                        new InvalidOperationException(message)));
                interactiveSignIn = new InteractiveSignInHost(provider);
                polestarProvider = provider;
            }
            catch (Exception exception)
            {
                // A missing runtime setting leaves interactive sign-in unavailable, not the app.
                StartupLog.Write("interactive-signin", exception);
            }
        });

        TryRun("volvo", () =>
        {
            if (credentials is null || oauthAuthority is null || !VolvoHttpTransport.IsConfigured)
            {
                return;
            }

            var transport = new VolvoHttpTransport();
            var tokens = new TokenLifecycle(new TokenLifecycle.Policy(
                lifetime => lifetime > 0 ? Math.Min(300, lifetime / 2) : 300, TimeSpan.FromSeconds(10)));
            volvoProvider = new VolvoProvider(
                transport, credentials, tokens, () => DateTimeOffset.UtcNow,
                options: transport.CreateProviderOptions(), authority: oauthAuthority);
            volvoSignIn = new VolvoSignInHost(volvoProvider);
        });

        TryRun("refresh", () =>
        {
            refresh = new VehicleRefreshCoordinator();
            // A provider that could not be built stays null: its adapter lists no cars and
            // reports every reading missing.
            var volvo = new VolvoProviderAdapter(volvoProvider, EnabledFeaturesOf);
            var polestar = new PolestarProviderAdapter(
                polestarProvider, exception => StartupLog.Write("polestar-read", exception), EnabledFeaturesOf);
            providers = new ProviderRegistry(refresh, new IProviderAdapter[] { volvo, polestar }, scope =>
                preferences is { } store && VehiclePreferenceStore.IsDetached(store, scope.Vin));
            if (history is null || trips is null || preferences is null || retention is null || receipts is null)
            {
                return;
            }

            if (credentials is not null)
            {
                accounts = new AccountSessions(providers, credentials, preferences);
            }

            carImageCache = new VehicleImageCache(Path.Combine(DataDirectory, "Images"));
            carImages = new PolestarImageClient(
                TypedHttpClientFactory.Default.AsFactory(), BuiltinImageKey());
            recorder = new TelemetryRecorder(trips, history, preferences);
            session = new VehicleSessionHost(
                providers, recorder, history, trips, preferences, retention, receipts,
                () => DateTimeOffset.UtcNow, credentials, null);

            lifecycle = new AppLifecycleCoordinator(
                new VehicleRefreshLifecycleAdapter(refresh),
                new VehicleHistoryEraseResumer(history));
            lifecycle.Startup();
            TryRun("retention", () => session.ApplyRetention());
        });

        TryRun("commands", () =>
        {
            Directory.CreateDirectory(DataDirectory);
            var store = credentials ?? new DpapiCredentialStore(Path.Combine(DataDirectory, "Credentials"));
            credentials = store;
            commands = new CommandAuthority(receiptStore: receipts);
            // Fail closed: a missing or unreadable consent preference leaves remote commands denied.
            SyncRemoteCommandConsent();
            commandRouter = new CommandRouter(commands, store);
            commandSink = new ProviderCommandSink(volvo: volvoProvider?.CreateCommandSink(), polestar: PolestarCommands());
            // The verifier is bound to the main window after it exists (below). Until then the
            // command path stays fail-closed; no command is sent from a window without an HWND.
            ownerVerifier = new WindowsHelloOwnerVerifier(IntPtr.Zero, RequireOwnerForEveryCommand);
        });

        TryRun("energy", () =>
        {
            if (credentials is null)
            {
                return;
            }

            // No charger address or token is configured yet: the client is constructed with a
            // fail-closed transport that opens no socket and returns no charger reading. Setup can
            // rebind it to HomeAssistantHttpTransport when the reader supplies an address.
            homeAssistant = new HomeAssistantClient(
                credentials, new UnconfiguredHomeAssistantTransport());
            // The session host owns real setup and discovery. It stays unconfigured until a reader
            // supplies an address and token; no socket opens and no charger is invented before then.
            homeAssistantSession = new HomeAssistantSessionHost(credentials);
        });

        TryRun("automation", () =>
        {
            // Rules are global and durable. Without a persisted rule store the engine has nothing
            // to evaluate, so no unattended command can fire.
            automationRules = new AutomationRuleStore(Path.Combine(DataDirectory, "automation.sqlite3"));
            // Durable occurrence ledger: a rule that fired before a restart must not fire again today.
            automationOccurrences = new SqliteAutomationOccurrenceLedger(
                Path.Combine(DataDirectory, "automation-occurrences.sqlite3"));
            // The host is bound by BindAutomation on the first refresh, once the window has an
            // owner handle and a car is selected. Building it here would pin it to the startup car.
        });

        TryRun("notifications", () =>
        {
            notifications = new NativeNotificationPublisher(() => preferences is { } store
                ? NotificationPreferences.Snapshot(store).UseHomeTimeZone(
                    AppHomeTimeZone())
                : new NotificationPolicy().UseHomeTimeZone(AppHomeTimeZone()));
            notifications.ActivationRequested += OnNotificationActivated;
            notificationRegistrationUnavailable = !notifications.Register();
        });
    }

    /// <summary>
    /// Returns false when this launch belongs to the running instance. Runs before any store is
    /// opened. The launch arguments travel with the redirect, so the running instance can run a CLI
    /// command; a CLI launch waits for that instance's reply and returns its exit code.
    /// </summary>
    private async Task<bool> RegisterSingleInstanceAsync(bool cliRequested)
    {
        dispatcher = DispatcherQueue.GetForCurrentThread();
        var current = AppInstance.GetCurrent();
        currentInstance = current;
        current.Activated += OnAppActivated;
        try
        {
            var instance = AppInstance.FindOrRegisterForKey(InstanceKey);
            if (instance.IsCurrent)
            {
                return true;
            }

            // This launch is a second instance. It must not open stores, so it either hands off or exits.
            var listener = cliRequested ? CliReplyListener.TryCreate() : null;
            if (cliRequested && listener is null)
            {
                Console.Error.WriteLine(Localized(
                    "CliReplyChannelUnavailable",
                    "The running app could not be given a private reply channel. Nothing was sent."));
                ProcessExitCode = (int)CliEntryPoint.ExitCode.NotSent;
                return EndSecondLaunch(current);
            }

            if (listener is not null)
            {
                var command = Environment.GetCommandLineArgs().Skip(1).ToArray();
                using var handoffTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (!await CliCommandSender.SendAsync(
                    listener.PipeName, command, TimeSpan.FromSeconds(5), handoffTimeout.Token))
                {
                    listener.Dispose();
                    ProcessExitCode = (int)CliEntryPoint.ExitCode.NotSent;
                    await Console.Error.WriteLineAsync(
                        Localized("CliHandoffUnavailable",
                            "The running Hisingen app did not accept the command. Nothing was sent."));
                    return EndSecondLaunch(current);
                }

                ProcessExitCode = await AwaitForwardedReplyAsync(listener);
                listener.Dispose();
                return EndSecondLaunch(current);
            }

            try
            {
                await instance.RedirectActivationToAsync(current.GetActivatedEventArgs());
            }
            catch (Exception exception)
            {
                // The running instance may not have received this launch; do not open stores here.
                StartupLog.Write("activation-redirect", exception);
                listener?.Dispose();
                ProcessExitCode = cliRequested ? (int)CliEntryPoint.ExitCode.NotSent : 0;
                return EndSecondLaunch(current);
            }

            return EndSecondLaunch(current);
        }
        catch (Exception exception)
        {
            StartupLog.Write("activation", exception);
            startupReady.TrySetResult(false);
            current.Activated -= OnAppActivated;
            currentInstance = null;
            ProcessExitCode = (int)CliEntryPoint.ExitCode.Failure;
            if (cliRequested)
            {
                await Console.Error.WriteLineAsync(
                    Localized("CliLaunchRegistrationFailed",
                        "The app could not register this launch. The outcome of the command is unknown."));
                ProcessExitCode = (int)CliEntryPoint.ExitCode.UnknownOutcome;
                Exit();
            }
            else
            {
                ShowRecoveryWindow();
            }

            return false;
        }
    }

    /// <summary>Detaches this launch from the instance it handed off to and ends it. Always false.</summary>
    private bool EndSecondLaunch(AppInstance current)
    {
        current.Activated -= OnAppActivated;
        currentInstance = null;
        Exit();
        return false;
    }

    /// <summary>Prints the running instance's reply on this launch's console and returns its exit code.</summary>
    private static async Task<int> AwaitForwardedReplyAsync(CliReplyListener listener)
    {
        try
        {
            var reply = await listener.ReceiveAsync(CliReplyTimeout);
            if (reply is null)
            {
                await Console.Error.WriteLineAsync(
                    AppStrings.Get("CliUnreadableReply",
                        "The running app sent an unreadable reply. Check the app before trying the command again."));
                return (int)CliEntryPoint.ExitCode.UnknownOutcome;
            }

            await Console.Out.WriteAsync(reply.Stdout);
            await Console.Error.WriteAsync(reply.Stderr);
            return reply.ExitCode;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync(
                "No reply came from the running app; the command may still have been sent.");
            return (int)CliEntryPoint.ExitCode.UnknownOutcome;
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli-reply", exception);
            return (int)CliEntryPoint.ExitCode.UnknownOutcome;
        }
    }

    private void OnAppActivated(object? sender, AppActivationArguments activation)
    {
        if (activation.Kind == ExtendedActivationKind.Protocol)
        {
            if (TryProtocolUri(activation, out var callback))
            {
                Enqueue(() => _ = HandleProtocolActivationAsync(callback));
            }
            else
            {
                Enqueue(ShowProtocolActivationFailure);
            }

            return;
        }

        if (activation.Kind != ExtendedActivationKind.Launch)
        {
            return;
        }

        // A forwarded CLI launch carries its arguments in the launch data; it never shows the window.
        if (activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
        {
            var raw = CliArgumentLine.Split(launch.Arguments);
            // Jump-list tasks arrive as navigation tokens, never as vehicle commands.
            var jumpToken = raw.FirstOrDefault(token => JumpListTokens.TryParseToken(token, out _));
            if (jumpToken is not null)
            {
                Enqueue(() => _ = HandleJumpActivationAsync(jumpToken));
                return;
            }
        }

        Enqueue(ShowExpanded);
    }

    private async Task HandleJumpActivationAsync(string token)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                ShowExpanded();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            ShowExpanded();
            return;
        }

        TryHandleJumpActivation(token);
    }

    /// <summary>Runs a forwarded command in this running instance and sends its reply to the waiting launch.</summary>
    private async Task HandleForwardedCliAsync(
        string[] forwarded, string replyPipe, CancellationToken hostCancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(hostCancellation);
        timeout.CancelAfter(CliDispatchTimeout);
        if (!await cliDispatchGate.WaitAsync(0, timeout.Token))
        {
            _ = await CliReplySender.SendAsync(
                replyPipe,
                new CliReply(
                    (int)CliEntryPoint.ExitCode.NotSent,
                    string.Empty,
                    Localized("CliDispatchPending",
                        "Another command is still pending. Check its status before trying again.")),
                timeout.Token);
            return;
        }

        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                throw new InvalidOperationException(nameof(startupReady));
            }

            var output = new StringWriter();
            var error = new StringWriter();
            var code = await RunCliInvocationAsync(forwarded, output, error, timeout.Token);
            if (!await CliReplySender.SendAsync(
                replyPipe, new CliReply(code, output.ToString(), error.ToString()), timeout.Token))
            {
                StartupLog.Write("cli-reply", new IOException("The waiting launch closed its reply."));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli-forward", exception);
            using var replyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            _ = await CliReplySender.SendAsync(
                replyPipe,
                new CliReply(
                    (int)CliEntryPoint.ExitCode.UnknownOutcome,
                    string.Empty,
                    Localized("CliHandoffInterrupted",
                        "The app could not confirm the command outcome. Check it before trying again.")),
                replyTimeout.Token);
        }
        finally
        {
            cliDispatchGate.Release();
        }
    }

    private async Task StartCliCommandHostAsync()
    {
        try
        {
            cliCommandHost = CliCommandHost.Start(HandleForwardedCliAsync);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            cliCommandHostUnavailable = !await cliCommandHost.Ready.WaitAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli-host-start", exception);
            cliCommandHostUnavailable = true;
        }
    }

    private void OnNotificationActivated(ActivationRequest request) =>
        Enqueue(() => _ = RouteNotificationActivationAsync(request));

    private async Task RouteNotificationActivationAsync(ActivationRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        bool ready;
        try
        {
            ready = await startupReady.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            ready = false;
        }

        if (!ready)
        {
            ShowRecoveryWindow();
            return;
        }

        ShowExpanded();
        if (request.Confirmed
            && ViewNavigation.TryParseDeepLink(request.DeepLink, out var surface, out _))
        {
            window?.OpenSurface(surface);
            return;
        }

        window?.OpenSurface(ViewSurface.Now);
        window?.ShowFailureNotice(
            Identifier("notification-activation", "notification activation"), Localized(
            "NotificationActivationFallback",
            "This notification could not be opened at its destination. Hisingen opened Now instead."));
    }

    private static bool TryProtocolUri(AppActivationArguments activation, out Uri callback)
    {
        callback = null!;
        return activation.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol
            && protocol.Uri is { } candidate
            && PackagedProtocolActivation.TryParseCallback(new Uri(candidate.AbsoluteUri, UriKind.Absolute),
                out var parsed)
            && parsed is not null
            && (callback = parsed) is not null;
    }

    private async Task HandleProtocolActivationAsync(Uri callback)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        bool ready;
        try
        {
            ready = await startupReady.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            ready = false;
        }

        if (!ready)
        {
            ShowProtocolActivationFailure();
            return;
        }

        if (!OAuthProtocolRegistration.HasPackagedIdentity()
            || protocolRegistration?.IsRegistered != true
            || !PackagedProtocolActivation.TryParseCallback(callback, out var accepted)
            || accepted is null)
        {
            ShowProtocolActivationFailure();
            return;
        }

        try
        {
            ShowExpanded();
            if (window is not null && await window.HandleProtocolActivationAsync(accepted))
            {
                return;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write(
                Identifier("protocol-activation", "protocol activation"), exception);
        }

        ShowProtocolActivationFailure();
    }

    private void ShowProtocolActivationFailure()
    {
        ShowExpanded();
        window?.ShowFailureNotice(
            Identifier("protocol-activation", "protocol activation"), Localized(
            "ProtocolActivationUnavailable",
            "That sign-in link could not be used because no matching sign-in is waiting. Open sign-in in Hisingen and try again."));
    }

    private Task<SettingsActionResult> HandleSettingsAccount(AccountActionArgs args)
    {
        if (accounts is null || providers is null || session is null)
        {
            return Task.FromResult(SettingsActionResult.Fail("Account services are unavailable."));
        }

        try
        {
            if (args.Action == SettingsAccountAction.SignOut && args.Scope == SettingsSignOutScope.Account)
            {
                var vehicles = providers.Fleet.For(args.Provider, args.AccountId);
                foreach (var vehicle in vehicles)
                {
                    commands?.SetCapabilities(vehicle.Scope, Array.Empty<string>());
                }

                accounts.SignOut(args.Provider, args.AccountId);
                SyncRemoteCommandConsent();
                automation = null;
                automationScope = null;
                polestarCommandCapabilities = null;
                accountPresent = accounts.Accounts.Count > 0;
                window?.UpdateSettingsAccounts(accounts.Accounts, providers.Fleet.Vehicles);
                OnRefreshRequested();
                if (args.EraseLocalHistory && TryGetPreference(SettingsPreferences.EraseOnSignOut, false))
                {
                    return EraseHistoryAfterSignOutAsync(args, vehicles.Select(vehicle => vehicle.Scope).ToArray());
                }
                return Task.FromResult(SettingsActionResult.Ok("Signed out."));
            }

            if (args.Action == SettingsAccountAction.SetActive)
            {
                var car = providers.Fleet.For(args.Provider, args.AccountId)
                    .FirstOrDefault(vehicle => providers.Fleet.IsVisible(vehicle.Scope));
                if (car.Scope is null)
                {
                    return Task.FromResult(SettingsActionResult.Fail("This account has no available vehicle."));
                }

                session.Select(car.Scope.Provider, car.Scope.AccountId, car.Scope.Vin);
                SyncRemoteCommandConsent();
                OnRefreshRequested();
                return Task.FromResult(SettingsActionResult.Ok("Account selected."));
            }

            return Task.FromResult(SettingsActionResult.Fail("This account action is not available yet."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("settings-account", exception);
            return Task.FromResult(SettingsActionResult.Fail("The account action could not be completed."));
        }
    }

    private void CreateWindow()
    {
        try
        {
            var created = new MainWindow(
                preferences, signIn, session, interactiveSignIn: interactiveSignIn,
                launchAtLogin: launchAtLogin, diagnostics: fileLog, volvoSignIn: volvoSignIn,
                remoteSignIn: polestarProvider is { } provider ? new InteractiveSignInHost(provider) : null);
            window = created;
            var updater = WindowsPackageUpdater.FromInstalledPackage();
            created.AttachSettingsServices(new MainWindow.SettingsHostServices(
                accounts?.Accounts ?? Array.Empty<ConnectedAccount>(), providers?.Fleet.Vehicles ?? Array.Empty<FleetVehicle>(), automationRules,
                Array.Empty<string>(), Array.Empty<string>(),
                OnAccountAction: HandleSettingsAccount,
                OnHomeAssistant: HandleHomeAssistant, OnHomeAssistantPair: HandleHomeAssistantPair,
                OnProvider: HandleEnergyProvider,
                OnGridKey: HandleGridKey, OnAutomationRun: HandleAutomationRun,
                OnDataWipe: HandleSettingsDataWipe, OnHistoryExport: HandleSettingsHistoryExport,
                OnNotificationTest: HandleSettingsNotificationTest,
                OnUpdateCheck: updater is null ? null : _ => created.CheckForPackageUpdateAsync(updater),
                UpdateCheckAvailable: updater is not null,
                HomeAssistant: homeAssistantSession,
                DiagnosticsSnapshot: BuildDiagnosticsSnapshot(),
                ApplyHotkeys: ApplyConfiguredHotkeys));
            // Give Log its real trip/history store. A store the guard refused stays null, so Log
            // keeps its explicit unavailable state instead of inventing persisted rows.
            if (history is { } historyStore)
            {
                created.AttachHistoryStore(historyStore);
            }

            created.SettingsChanged += () => Enqueue(PresentSettingsChange);
            created.FloatingAutoShowChanged += () => Enqueue(() =>
                panelController?.SetFloatingAutoShow(
                    TryGetPreference(PreferenceKeys.FloatingChargingPanel, true)));
            // Bind the owner verifier to the real window so Hello prompts have an owner. A failure
            // clears the verifier below, leaving every command entry point inert.
            try
            {
                var hwnd = WindowNative.GetWindowHandle(created);
                ownerVerifier = new WindowsHelloOwnerVerifier(hwnd, RequireOwnerForEveryCommand);
            }
            catch (Exception exception)
            {
                StartupLog.Write("hello-owner", exception);
                // Without a real window handle no Hello prompt has an owner: clear the verifier so
                // the guard below leaves every command entry point inert instead of dispatching.
                ownerVerifier = null;
            }
            // Inject the command path with the verifier bound to this window's HWND. If any authority
            // is missing, the quick controls stay inert instead of dispatching unowned work.
            if (commandRouter is { } router && commandSink is { } sink && ownerVerifier is { } verifier)
            {
                created.AttachCommandPath(router, verifier, sink);
            }
            created.Closed += OnWindowClosed;
            taskbarProgress = new TaskbarProgressService();
            created.TaskbarProgress = taskbarProgress;
            TryRun("taskbar-progress", () =>
                taskbarProgress.Attach(WindowNative.GetWindowHandle(created)));
            // Follow power, display and session events independently of window focus.
            powerWatcher = SystemPowerWatcher.TryCreate(OnSystemSuspend, OnSystemResume, SetDisplaySleeping);
            TryRun("keep-awake", () =>
            {
                keepAwake = new KeepAwakeController(
                    () => DateTimeOffset.UtcNow,
                    flags => ExecutionStateRequest.SetState(flags));
                keepAwakeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                keepAwakeTimer.Tick += (_, _) => TryRun("keep-awake-tick", UpdateKeepAwake);
                keepAwakeTimer.Start();
            });

            // Two distinct Window instances: the expanded app and its transient tray panel.
            var panelWindow = new CompactPanelWindow();
            compactPanel = panelWindow;
            var state = new ShellViewModel();
            shell = state;
            panelController = new CompactPanelController(
                state,
                () => TrayIcon.GetWindowDpi(WindowNative.GetWindowHandle(panelWindow)),
                () => DesktopWorkArea(
                    DisplayArea.GetFromWindowId(panelWindow.AppWindow.Id, DisplayAreaFallback.Nearest)),
                panelWindow,
                ShowExpandedSurface,
                HideExpandedSurface);
            // The floating charge readout is always-on-top and remembers its own frame. The host
            // owns only its creation, auto-show preference and the live charging feed.
            var floating = new FloatingChargingPanel();
            floatingPanel = floating;
            panelController.AttachFloatingPanel(floating, preferences);
            try
            {
                var floatingArea = DesktopWorkArea(DisplayArea.GetFromWindowId(
                    floating.AppWindow.Id, DisplayAreaFallback.Nearest));
                var scale = TrayIcon.GetWindowDpi(WindowNative.GetWindowHandle(floating)) / 96d;
                if (!double.IsFinite(scale) || scale <= 0)
                {
                    scale = 1;
                }

                var width = (int)Math.Round(320 * scale);
                var height = (int)Math.Round(180 * scale);
                var margin = (int)Math.Round(16 * scale);
                var defaultFrame = new RectInt32(
                    floatingArea.X + floatingArea.Width - width - margin,
                    floatingArea.Y + floatingArea.Height - height - margin,
                    width, height);
                panelController.SetFloatingAutoShow(
                    preferences?.Get(PreferenceKeys.FloatingChargingPanel) ?? true, defaultFrame);
            }
            catch (Exception exception)
            {
                StartupLog.Write("floating-panel-frame", exception);
            }

            panelController.FloatingPanelCloseRequested += () => Enqueue(() =>
            {
                try
                {
                    preferences?.Set(PreferenceKeys.FloatingChargingPanel, false);
                }
                catch (Exception exception)
                {
                    StartupLog.Write("floating-panel-preference", exception);
                }

                panelController.SetFloatingAutoShow(false);
            });
            panelController.RefreshRequested += () => Enqueue(OnRefreshRequested);
            panelController.QuickControlRequested += request =>
                Enqueue(() => window?.RequestQuickControl(request));
            panelController.CarSelected += id => Enqueue(() => SwitchCar(id));

            created.ReducedMotion = ReadReducedMotion();
            UpdateReducedMotion();
            TrackAnimationSetting();

            WireTray(created, updater);
            created.ExplorerRestarted += () => Enqueue(() =>
            {
                panelController?.OnExplorerRestart();
                if (created.Tray?.IsRegistered != true)
                {
                    ShowExpanded();
                }
            });
            created.RefreshRequested += () => Enqueue(OnRefreshRequested);
            // Log's own Refresh button reloads the stores; the tray refresh still means a vehicle read.
            created.HistoryRefreshRequested += () => _ = Task.Run(RefreshHistoryAndPresent);
            created.RemoteCommandsAuthorized += () => Enqueue(() =>
            {
                polestarCommandCapabilities = null;
                volvoCommandCapabilities = null;
                PresentSettingsChange();
                OnRefreshRequested();
            });
            created.NowCarSelected += id => Enqueue(() => SwitchCar(id));
            created.CommandCompleted += FileNowCommand;
            created.SettlementOf = SettlementOf;
            created.DismissCommandReceipt += DismissNowCommand;
            created.AccountSignedIn += (provider, account, polestarVin) =>
            {
                accountPresent = true;
                _ = ConnectAccountAsync(provider, account, polestarVin);
            };

            // MainWindow sizes itself from its own monitor before it is first shown.
            created.Start();
            PresentUnavailable();
            if (created.Tray?.IsRegistered != true)
            {
                // No tray: keep the original first-run behaviour and open the app window.
                panelController.OpenExpanded();
            }

            RegisterPanelHotkey(created);
            StartRefreshSchedule();
            startupAccountRestore = RestoreAccountsAsync();
            startupHomeAssistantRestore = RestoreHomeAssistantAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("window", exception);
            try
            {
                if (window is { } created)
                {
                    created.ShowExpanded();
                }
                else
                {
                    // Construction failed before the field was assigned: never leave no window.
                    ShowRecoveryWindow();
                }
            }
            catch (Exception inner)
            {
                StartupLog.Write("window-fallback", inner);
                ShowRecoveryWindow();
            }
        }
    }

    /// <summary>
    /// Runs one command-line invocation when the process was launched with a `cli` or `send`
    /// argument and a car is selected. Without either, the GUI path continues unchanged. Every
    /// credential and receipt decision stays in the dispatcher and authority; only a fixed verdict
    /// sentence reaches the console.
    /// </summary>
    private async Task<int> RunCliInvocationAsync(
        string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (commands is null || ownerVerifier is null || commandSink is null
            || session?.SelectedScope() is not { } scope)
        {
            await error.WriteLineAsync("No vehicle is selected.");
            return (int)CliEntryPoint.ExitCode.NotSent;
        }

        try
        {
            var transport = new ProviderCommandTransport(scope, commandSink, CredentialGrant.Write);
            var dispatcher = new CliDispatcher(
                commands, ownerVerifier, transport, scope,
                commandCompleted: (request, result) => FileNowCommand(request.Scope, result, request));
            return await CliEntryPoint.RunAsync(args, dispatcher, output, error, cancellationToken);
        }
        catch (Exception exception)
        {
            StartupLog.Write("cli", exception);
            await error.WriteLineAsync("The command could not be completed.");
            return (int)CliEntryPoint.ExitCode.Failure;
        }
    }

    private static bool ReadReducedMotion()
    {
        try
        {
            return !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        }
        catch (Exception exception)
        {
            StartupLog.Write("reduced-motion", exception);
            return false;
        }
    }

    /// <summary>Pushes the current Reduce Motion state to the shell, the panel and the window.</summary>
    private void UpdateReducedMotion()
    {
        var reduced = ReadReducedMotion();
        if (shell is { } state)
        {
            state.ReducedMotion = reduced;
        }

        panelController?.SetReducedMotion(reduced);
        if (window is { } main)
        {
            main.ReducedMotion = reduced;
            main.Tray?.SetReducedMotion(reduced);
        }
    }

    /// <summary>
    /// Follows the system animation setting while the app runs. The change event is not present on
    /// every supported build, so activation re-reads the setting as well.
    /// </summary>
    private void TrackAnimationSetting()
    {
        try
        {
            var settings = new Windows.UI.ViewManagement.UISettings();
            settings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            animationSettings = settings;
        }
        catch (Exception exception)
        {
            StartupLog.Write("reduced-motion-events", exception);
        }

        if (window is { } main)
        {
            main.WindowActivated += () => UpdateReducedMotion();
        }
    }

    private void OnAnimationsEnabledChanged(object sender, object args) => Enqueue(UpdateReducedMotion);

    private void WireTray(MainWindow main, WindowsPackageUpdater? updater)
    {
        var tray = main.Tray;
        if (tray is null)
        {
            return;
        }

        tray.SetChargingAnimation(true);
        compactPanel?.SetTrayActions(() => main.BuildTrayAccessibilityActions(this, OnRefreshRequested));

        // Select and KeySelect drive the controller, never the expanded window.
        tray.TogglePanel += anchor => Enqueue(() => panelController?.Toggle(
            new ShellPoint(anchor.Point.X, anchor.Point.Y),
            new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height)));
        tray.OpenCompactPanel += anchor => Enqueue(() => panelController?.OpenCompact(
            new ShellPoint(anchor.Point.X, anchor.Point.Y),
            new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height)));
        tray.OpenMainWindow += () => Enqueue(ShowExpanded);
        tray.RefreshRequested += () => Enqueue(OnRefreshRequested);
        tray.SettingsRequested += () => Enqueue(() =>
        {
            ShowExpanded();
            main.OpenSettings();
        });
        tray.SwitchCarRequested += id => Enqueue(() => SwitchCar(id));
        tray.Quit += Quit;

        if (updater is not null)
        {
            tray.UpdateCheckRequested += () => Enqueue(async () =>
            {
                ShowExpanded();
                var result = await main.CheckForPackageUpdateAsync(updater);
                main.ShowUpdateStatus(result.Message);
            });
        }
    }

    private static string CarId(FleetVehicle vehicle) =>
        string.Join('', vehicle.Provider, vehicle.AccountId, vehicle.Vin);

    /// <summary>
    /// Handles a jump-list navigation token. A car is addressed by its index in the current fleet,
    /// never by provider, account or VIN, so shell storage cannot leak vehicle identity.
    /// </summary>
    private bool TryHandleJumpActivation(string? token)
    {
        if (!JumpListTokens.TryParseToken(token, out var jump))
        {
            return false;
        }

        Enqueue(() =>
        {
            switch (jump.Action)
            {
                case JumpListTokens.JumpAction.Refresh:
                    OnRefreshRequested();
                    break;
                case JumpListTokens.JumpAction.Plan:
                    ShowExpanded();
                    window?.OpenSurface(ViewSurface.Plan);
                    break;
                case JumpListTokens.JumpAction.SwitchCar:
                    var vehicles = providers?.Fleet.VisibleVehicles;
                    if (vehicles is { } cars && jump.CarIndex is >= 0 && jump.CarIndex < cars.Count)
                    {
                        ShowExpanded();
                        SwitchCar(CarId(cars[jump.CarIndex]));
                    }

                    break;
            }
        });

        return true;
    }

    private void RefreshJumpList()
    {
        var vehicles = providers?.Fleet.VisibleVehicles ?? [];
        var tasks = new List<JumpListService.JumpListTask>
        {
            new(Localized("Settings.Hotkeys.Action.Refresh", "Refresh"), JumpListTokens.RefreshToken),
            new(Localized("Settings.Hotkeys.Action.Plan", "Plan"), JumpListTokens.PlanToken)
        };
        for (var index = 0; index < vehicles.Count && index < 10; index++)
        {
            var vehicle = vehicles[index];
            tasks.Add(new JumpListService.JumpListTask(
                VehicleDisplayName(vehicle, forJumpList: true), JumpListTokens.CarToken(index)));
        }

        JumpListService.Refresh(tasks);
    }

    /// <summary>Read-only host state for the Diagnostics destination; no vehicle data crosses over.</summary>
    private DiagnosticsSnapshot BuildDiagnosticsSnapshot()
    {
        if (providers is null || accounts is null)
        {
            return DiagnosticsSnapshot.Unavailable(DiagnosticsAvailability.NoServices);
        }

        var connected = accounts.Accounts;
        var statuses = providers.Providers.Select(provider =>
            new DiagnosticsProviderStatus(
                provider,
                connected.Any(account => string.Equals(account.Provider, provider, StringComparison.OrdinalIgnoreCase)),
                connected.Any(account => string.Equals(account.Provider, provider, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        var retryAt = lastSnapshot?.Result.Reading?.RetryAt;
        var remaining = retryAt - DateTimeOffset.UtcNow;
        return new DiagnosticsSnapshot(
            statuses,
            lastSnapshot?.Result.Reading?.Snapshot?.FetchedAt,
            remaining is { TotalSeconds: > 0 } delay
                ? (int)Math.Min(int.MaxValue, Math.Ceiling(delay.TotalSeconds)) : null);
    }

    /// <summary>
    /// Switches car through the session host, the one selection path the app has, then refreshes
    /// so every surface shows the chosen car. An id that no longer names a car does nothing.
    /// </summary>
    private void SwitchCar(string id)
    {
        try
        {
            if (session is not { } active || providers is not { } registry)
            {
                return;
            }

            var target = registry.Fleet.VisibleVehicles.FirstOrDefault(vehicle => CarId(vehicle) == id);
            if (target.Scope is null || registry.Fleet.Selected is { } current && CarId(current) == id)
            {
                return;
            }

            if (active.Select(target.Provider, target.AccountId, target.Vin))
            {
                SyncRemoteCommandConsent();
                OnRefreshRequested();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-switch-car", exception);
        }
    }

    /// <summary>
    /// The reader's clock cycle for tray times: 24-hour unless Settings → General Time Format
    /// chose 12-hour.
    /// </summary>
    private ClockCycle ReaderClock() =>
        preferences?.Get(PreferenceKeys.TimeFormat) == "12h" ? ClockCycle.TwelveHour : ClockCycle.TwentyFourHour;

    /// <summary>Reads a boolean preference, failing closed and logging a transient store error.</summary>
    private bool PreferenceFlag(PreferenceDescriptor<bool> descriptor)
    {
        try
        {
            return preferences?.Get(descriptor) ?? false;
        }
        catch (Exception exception)
        {
            StartupLog.Write("preference-read-" + descriptor.Key, exception);
            return false;
        }
    }

    /// <summary>The reader's low-battery threshold; an absent or unreadable store uses the default.</summary>
    private int LowBatteryLimit()
    {
        try
        {
            return preferences?.Get(SettingsPreferences.LowBatteryThreshold)
                ?? SettingsPreferences.LowBatteryThreshold.Default;
        }
        catch (Exception exception)
        {
            StartupLog.Write("low-battery-threshold", exception);
            return SettingsPreferences.LowBatteryThreshold.Default;
        }
    }

    private TrayMenuInputs TrayMenuInputsOf(
        SessionRefreshResult result, NowVehicleSnapshot now, ReadingSnapshot? reading,
        double? minutesToTarget, bool exterior)
    {
        if (PrivacyRedactionEnabled)
        {
            return TrayMenuInputs.Empty;
        }

        DateTimeOffset? finish = null;
        if (!result.IsCached && !result.IsOffline && result.Tray.IsCharging
            && minutesToTarget is >= 0 and <= 10080 && reading is { } read)
        {
            var estimate = read.FetchedAt.AddMinutes(minutesToTarget.Value);
            finish = estimate > DateTimeOffset.UtcNow ? estimate : null;
        }

        var renderedCarId = now.SelectedCarId;
        var cars = providers?.Fleet.VisibleVehicles
            .Select(vehicle => new TrayCarInput(
                CarId(vehicle),
                VehicleDisplayName(vehicle),
                CarId(vehicle) == renderedCarId))
            .ToArray() ?? Array.Empty<TrayCarInput>();
        return new TrayMenuInputs
        {
            HasCar = result.Selected,
            CarName = now.ModelName,
            BatteryText = now.BatteryText,
            RangeText = now.RangeText,
            IsOffline = result.IsOffline || result.IsCached,
            IsLocked = exterior ? NowTelemetry.Flag(reading, NowTelemetry.Locked) : null,
            CheckedAt = reading?.FetchedAt,
            ChargeFinishAt = finish,
            Cars = cars
        };
    }

    /// <summary>Registers the reader's editable shortcuts through one manager that reports conflicts.</summary>
    private void RegisterPanelHotkey(MainWindow main)
    {
        try
        {
            hotkeyManager = new HotkeyManager(
                WindowNative.GetWindowHandle(main),
                action => Enqueue(() => OnHotkey(action)));
            ApplyConfiguredHotkeys();
        }
        catch (Exception exception)
        {
            StartupLog.Write("hotkey", exception);
            ReportFailure("hotkey", "Shortcuts could not be registered. Keyboard controls are unavailable.");
        }
    }

    /// <summary>Applies the stored bindings, falling back to the shipped defaults when malformed.</summary>
    private IReadOnlyList<HotkeyApplyResult> ApplyConfiguredHotkeys()
    {
        if (hotkeyManager is null)
        {
            return [];
        }

        var bindings = new Dictionary<HotkeyAction, HotkeyBinding>();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var raw = TryGetPreference(SettingsPreferences.Hotkey(action), HotkeyBindings.DefaultText(action));
            bindings[action] = HotkeyBindings.Parse(raw, action) ?? HotkeyBindings.Default(action);
        }

        return hotkeyManager.Apply(bindings);
    }

    /// <summary>Navigation and panel actions only; a shortcut never sends a vehicle command.</summary>
    private void OnHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.Panel:
                if (window?.Tray is { IsRegistered: true } tray)
                {
                    var anchor = tray.GetAnchor();
                    panelController?.Toggle(new ShellPoint(anchor.Point.X, anchor.Point.Y),
                        new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height));
                }
                else
                {
                    panelController?.ToggleFromShortcut();
                }
                break;
            case HotkeyAction.Refresh:
                OnRefreshRequested();
                break;
            case HotkeyAction.Now:
            case HotkeyAction.Plan:
            case HotkeyAction.Log:
            case HotkeyAction.Car:
                ShowExpanded();
                window?.OpenSurface(action switch
                {
                    HotkeyAction.Plan => ViewSurface.Plan,
                    HotkeyAction.Log => ViewSurface.Log,
                    HotkeyAction.Car => ViewSurface.Car,
                    _ => ViewSurface.Now
                });
                break;
            case HotkeyAction.Settings:
                ShowExpanded();
                window?.OpenSettings();
                break;
        }
    }

    private void StartRefreshSchedule()
    {
        TryRun("refresh-schedule", () =>
        {
            if (session is null)
            {
                return;
            }

            schedule = new RefreshScheduler(
                () => DateTimeOffset.UtcNow, RunScheduledRefreshAsync,
                networkAvailable: NetworkInterface.GetIsNetworkAvailable());
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            schedule.RequestRefresh();
        });
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args) =>
        schedule?.SetNetworkAvailable(args.IsAvailable);

    /// <summary>One scheduled attempt, run on the UI thread like a manual refresh.</summary>
    private Task<RefreshOutcome> RunScheduledRefreshAsync(CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource<RefreshOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(async () =>
        {
            try
            {
                if (session is not { } active || active.SelectedScope() is null)
                {
                    // No car yet: look again at the idle cadence without reading anything.
                    done.TrySetResult(RefreshOutcome.Succeeded(
                        RefreshCadence.Interval(false, false, null, null)));
                    return;
                }

                done.TrySetResult(await RefreshAndPresentAsync(active, cancellationToken));
            }
            catch (Exception exception)
            {
                StartupLog.Write("scheduled-refresh", exception);
                done.TrySetResult(RefreshOutcome.Failed());
            }
        });
        return done.Task;
    }

    private void StopRefreshSchedule()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        schedule?.Dispose();
        schedule = null;
        panelHotkey?.Dispose();
        panelHotkey = null;
        hotkeyManager?.Dispose();
        hotkeyManager = null;
    }

    /// <summary>Reprojects the last reading so a changed setting shows without a vehicle read.</summary>
    private void PresentSettingsChange()
    {
        // Consent is granted only in Settings, which raises this event; apply it before presenting.
        var previouslyGranted = commands?.IsOptedIn() == true;
        SyncRemoteCommandConsent();
        if (!previouslyGranted && commands?.IsOptedIn() == true && session?.SelectedScope() is not null)
        {
            OnRefreshRequested();
        }

        ApplyInterfaceLanguage();
        ShellPresetChanged?.Invoke(CurrentShellPreset);
        PrivacyRedactionChanged?.Invoke(PrivacyRedactionEnabled);
        if (lastSnapshot is { } previous)
        {
            var snapshot = Project(previous.Result, previous.History);
            Present(snapshot);
            // A newly chosen render angle is fetched now rather than at the next refresh.
            RequestCarImage(previous.Result);
        }

        // Planner consents may have changed even when there is no snapshot to re-project.
        UpdateKeepAwake();
        ApplyConfiguredHotkeys();
        panelController?.SetFloatingAutoShow(
            TryGetPreference(PreferenceKeys.FloatingChargingPanel, true));
        window?.UpdateSettingsDiagnostics(BuildDiagnosticsSnapshot());
    }

    /// <summary>The stored panel size and content density the host applies to its shell.</summary>
    public ShellLayoutPreset CurrentShellPreset => new(
        TryGetPreference(PreferenceKeys.PanelSize, "standard"),
        TryGetPreference(PreferenceKeys.ContentDensity, "standard"));

    /// <summary>
    /// The constructed home-charger client. It owns no socket until a reader supplies an address;
    /// exposed so the host can wire setup without constructing a second client.
    /// </summary>
    public HomeAssistantClient? HomeAssistant => homeAssistant;

    /// <summary>The home-charger setup host the reader's settings can bind to.</summary>
    public HomeAssistantSessionHost? HomeAssistantSession => homeAssistantSession;

    /// <summary>True when the reader asked to hide VIN, plate and coordinate text.</summary>
    public bool PrivacyRedactionEnabled =>
        TryGetPreference(PreferenceKeys.PrivacyRedactionEnabled, false);

    /// <summary>
    /// True only for a fresh sign-in this launch, when the one-time pass has not been recorded and
    /// no restored account already carried the reader through it. Never true for an upgrade launch.
    /// </summary>
    public bool SetupPassNeeded =>
        accountPresent && !restoredAccountAtStartup && !setupPassRequested
        && !TryGetPreference(SetupPassCompleteKey, false);

    /// <summary>Asks the host to show the post-sign-in pass. Safe to call more than once.</summary>
    public void RequestSetupPass()
    {
        if (!SetupPassNeeded)
        {
            return;
        }

        setupPassRequested = true;
        var launch = new SetupPassLaunch(
            providers?.Fleet.Selected?.Provider ?? string.Empty,
            providers?.Fleet.Selected?.Label ?? string.Empty);
        Enqueue(() => SetupPassRequested?.Invoke(launch));
    }

    /// <summary>
    /// Records a completed pass. Only an explicit remote grant writes consent; the two safe
    /// presets never grant or revoke it, and the recorded preset is non-transferable.
    /// </summary>
    public void CompleteSetupPass(string preset, bool remoteConsent)
    {
        if (preferences is null)
        {
            return;
        }

        try
        {
            preferences.Set(SetupPassCompleteKey, true);
            var existing = preferences.Get(PreferenceKeys.OnboardingPreset);
            if (existing is "none" or "")
            {
                var wire = preset switch
                {
                    "safe" => "safe",
                    "remote" => "remote",
                    _ => "recommended"
                };
                preferences.Set(PreferenceKeys.OnboardingPreset, wire);
            }
            if (remoteConsent)
            {
                preferences.Set(PreferenceKeys.RemoteControlsConsent, true);
            }

            setupPassRequested = false;
            Enqueue(PresentSettingsChange);
        }
        catch (Exception exception)
        {
            StartupLog.Write("setup-pass", exception);
        }
    }

    /// <summary>Forwards the pass's authorization request without granting anything here.</summary>
    public void RequestRemoteAuthorization() => Enqueue(() => RemoteAuthorizationRequested?.Invoke());

    /// <summary>True when a restored session reported an expired sign-in during startup.</summary>
    public bool SessionExpiredAtStartup { get; private set; }

    /// <summary>Publishes an expired session to the host so it can navigate or reopen the panel.</summary>
    public void NotifySessionExpired()
    {
        SessionExpiredAtStartup = true;
        Enqueue(() => SessionExpired?.Invoke());
    }

    /// <summary>
    /// Binds the automation host to the selected car using the same command path as the UI. With no
    /// command authority, verifier, sink or selection the host stays null and no rule can dispatch.
    /// Evaluation uses the live capability and grant snapshot from AutomationSnapshot; a rule whose
    /// car reports no capability or write grant produces no dispatch.
    /// </summary>
    private void BindAutomation(VehicleSessionHost active)
    {
        var router = commandRouter;
        if (router is null || ownerVerifier is null || commandSink is null
            || automationOccurrences is null || active.SelectedScope() is not { } scope)
        {
            automation = null;
            automationScope = null;
            return;
        }

        if (automation is not null && automationScope == scope)
        {
            return;
        }

        TryRun("automation", () =>
        {
            automation = new AutomationHost(
                async (request, verifier, sink, variantSupported, token) =>
                {
                    var result = await router.DispatchAsync(
                        request, verifier, sink, variantSupported, token).ConfigureAwait(false);
                    FileNowCommand(request.Scope, result, request);
                    return result;
                },
                scope, ownerVerifier, commandSink, automationOccurrences);
            automationScope = scope;
        });
    }

    /// <summary>
    /// The capability/grant snapshot a rule check needs. Capabilities come from the same live
    /// profile the UI uses, and a write grant is required as well; an absent snapshot denies every
    /// rule because no command is invented from stale or unconsented state.
    /// </summary>
    private AutomationCapabilitySnapshot? AutomationSnapshot()
    {
        if (session?.SelectedScope() is not { } scope)
        {
            return null;
        }

        var profile = polestarCommandCapabilities;
        IReadOnlySet<CommandCase> supported = profile?.Scope == scope
            ? (profile.Profile.Supported.Where(command =>
                commandSink?.Supports(command, scope) == true)).ToHashSet()
            : NoPolestarCapabilities;
        return SelectedAutomationSession.Create(scope, profile?.Scope,
            supported, profile?.ReadAt ?? default,
            DateTimeOffset.Now, PreferenceFlag(PreferenceKeys.AutomationEnabled),
            PreferenceFlag(PreferenceKeys.RemoteControlsConsent),
            scope.Provider == PolestarProvider.ProviderName && polestarProvider?.HasCommandGrant(scope.AccountId) == true,
            ownerVerifier?.RequiredForEveryCommand ?? true,
            AppHomeTimeZone());
    }

    /// <summary>
    /// Evaluates persisted automation rules after a refresh. The explicit opt-in is read from
    /// preferences: with it off nothing is evaluated, and with no host or rule store nothing fires.
    /// Rules that dispatch persist their fired day so a relaunch cannot repeat them.
    /// </summary>
    private void EvaluateStoredRules()
    {
        if (automation is null || automationRules is null || preferences is null)
        {
            return;
        }

        // The engine is given the selected car's live capabilities and write grants, not an empty
        // context. With no opt-in or no selected scope no rule is evaluated.
        var snapshot = AutomationSnapshot();
        if (snapshot is null || !snapshot.Authorized || automationScope is not { } scope
            || session?.SelectedScope() != scope)
        {
            return;
        }

        TryRun("automation-evaluate", () =>
        {
            var rules = automationRules.ReadAll().Where(rule => SelectedAutomationSession.TargetsSelected(rule, scope)).ToArray();
            if (rules.Length == 0)
            {
                return;
            }

            // Schedules are wall-clock times in the reader's home zone, so the engine needs local
            // time to build the day and stamp the fired occurrence.
            var report = automation.Evaluate(rules, snapshot, DateTimeOffset.Now);
            // Only a send that the shared authority actually admitted closes the day. A refused
            // or failed dispatch leaves the rule eligible for the same-day retry. A rule whose car
            // reports no capability or write grant produces no outcome, so nothing is marked.
            foreach (var outcome in report.Outcomes.Where(o => o.Sent))
            {
                automationRules.MarkFired(
                    outcome.Dispatch.RuleId,
                    outcome.Dispatch.OccurrenceDay
                    ?? DateOnly.FromDateTime(outcome.Dispatch.At.Date));
            }
        });
    }

    /// <summary>
    /// Fetches the selected car's studio render once per run and keeps it on disk. It runs beside
    /// the refresh, so a slow or missing picture never delays a reading.
    /// </summary>
    private void RequestCarImage(SessionRefreshResult result)
    {
        RequestCarGallery(result);
        if (result.Scope is not { } scope
            || carImages is not { IsConfigured: true } client
            || carImageCache is not { } cache
            || providers?.Fleet.Selected is not { Build: { } build } selected
            || selected.Scope != scope
            || scope.Provider != ProviderRegistry.PolestarProviderName
            || !EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleImage))
            || cache.Find(scope.Vin, RenderAngle()) is not null)
        {
            return;
        }

        var angle = RenderAngle();

        lock (carImageRequests)
        {
            if (!carImageRequests.Add($"{scope.Vin}/{angle}"))
            {
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var image = await client.FetchAsync(build, angle).ConfigureAwait(false);
                if (image is null)
                {
                    return;
                }

                cache.Save(scope.Vin, image, angle);
                Enqueue(() =>
                {
                    if (lastSnapshot is { } previous && previous.Result.Scope == scope)
                    {
                        var updated = previous with
                        {
                            Now = previous.Now with { VehicleImage = CarImageOf(scope) },
                            VehicleImage = CarImageOf(scope),
                            CarDetails = CarDetailsOf(
                                scope, previous.Result.Reading?.Snapshot,
                                SourceOf(scope.Provider))
                        };
                        Present(updated);
                    }
                });
            }
            catch (Exception exception)
            {
                StartupLog.Write("car-image", exception);
            }
        });
    }

    /// <summary>
    /// Points the gallery at the selected car and downloads, once per run, every render the service
    /// lists for it. The log records which angles came back, never an address or the VIN.
    /// </summary>
    private void RequestCarGallery(SessionRefreshResult result)
    {
        var allowed = !PrivacyRedactionEnabled
            && EnabledFeaturesOf().Contains(AppFeatures.Id(AppFeature.VehicleImage));
        if (result.Scope is not { } scope || carImageCache is not { } cache || !allowed)
        {
            Views.Controls.CarGallery.Source = null;
            Enqueue(Views.Controls.CarGallery.Invalidate);
            return;
        }

        Views.Controls.CarGallery.Source = () => cache.List(scope.Vin)
            .Select(entry => new Views.Controls.CarRender(entry.Code, new Uri(entry.Path)))
            .ToArray();
        Views.Controls.CarGallery.Selected = RenderAngle;
        Views.Controls.CarGallery.Choose = code => Enqueue(() =>
        {
            preferences?.Set(PreferenceKeys.CarRenderAngle, code);
            PresentSettingsChange();
            Views.Controls.CarGallery.Invalidate();
        });

        if (carImages is not { IsConfigured: true } client
            || providers?.Fleet.Selected is not { Build: { } build } selected
            || selected.Scope != scope
            || scope.Provider != ProviderRegistry.PolestarProviderName)
        {
            return;
        }

        lock (carImageRequests)
        {
            if (!carImageRequests.Add($"{scope.Vin}/gallery"))
            {
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var listed = await client.FetchAllAsync(
                    build,
                    code => cache.Find(scope.Vin, code) is not null,
                    (code, image) =>
                    {
                        cache.Save(scope.Vin, image, code);
                        Enqueue(Views.Controls.CarGallery.Invalidate);
                    }).ConfigureAwait(false);
                StartupLog.Write("car-gallery", new InvalidOperationException(
                    "listed transparent " + Angles(listed, opaque: false)
                    + "; opaque " + Angles(listed, opaque: true)));
            }
            catch (Exception exception)
            {
                StartupLog.Write("car-gallery", exception);
            }
        });
    }

    private static string Angles(IReadOnlyList<int> codes, bool opaque) => string.Join(
        ",", codes.Where(code => CarRenderCode.IsOpaque(code) == opaque).Select(CarRenderCode.Angle));

    /// <summary>The environment's key wins; otherwise the one the build embedded, if any.</summary>
    private static string? BuiltinImageKey() =>
        Environment.GetEnvironmentVariable(PolestarImageClient.ApiKeyVariable) is { Length: > 0 } configured
            ? configured
            : typeof(App).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .OfType<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "PolestarImageApiKey")?.Value;

    private int RenderAngle() =>
        preferences?.Get(PreferenceKeys.CarRenderAngle) ?? PolestarImageClient.DefaultAngle;

    /// <summary>The chosen angle, or another stored one while the chosen angle is still on its way.</summary>
    private Uri? CarImageOf(TripHistoryScope? scope) =>
        scope is { } selected && carImageCache?.FindAny(selected.Vin, RenderAngle()) is { } path
            ? new Uri(path)
            : null;

    /// <summary>
    /// What Car shows beyond the factory build: the render, the odometer and the service interval,
    /// each only when the car or provider supplied it.
    /// </summary>
    private Views.Car.CarInfoDetails? CarDetailsOf(
        TripHistoryScope? scope, ReadingSnapshot? reading, string source)
    {
        if (scope is null)
        {
            return null;
        }

        DateTimeOffset? reportedAt = Number(reading, "reportedAtUnixSeconds") is { } seconds
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
            : reading?.FetchedAt;
        var provenance = new Views.Car.CarInfoProvenance(source, reportedAt);
        var cards = new List<Views.Car.CarInfoCard>();
        var carData = CarDataOf(scope);
        var odometer = Number(reading, VolvoProvider.OdometerKey);
        if (carData is not null)
        {
            cards.AddRange(CarDataCards(carData, source, reading?.FetchedAt, odometer, reportedAt));
        }

        if (carData?.Trips is null && odometer is { } distance)
        {
            var label = Localized("Car.Info.Odometer", "Odometer");
            var display = AppDisplayPreferences.CreateFormatPolicy(preferences);
            cards.Add(new Views.Car.CarInfoCard(
                "trip-computer", label, "Specifications",
                new[]
                {
                    new Views.Car.CarInfoReading(
                        label, display.FormatDistance(distance, decimals: 0),
                        source, reportedAt)
                },
                provenance));
        }

        var image = CarImageOf(scope);
        var enabled = EnabledFeaturesOf();
        if (enabled.Contains(AppFeatures.Id(AppFeature.ExteriorStatus)))
        {
            var openingsAt = ReadingTime(reading, "openingsReportedAtUnixSeconds");
            var openings = NowTelemetry.Openings.Select(key => (Key: key, State: OpeningText(NowTelemetry.Opening(reading, key))))
                .Where(item => item.State is not null)
                .Select(item => new Views.Car.CarInfoReading(PositionText(item.Key), item.State, source, openingsAt))
                .ToArray();
            if (openings.Length > 0)
            {
                cards.Add(new Views.Car.CarInfoCard("openings", Localized("NowOpeningsHeading", "Doors & openings"),
                    "Access", openings));
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.TyreAndWarnings)))
        {
            var tyresAt = ReadingTime(reading, "healthReportedAtUnixSeconds");
            var tyres = NowTelemetry.Wheels.Select(wheel => (Wheel: wheel, Value: TyreValue(reading, wheel)))
                .Where(item => item.Value is not null)
                .Select(item => new Views.Car.CarInfoReading(PositionText(item.Wheel), item.Value, source, tyresAt))
                .ToArray();
            if (tyres.Length > 0)
            {
                cards.Add(new Views.Car.CarInfoCard("tyres", Localized("NowTyresHeading", "Tyre status"), "Access", tyres));
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleLocation)) && !PrivacyRedactionEnabled
            && Number(reading, "latitude") is >= -90 and <= 90 and { } latitude
            && Number(reading, "longitude") is >= -180 and <= 180 and { } longitude)
        {
            var label = Localized("NowLocationHeading", "Parking location");
            var rows = new[] { new Views.Car.CarInfoReading(label, $"{latitude:0.00000}, {longitude:0.00000}",
                source, ReadingTime(reading, NowTelemetry.LocationReportedAt), isPrivate: true) };
            cards.Add(new Views.Car.CarInfoCard("parking", label, "Access", rows,
                link: VehicleMapUri(latitude, longitude)));
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleHealth)) && FluidsCardOf(reading, source) is { } fluids)
        {
            cards.Add(fluids);
        }

        return new Views.Car.CarInfoDetails
        {
            RatedBatteryCapacityKwh = carData?.Equipment?.BatteryCapacityKwh,
            ConfiguredUsableBatteryCapacityKwh = preferences is { } specificationStore && scope is not null
                ? VehiclePreferenceStore.Specification(specificationStore, scope.Vin).Capacity : null,
            Service = ServiceOf(reading, carData),
            HealthState = providers?.Fleet.Selected is { } picked && picked.Scope == scope
                ? HealthStateOf(picked, reading) : null,
            Cards = cards,
            Provenance = provenance,
            StudioImages = image is null ? null : new Dictionary<string, Uri> { ["exterior"] = image }
        };
    }

    /// <summary>Service intervals exactly as the car reported them, or null when it reported none.</summary>
    private static Service? ServiceOf(ReadingSnapshot? reading, PolestarCarData? data)
    {
        var days = Number(reading, "daysToService");
        var distance = Number(reading, "distanceToServiceKm");
        var hours = data?.Health?.EngineHoursToService;
        return days is null && distance is null && hours is null
            ? null
            : new Service(
                DaysToService: days is { } d ? (int)d : null,
                DistanceToServiceKm: distance is { } km ? (int)km : null,
                EngineHoursToService: hours);
    }

    private async Task<RefreshOutcome> RefreshAndPresentAsync(
        VehicleSessionHost active, CancellationToken cancellationToken = default)
    {
        var revision = Interlocked.Increment(ref refreshPresentationRevision);
        var selection = providers?.Fleet.Generation;
        bool IsCurrent(TripHistoryScope? scope) => !cancellationToken.IsCancellationRequested
            && ReferenceEquals(session, active) && active.SelectedScope() == scope
            && providers?.Fleet.Generation == selection && Volatile.Read(ref refreshPresentationRevision) == revision;
        RefreshOutcome Cancelled()
        {
            Enqueue(() =>
            {
                if (Volatile.Read(ref refreshPresentationRevision) == revision)
                {
                    ShowRefreshCancelled();
                }
            });

            return RefreshOutcome.Cancelled;
        }

        ShowRefreshLoading();
        try
        {
            BindAutomation(active);
            var result = await active.RefreshSelectedAsync(cancellationToken).ConfigureAwait(false);
            if (!IsCurrent(result.Scope) || (result.Selected && result.Status == RefreshStatus.Cancelled))
            {
                return Cancelled();
            }

            var refreshedHistory = await Task.Run(() => ReadHistory(result), cancellationToken)
                .ConfigureAwait(false);
            if (!IsCurrent(result.Scope))
            {
                return Cancelled();
            }

            void PresentCurrent()
            {
                if (!IsCurrent(result.Scope))
                {
                    return;
                }

                var previous = lastSnapshot;
                var snapshot = Project(result, previous is not null && ReferenceEquals(previous.Result, result)
                    ? previous.History : refreshedHistory);
                Present(snapshot);
                window?.UpdateSettingsAccounts(accounts?.Accounts ?? Array.Empty<ConnectedAccount>(),
                    providers?.Fleet.Vehicles ?? Array.Empty<FleetVehicle>());
            }

            async Task Enrich(Task work, string operation)
            {
                try
                {
                    await work.ConfigureAwait(false);
                    Enqueue(PresentCurrent);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    StartupLog.Write(operation, exception);
                }
            }

            SyncRemoteCommandConsent();
            ReconcileNowReceipts(result);
            Enqueue(PresentCurrent);
            RequestCarImage(result);
            PublishRefreshNotice(result);
            // A prune only has scopes once discovery/selection has run, so apply it after a
            // refresh as well as at startup (where it is necessarily a no-op on a fresh install).
            TryRun("retention", () => active.ApplyRetention());
            if (result.Scope is { } scope)
            {
                async Task RefreshCapabilities()
                {
                    if (scope.Provider == ProviderRegistry.VolvoProviderName)
                    {
                        if (volvoProvider is { } volvo && TryGetPreference(PreferenceKeys.RemoteControlsConsent, false))
                        {
                            var available = await volvo.DiscoverAuthorizedCommandsAsync(
                                new VolvoRequestScope(scope.AccountId, scope.Vin), cancellationToken).ConfigureAwait(false);
                            if (IsCurrent(scope))
                            {
                                volvoCommandCapabilities = new(scope, DateTimeOffset.UtcNow, available);
                                SyncRemoteCommandConsent();
                            }
                        }
                        return;
                    }

                    if (await RefreshPolestarCommandCapabilitiesAsync(scope, cancellationToken).ConfigureAwait(false)
                        && IsCurrent(scope))
                    {
                        SyncRemoteCommandConsent();
                    }
                }

                await Task.WhenAll(
                    Enrich(RefreshHomeChargerAsync(scope, cancellationToken), "charger-read"),
                    Enrich(RefreshPlannerPricesAsync(result, cancellationToken), "planner-prices"),
                    Enrich(RefreshNowWeatherAsync(result, cancellationToken), "vehicle-weather"),
                    Enrich(RefreshCapabilities(), "command-capabilities")).ConfigureAwait(false);
            }

            if (IsCurrent(result.Scope))
            {
                BindAutomation(active);
                EvaluateStoredRules();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Cancelled();
            }

            var retryDelay = result.Reading?.RetryAt - DateTimeOffset.UtcNow;
            if (retryDelay is { Ticks: > 0 } delay)
            {
                return RefreshOutcome.RateLimited(delay);
            }

            if (result.IsOffline)
            {
                return RefreshOutcome.Failed();
            }

            if (CommandConfirmationPollDelay(result.Scope) is { } confirmationDelay)
            {
                return RefreshOutcome.Succeeded(confirmationDelay, addsJitter: false);
            }

            return RefreshOutcome.Succeeded(
                RefreshCadence.ForReading(result.Reading?.Snapshot, DateTimeOffset.UtcNow));
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }
        catch (Exception exception)
        {
            // The outcome must be visible for every failed refresh, including unexpected types;
            // otherwise ShowRefreshLoading leaves the surface stuck in its loading state.
            StartupLog.Write("refresh", exception);
            ShowRefreshFailure();
            return RefreshOutcome.Failed();
        }
    }

    /// <summary>Lists the cars of a freshly signed-in account, then reads the selected one.</summary>
    private async Task ConnectAccountAsync(string provider, string accountId, string? polestarVin = null)
    {
        if (accounts is null)
        {
            ShowNowMessage("AccountStorageUnavailable",
                "Signed in, but local storage could not be opened, so no car can be read.");
            return;
        }

        try
        {
            ShowRefreshLoading();
            var result = await accounts.ConnectAsync(provider, accountId, polestarVin: polestarVin);
            Enqueue(() => PresentAccount(result));
        }
        catch (Exception exception)
        {
            StartupLog.Write("account-connect", exception);
            ReportFailure("account-connect", "Sign-in could not be completed. Nothing was changed.");
            Enqueue(() => PresentAccount(AccountConnection.Unavailable));
        }
    }

    private async Task RestoreAccountsAsync()
    {
        if (accounts is null)
        {
            return;
        }

        try
        {
            var restored = await accounts.RestoreAsync();
            if (restored.Count == 0)
            {
                return;
            }

            // One working account is enough to show a car; otherwise report the first problem.
            var working = restored.Any(entry => entry.Result == AccountConnection.Connected);
            var outcome = working ? AccountConnection.Connected : restored[0].Result;
            Enqueue(() =>
            {
                // Only a working restored account proves a signed-in reader. An expired or failed
                // restore must not claim one, even though it still reports its expired state.
                // Restored credentials also belong to an earlier install session: the one-time pass
                // and its consent must not be repeated for them.
                if (working)
                {
                    accountPresent = true;
                    restoredAccountAtStartup = true;
                }

                PresentAccount(outcome, restored: true);
            });
        }
        catch (Exception exception)
        {
            StartupLog.Write("account-restore", exception);
            ReportFailure("account-restore", "Saved accounts could not be restored. Sign in again.");
        }
    }

    private void PresentAccount(AccountConnection result, bool restored = false)
    {
        fileLog?.Info("signin", "account " + result);
        if (accounts?.LastFailure is { } failure && result != AccountConnection.Connected)
        {
            StartupLog.Write("discovery", failure);
        }

        switch (result)
        {
            case AccountConnection.Connected:
                OnRefreshRequested();
                // Only a fresh interactive connection starts the post-sign-in pass. A restored
                // account has already passed it on an earlier launch.
                if (!restored)
                {
                    RequestSetupPass();
                }

                break;
            case AccountConnection.VehicleNotOnAccount:
                ShowNowMessage("AccountPolestarVinNotFound",
                    "The entered VIN is not on this Polestar account. Nothing was selected.");
                break;
            case AccountConnection.NoVehicles:
                ShowNowMessage("AccountNoVehicles", "Signed in, but this account lists no car.");
                break;
            case AccountConnection.SignInRequired:
                ShowNowMessage("AccountSignInRequired", "The sign-in has expired. Sign in again.");
                // The shell decides how to reopen the panel; the app only reports the signal.
                NotifySessionExpired();
                break;
            default:
                var status = (accounts?.LastFailure as PolestarProviderException)?.StatusCode
                    ?? (accounts?.LastFailure as VolvoDiscoveryException)?.StatusCode ?? 0;
                ShowNowMessage("AccountCarsUnreadable",
                    status > 0
                        ? Localized("AccountCarsUnreadableStatus",
                            "Signed in, but the car list could not be read. (HTTP {0})", status)
                        : Localized("AccountCarsUnreadable",
                            "Signed in, but the car list could not be read."));
                break;
        }
    }

    /// <summary>
    /// IMP-01: one refresh, one host-side projection. Every page, the tray and the compact panel
    /// consume this value. A key the car did not report stays null; no powertrain, schedule, price
    /// or zero reading is invented to fill a gap.
    /// </summary>
    private ShellSnapshot Project(SessionRefreshResult result, ShellHistoryData historyData)
    {
        var reading = result.Reading?.Snapshot;
        var scope = result.Scope;
        var signals = TraySignals.From(reading);
        var at = DateTimeOffset.UtcNow;
        var readouts = VehicleReadouts.From(result);
        var battery = readouts.BatteryPercentage;
        var target = readouts.ChargeTargetPercentage is { } chargeTarget ? (int?)Math.Round(chargeTarget) : null;
        var power = readouts.ChargingPowerWatts;
        var fuel = Number(reading, VolvoProvider.FuelLevelKey);
        var minutesToTarget = Number(reading, VolvoProvider.EstimatedChargingTimeKey);
        var weather = WeatherFor(scope, reading, at);
        var temperature = weather?.Temperature
            ?? Number(reading, "ambientTemperatureCelsius", "ambientTemperature", "ambientTempC");
        var weatherObservedAt = weather is null ? ReadingTime(reading, "weatherReportedAtUnixSeconds")
            : weather.ObservedAt;
        var charging = readouts.ChargingState;
        var source = SourceOf(scope?.Provider);
        var specifications = SpecificationsOf(result, source);
        var figures = FiguresOf(reading, source, battery, target, at, scope, result.IsCached || result.IsOffline);
        var schedules = SchedulesOf(CarDataOf(scope), scope);
        var enabledIds = EnabledFeaturesOf();
        var capabilities = CapabilitiesOf(reading, scope);
        var hasElectricRange = result.Powertrain is VehiclePowertrain.BatteryElectric
            or VehiclePowertrain.PlugInHybrid or VehiclePowertrain.MildHybrid;
        var nowFeatures = NowFeaturesOf(enabledIds);
        var exceptions = NowWarningsOf(reading, nowFeatures, CarDataOf(scope)?.Health);
        var checks = ReadinessChecksOf(hasElectricRange, battery, fuel, result.IsCached, reading, at, nowFeatures);
        var readiness = DepartureOf(schedules, at, battery, target, power, minutesToTarget,
            result.IsCached, reading);
        var currentLimit = Number(reading, VolvoProvider.ChargingCurrentLimitKey);
        var details = ControlDetailsOf(target, currentLimit, minutesToTarget, charging, capabilities);
        var pending = NowReceiptsOf(scope);
        var selected = providers?.Fleet.Selected;
        var modelName = selected is { } car && car.Scope == scope ? VehicleDisplayName(car) : null;
        var cards = NowDetailCards(reading, nowFeatures, charging, target, battery, readouts.Battery.Value,
            power, minutesToTarget, historyData, at, result.Selected, result.Powertrain, exceptions);
        bool HasCardReading(NowCardKind kind) => cards.GetValueOrDefault(kind)?.HasReading == true;
        var attention = AttentionTextOf(signals, checks);
        var states = NowControlStates(reading, charging, power, target, currentLimit, nowFeatures);
        var commandsForCar = scope is null ? NoPolestarCapabilities : CommandCapabilitiesFor(scope);
        var commandProfile = scope is not null && polestarCommandCapabilities is { } savedProfile
            && savedProfile.CanUseFor(scope, at)
            ? savedProfile.Profile : null;
        var intents = NowCommandIntents(reading, nowFeatures, details, commandsForCar,
            target, currentLimit, charging, at, result.IsCached || result.IsOffline, commandProfile, scope);
        var planner = PlannerViewModelOf(figures, schedules, showOpenInPlan: false);
        var receipt = ReceiptViewModelOf(pending, at);
        var homeCharger = HomeChargerViewModelOf(scope, modelName, at);
        var cars = providers?.Fleet.VisibleVehicles.Select(vehicle => new CompactCar(
            CarId(vehicle), VehicleDisplayName(vehicle))).ToArray();
        var selectedCarId = selected is { } picked && picked.Scope == scope ? CarId(picked) : null;
        var composition = TabComposition.FromJson(TryGetPreference(TabLayoutSection.CompositionKey, string.Empty));
        var nowItems = composition.VisibleItems(TabRef.Vehicle);
        var fullNowPlanner = composition.ViewType(TabItemId.ControlsChargingPlanner, TabRef.Vehicle) == CardViewType.Full;
        var nowPlanner = PlannerViewModelOf(figures, schedules,
            summary: !fullNowPlanner, showOpenInPlan: true);

        var displayFormat = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var now = new NowVehicleSnapshot(
            new NowPlacementContext(
                result.Selected
                    ? new NowVehicleContext(true, result.Powertrain,
                        SupportsWeather: temperature is not null,
                        SupportsOpenings: cards.ContainsKey(NowCardKind.Openings),
                        SupportsTyres: cards.ContainsKey(NowCardKind.Tyres),
                        SupportsLocation: cards.ContainsKey(NowCardKind.Location),
                        SupportsHomeCharger: homeCharger is not null)
                    : null,
                new NowCardTelemetry(
                    HasIdentity: result.Selected,
                    HasReceipts: pending.Count > 0,
                    HasAttention: attention is not null,
                    HasExceptions: exceptions.Count > 0,
                    HasWeather: temperature is not null,
                    HasCharging: HasCardReading(NowCardKind.Charging),
                    HasHomeChargerData: homeCharger is not null,
                    HasFuelOrEngine: HasCardReading(NowCardKind.FuelEngine),
                    HasReadiness: checks.Count > 0,
                    HasOpenings: HasCardReading(NowCardKind.Openings),
                    HasTyres: HasCardReading(NowCardKind.Tyres),
                    HasLocation: HasCardReading(NowCardKind.Location)),
                HomeChargerSignedIn: homeCharger is not null),
            EnabledFeatures: nowFeatures,
            ChosenControls: NowQuickControls.ParseStored(
                TryGetPreference(NowControlsKey, NowQuickControls.Serialize(NowQuickControls.All))),
            Capabilities: capabilities,
            SupportsTrunkControl: commandsForCar.Contains(CommandCase.OpenTailgate)
                || commandsForCar.Contains(CommandCase.CloseTailgate) || commandsForCar.Contains(CommandCase.UnlockTrunk),
            ChargingState: charging,
            ChargingStateText: states.GetValueOrDefault(NowQuickControl.Charging),
            BatteryPercentage: battery,
            ChargeTargetPercentage: target,
            BatteryText: readouts.Battery.Value,
            RangeText: readouts.RangeKilometers is { } range ? displayFormat.FormatDistance(range, decimals: 0) : null,
            ReadinessText: DepartureReadinessTextOf(readiness, checks),
            DepartureText: DepartureTextOf(NextDepartureOf(schedules, at), at),
            LatestChargingSessionText: LatestSessionTextOf(historyData.Sessions),
            WeatherTemperatureText: temperature is { } degrees
                ? displayFormat.FormatTemperature(degrees) : null,
            WeatherConditionText: NowWeatherCondition(weather?.Code),
            WeatherObservedText: weatherObservedAt is { } observed
                ? Localized("NowWeatherObserved", "Observed {0}", AgePhrase(observed, at))
                : null,
            AttentionText: attention,
            ModelName: modelName,
            VehicleIdentityText: selected?.Scope == scope ? selected?.Build?.RegistrationNumber ?? scope?.Vin : scope?.Vin,
            FreshnessText: FreshnessOf(reading, at),
            ErrorText: ErrorOf(result),
            IsCached: result.IsCached,
            IsOffline: result.IsOffline,
            ReducedMotion: shell?.ReducedMotion ?? false,
            ControlDetails: details,
            ControlStates: states,
            Planner: nowPlanner,
            HomeCharger: homeCharger,
            Receipt: receipt,
            DetailCards: cards,
            Cars: cars,
            SelectedCarId: selectedCarId,
            CommandIntents: intents,
            CommandDiscoveryError: CommandDiscoveryBlocker(),
            Layout: nowItems,
            SummaryCards: nowItems.Where(item => composition.ViewType(item, TabRef.Vehicle) == CardViewType.Summary)
                .ToHashSet(),
            PrivacyRedaction: PrivacyRedactionEnabled,
            IsSignedIn: IsSignedIn());

        var clock = ReaderClock();
        var compact = CompactReadoutProjection.Project(result.Selected
            ? new CompactVehicleReading(
                battery, charging, target, power,
                RangeKm: readouts.RangeKilometers,
                CheckedAt: reading?.FetchedAt,
                IsOffline: result.IsOffline,
                IsCached: result.IsCached,
                ModelName: now.ModelName,
                Cars: cars,
                SelectedCarId: selectedCarId,
                ClimateActive: CompactVehicleReading.Flag(reading?.Values, TraySignals.ClimateActiveKey, "isClimateActive"),
                MinutesToTarget: minutesToTarget,
                Clock: clock)
            : null);
        var tray = result.Selected ? (result.Tray.ToTrayStatusInputs() with
        {
            Offline = result.IsOffline || result.IsCached,
            ChargingFault = charging == DomainChargingState.Fault
                || ConnectionOf(reading) == DomainChargerConnection.Fault,
            RemoteOperationUntil = pending.Where(receipt => receipt.IsPending)
                .Select(receipt => (DateTimeOffset?)receipt.ConfirmationDeadline).Max()
        }).RequireLiveCharging(compact.IsLiveCharging) : default;
        if (result.Selected && charging == DomainChargingState.Unknown && !tray.IsCharging)
        {
            tray = tray with { ChargingUnconfirmed = true };
        }

        return new ShellSnapshot(
            result, now with { VehicleImage = CarImageOf(scope) }, tray,
            TrayMenuInputsOf(
                result, now, reading, minutesToTarget,
                nowFeatures.Contains(NowFeatureFlag.ExteriorStatus)) with
            {
                Clock = clock
            }, compact,
            specifications.Build, specifications.Specifications,
            specifications.Supported, figures, schedules, historyData,
            IsSignedIn(), enabledIds,
            Notice: null,
            Readiness: readiness,
            Planner: planner,
            HomeCharger: homeCharger,
            Receipt: receipt,
            VehicleImage: CarImageOf(scope),
            CarDetails: CarDetailsOf(scope, reading, source));
    }

    /// <summary>Reads a preference without letting a broken store abort a projection.</summary>
    private T TryGetPreference<T>(PreferenceDescriptor<T> key, T fallback)
    {
        try
        {
            // An explicit store check avoids ?? on an unconstrained T (CS8978).
            return preferences is { } store ? store.Get(key) : fallback;
        }
        catch (Exception exception)
        {
            StartupLog.Write("preference-read", exception);
            return fallback;
        }
    }

    /// <summary>
    /// Now's feature flags are the subset of stored AppFeature identifiers its cards consult.
    /// A remote consent never implies a Now reading feature; only the recorded identifiers do.
    /// </summary>
    private static IReadOnlySet<NowFeatureFlag> NowFeaturesOf(IReadOnlySet<string> enabled)
    {
        var pairs = new (AppFeature Feature, NowFeatureFlag Flag)[]
        {
            (AppFeature.VehicleImage, NowFeatureFlag.VehicleImage),
            (AppFeature.ChargingDetails, NowFeatureFlag.ChargingDetails),
            (AppFeature.VehicleHealth, NowFeatureFlag.VehicleHealth),
            (AppFeature.ExteriorStatus, NowFeatureFlag.ExteriorStatus),
            (AppFeature.TyreAndWarnings, NowFeatureFlag.TyreAndWarnings),
            (AppFeature.VehicleWeather, NowFeatureFlag.VehicleWeather),
            (AppFeature.VehicleLocation, NowFeatureFlag.VehicleLocation),
            (AppFeature.ChargingSchedule, NowFeatureFlag.ChargingSchedule),
            (AppFeature.SmartChargingPlanner, NowFeatureFlag.SmartChargingPlanner),
            (AppFeature.RemoteClimate, NowFeatureFlag.RemoteClimate),
            (AppFeature.RemotePreCleaning, NowFeatureFlag.RemotePreCleaning),
            (AppFeature.RemoteCharging, NowFeatureFlag.RemoteCharging),
            (AppFeature.RemoteLocks, NowFeatureFlag.RemoteLocks),
            (AppFeature.RemoteWindows, NowFeatureFlag.RemoteWindows),
            (AppFeature.RemoteHonkFlash, NowFeatureFlag.RemoteHonkFlash)
        };
        var result = new HashSet<NowFeatureFlag>();
        foreach (var (feature, flag) in pairs)
        {
            if (enabled.Contains(AppFeatures.Id(feature)))
            {
                result.Add(flag);
            }
        }

        return result;
    }

    private IReadOnlySet<NowCapability> CapabilitiesOf(ReadingSnapshot? reading, TripHistoryScope? scope)
    {
        var capabilities = new HashSet<NowCapability>();
        if (scope?.Provider == PolestarProvider.ProviderName)
        {
            var supported = PolestarCapabilitiesFor(scope);
            if (supported.Contains(CommandCase.SetChargeTarget))
            {
                capabilities.Add(NowCapability.ChargeTarget);
            }

            if (supported.Contains(CommandCase.SetAmpLimit))
            {
                capabilities.Add(NowCapability.ChargingCurrentLimit);
            }

            if (supported.Contains(CommandCase.StartPreCleaning))
            {
                capabilities.Add(NowCapability.PreCleaning);
            }

            if (supported.Contains(CommandCase.OpenWindows) || supported.Contains(CommandCase.CloseWindows))
            {
                capabilities.Add(NowCapability.Windows);
            }

            if (supported.Contains(CommandCase.HonkAndFlash) || supported.Contains(CommandCase.FlashLights)
                || supported.Contains(CommandCase.HonkHorn))
            {
                capabilities.Add(NowCapability.HonkAndFlash);
            }

            return capabilities;
        }

        if (scope is not null && CommandCapabilitiesFor(scope).Overlaps(
            new[] { CommandCase.HonkAndFlash, CommandCase.FlashLights, CommandCase.HonkHorn }))
        {
            capabilities.Add(NowCapability.HonkAndFlash);
        }

        if (Number(reading, VolvoProvider.TargetChargeLevelKey) is not null)
        {
            capabilities.Add(NowCapability.ChargeTarget);
        }

        if (Number(reading, VolvoProvider.ChargingCurrentLimitKey) is not null)
        {
            capabilities.Add(NowCapability.ChargingCurrentLimit);
        }

        return capabilities;
    }

    /// <summary>Domain readiness checks built only from readings the car reported.</summary>
    private IReadOnlyList<ReadinessCheck> ReadinessChecksOf(
        bool hasElectricRange, double? battery, double? fuel, bool isCached,
        ReadingSnapshot? reading, DateTimeOffset at, IReadOnlySet<NowFeatureFlag> features)
    {
        var reportedAt = ReadingTime(reading, "reportedAtUnixSeconds");
        var exterior = features.Contains(NowFeatureFlag.ExteriorStatus);
        var reportedWarnings = NowTelemetry.Warnings.Where(key => NowTelemetry.Flag(reading, key) is not null).ToArray();
        var warnings = NowWarningsOf(reading, features, health: null);
        return VehicleReadiness.Checks(new VehicleReadinessInputs(
            HasElectricRange: hasElectricRange,
            HasFuelRange: fuel is not null,
            BatteryPercentage: battery,
            FuelLevelPercent: fuel,
            IsLocked: exterior ? NowTelemetry.Flag(reading, NowTelemetry.Locked) : null,
            Openings: exterior ? NowTelemetry.Openings.Select(key => NowTelemetry.Opening(reading, key)).ToArray() : null,
            ReportedWarnings: features.Contains(NowFeatureFlag.VehicleHealth) ? reportedWarnings : null,
            Warnings: warnings,
            LowBatteryThreshold: LowBatteryLimit(),
            IsCached: isCached,
            BatteryReportedAt: reportedAt,
            FuelReportedAt: ReadingTime(reading, "fuelReportedAtUnixSeconds"),
            LocksReportedAt: ReadingTime(reading, "locksReportedAtUnixSeconds"),
            OpeningsReportedAt: ReadingTime(reading, "openingsReportedAtUnixSeconds"),
            HealthReportedAt: ReadingTime(reading, "healthReportedAtUnixSeconds"),
            Now: at));
    }

    /// <summary>The readiness line names each reported verdict; an unreported row says so.</summary>
    private string? ReadinessTextOf(IReadOnlyList<ReadinessCheck> checks)
    {
        // The figures and cards already show what was reported; this line is only for what needs
        // the reader, so it is absent when nothing does.
        var available = checks.Where(check => check.Status != ReadinessStatus.Unknown).ToArray();
        return available.Length == 0
            ? null
            : string.Join(" · ", available.Select(check =>
                Localized("NowReadiness." + check.Id, ReadinessLabel(check.Id)) + ": "
                + (check.Status == ReadinessStatus.Attention
                    ? Localized("NowReadinessStatus.Attention", "needs attention")
                    : Localized("NowReadinessStatus.Reported", "ready"))));
    }

    private static string ReadinessLabel(string id) => id switch
    {
        "battery" => "Battery",
        "fuel" => "Fuel",
        "locks" => "Locks",
        "openings" => "Openings",
        "health" => "Vehicle health",
        _ => id
    };

    /// <summary>Only a proved alarm or a low battery is an attention fact; the rest stay unknown.</summary>
    private string? AttentionTextOf(TraySignals signals, IReadOnlyList<ReadinessCheck> checks)
    {
        var parts = new List<string>();
        if (signals.AlarmTriggered)
        {
            parts.Add(Localized("NowAttentionAlarm", "Alarm triggered"));
        }

        if (checks.Any(check => check.Id == "battery" && check.Status == ReadinessStatus.Attention))
        {
            parts.Add(Localized("NowAttentionBattery", "Battery is low"));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>Age in words from a fetched or issued instant; an absent instant is not reported.</summary>
    private string AgePhrase(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } instant)
        {
            return Localized("NowAgeNotReported", "Not reported");
        }

        var age = now - instant;
        if (age < TimeSpan.FromSeconds(45))
        {
            return Localized("NowAgeJustNow", "just now");
        }

        if (age < TimeSpan.FromHours(1))
        {
            return Localized("NowAgeMinutes", "{0} min ago", Math.Max(1, (int)age.TotalMinutes));
        }

        if (age < TimeSpan.FromDays(1))
        {
            return Localized("NowAgeHours", "{0} h ago", (int)age.TotalHours);
        }

        return Localized("NowAgeDays", "{0} d ago", (int)age.TotalDays);
    }

    /// <summary>
    /// The checked age comes from the fetch; no separate vehicle report instant is carried by the
    /// Windows reading, so the reported age is explicitly not reported rather than guessed.
    /// </summary>
    private string FreshnessOf(ReadingSnapshot? reading, DateTimeOffset at)
    {
        if (reading is not { } current)
        {
            return Localized("NowFreshnessUnavailable", "No readings checked");
        }

        var checkedAge = AgePhrase(current.FetchedAt, at);
        return Number(current, "reportedAtUnixSeconds") is { } seconds
            ? Localized("NowFreshnessPattern", "Checked {0} · Reported {1}",
                checkedAge, AgePhrase(DateTimeOffset.FromUnixTimeSeconds((long)seconds), at))
            : Localized("NowFreshnessChecked", "Checked {0}", checkedAge);
    }

    /// <summary>Per-control detail lines come only from reported readings and capabilities.</summary>
    private Dictionary<NowQuickControl, NowControlDetail> ControlDetailsOf(
        int? target, double? currentLimit, double? minutes,
        DomainChargingState charging, IReadOnlySet<NowCapability> capabilities)
    {
        var details = new Dictionary<NowQuickControl, NowControlDetail>();
        if (charging.IsActivelyCharging())
        {
            details[NowQuickControl.Charging] = new NowControlDetail(
                minutes is { } remaining && remaining >= 0
                    ? Localized("NowMinutesRemaining", "{0} min remaining", (int)Math.Ceiling(remaining))
                    : null,
                IsActive: true);
        }

        if (target is { } percent && capabilities.Contains(NowCapability.ChargeTarget))
        {
            details[NowQuickControl.ChargeLimit] = new NowControlDetail(
                Localized("NowChargeLimitDetail", "{0}% target", percent), CanEditLimit: true);
        }

        if (currentLimit is { } amps && capabilities.Contains(NowCapability.ChargingCurrentLimit))
        {
            details[NowQuickControl.CurrentLimit] = new NowControlDetail(
                FormattableString.Invariant($"{amps:0.#} A"), CanEditLimit: true);
        }

        return details;
    }

    private static DomainChargerConnection ConnectionOf(ReadingSnapshot? reading)
    {
        // ReadingSnapshot is a struct: the pattern also unwraps Nullable<T> for flow analysis.
        if (reading is not { } snapshot)
        {
            return DomainChargerConnection.Unknown;
        }

        if (Number(snapshot, NowTelemetry.ChargerConnection) is { } reported
            && reported is >= 0 and <= 3 && reported == Math.Truncate(reported))
        {
            return (DomainChargerConnection)(int)reported;
        }

        foreach (var key in new[] { TraySignals.PluggedInKey, "isPluggedIn" })
        {
            if (NowTelemetry.Flag(snapshot, key) is { } connected)
            {
                return connected ? DomainChargerConnection.Connected : DomainChargerConnection.Disconnected;
            }
        }

        return DomainChargerConnection.Unknown;
    }

    /// <summary>
    /// A departure verdict is computed only when a saved schedule supplies a real departure time.
    /// Without one, no assessment is invented from a charge target or a price.
    /// </summary>
    private DepartureAssessment? DepartureOf(
        IReadOnlyList<PlanSchedule>? schedules, DateTimeOffset now, double? battery, int? target,
        double? power, double? minutes, bool isCached, ReadingSnapshot? reading)
    {
        if (NextDepartureOf(schedules, now) is not { } when)
        {
            return null;
        }

        return VehicleReadiness.AssessDeparture(new DepartureAssessmentInputs(
            now, when, battery, target, isCached, reading?.FetchedAt, reading?.FetchedAt,
            VehicleReadouts.ChargingStateOf(reading),
            ConnectionOf(reading),
            power is { } watts ? (int)Math.Round(watts) : null,
            minutes is { } remaining ? (int)Math.Round(remaining) : null,
            null, null));
    }

    /// <summary>
    /// The reusable planner card is mounted even without a price provider, but it reports the
    /// missing prices instead of inventing a cheap window or a saving.
    /// </summary>
    private ChargingPlannerViewModel PlannerViewModelOf(
        PlanFigures? figures, IReadOnlyList<PlanSchedule>? schedules, bool summary = false,
        bool showOpenInPlan = true)
    {
        var start = figures?.CheapestWindowStart?.Value;
        var end = figures?.CheapestWindowEnd?.Value;
        var hasPlan = start is not null && end is not null;
        var chart = figures?.PriceChart;
        var hasPriceBars = chart is { Bars.Count: > 0 };
        var displayFormat = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var planningZone = chart?.TimeZone ?? displayFormat.HomeZone;
        var planningSource = figures?.PriceNow?.Source;
        if (planningSource == "Tibber")
        {
            var homeId = TryGetPreference(TibberHomeId, string.Empty);
            planningSource = tibberHomes.FirstOrDefault(home => home.Id == homeId)?.PriceArea
                ?? planningSource;
        }

        var planningNow = chart is { } outlook
            ? outlook.Origin.AddHours(outlook.NowHour)
            : DateTimeOffset.UtcNow;
        var windowText = start is { } from && end is { } to
            ? FormatPlannerTime(from, planningZone, displayFormat.EffectiveClock)
                + "–"
                + FormatPlannerTime(to, planningZone, displayFormat.EffectiveClock)
            : string.Empty;
        var dayLabel = hasPlan
            ? PlannerDayLabel(start!.Value, end!.Value, planningNow, planningZone)
            : string.Empty;
        var priceUnit = figures?.PriceUnit ?? "kr";
        string Price(double value) => string.Format(CultureInfo.CurrentCulture, "{0:0.00} {1}", value, priceUnit);
        var details = new List<string>();
        if (!summary && figures?.ChargerPowerKw is { Value: { } chargingPower } power)
        {
            details.Add($"{power.Source} · {FormatPower(chargingPower * 1000)}");
        }
        if (figures?.UsesModelCapacity == true)
        {
            details.Add(Localized("NowPlannerModelCapacity", "Estimated using the model’s battery capacity"));
        }
        return new ChargingPlannerViewModel
        {
            HasPlan = hasPlan,
            IsEmpty = !hasPlan && !hasPriceBars && figures?.PriceNow?.Value is null,
            PricePerUnit = $"{priceUnit}/kWh",
            ChartClockCycle = displayFormat.EffectiveClock,
            PlanningZoneText = chart is null
                ? string.Empty
                : Localized(
                    "NowPlannerPlanningTime",
                    "Planning times: {0} · {1}",
                    planningSource ?? planningZone.Id,
                    planningZone.Id),
            CurrentOnlyText = !hasPlan && figures?.PriceNow?.Value is { } current
                ? Localized("NowPriceOnly", "Current price {0}", Price(current) + "/kWh") : string.Empty,
            Status = figures?.Notice switch
            {
                PlanPlannerNotice.ChargeLongerThanOutlook => ChargingPlannerStatus.LongerThanOutlook,
                PlanPlannerNotice.PricesArriveLater => ChargingPlannerStatus.TomorrowNotPublished,
                _ => figures?.PriceNow?.Value is null
                    ? hasPriceBars
                        ? ChargingPlannerStatus.CurrentPriceUnavailable
                        : ChargingPlannerStatus.NoPrices
                    : ChargingPlannerStatus.None
            },
            WindowText = windowText,
            WindowAutomationName = hasPlan
                ? Localized("NowPlannerCheapestWindow", "Cheapest window {0}", dayLabel.Length > 0
                    ? $"{dayLabel}, {windowText}" : windowText)
                : string.Empty,
            DayLabelText = dayLabel,
            HasDayLabel = dayLabel.Length > 0,
            PlannedAverageText = figures?.PlannedAveragePrice?.Value is { } average
                ? average.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty,
            PlannedAverageAutomationName = figures?.PlannedAveragePrice?.Value is { } planned
                ? Localized("NowPlannerPlannedAverage", "Planned average {0}", Price(planned) + "/kWh")
                : string.Empty,
            CurrentPriceText = figures?.PriceNow?.Value is { } price
                ? price.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty,
            CurrentPriceAutomationName = figures?.PriceNow?.Value is { } currentForName
                ? Localized("NowPlannerCurrentPrice", "Now {0}", Price(currentForName) + "/kWh")
                : string.Empty,
            ShowSourceRow = !summary && (figures?.PriceNow is not null || hasPriceBars),
            PriceSourceText = figures?.PriceNow?.Source ?? string.Empty,
            PriceSourceAutomationName = figures?.PriceNow is { Source: { Length: > 0 } source }
                ? Localized("NowPlannerPriceSource", "Prices from {0}", source)
                : string.Empty,
            PriceChart = summary ? null : chart,
            EstimatedCostText = figures?.EstimatedCost is { } cost ? Price(cost) : string.Empty,
            EstimatedCostAutomationName = figures?.EstimatedCost is { } estimated
                ? Localized("NowPlannerEstimatedCost", "Estimated cost {0}", Price(estimated))
                : string.Empty,
            HasSavings = !summary && figures?.EstimatedSavings is > 0,
            SavingsLineText = figures?.EstimatedSavings is > 0 and { } savings
                ? Localized("NowPlannerSavings", "Estimated savings {0}", Price(savings)) : string.Empty,
            HasDetailLine = hasPlan && details.Count > 0,
            DetailLineText = string.Join(" · ", details),
            IsWindowLive = start is { } liveStart && end is { } liveEnd
                && planningNow >= liveStart && planningNow < liveEnd,
            HasOwnSchedules = schedules is { Count: > 0 },
            ShowOpenInPlan = showOpenInPlan
        };
    }

    private static string FormatPlannerTime(
        DateTimeOffset value, TimeZoneInfo planningZone, ClockCycle clock) =>
        TimeZoneInfo.ConvertTime(value, planningZone).ToString(
            clock == ClockCycle.TwelveHour ? "hh:mm tt" : "HH:mm",
            CultureInfo.InvariantCulture);

    private string PlannerDayLabel(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset now, TimeZoneInfo planningZone)
    {
        var startDate = TimeZoneInfo.ConvertTime(start, planningZone).Date;
        var endDate = TimeZoneInfo.ConvertTime(end, planningZone).Date;
        var today = TimeZoneInfo.ConvertTime(now, planningZone).Date;
        string Day(DateTime date)
        {
            if (date == today)
            {
                return Localized("PlanDayToday", "Today");
            }

            if (date == today.AddDays(1))
            {
                return Localized("PlanDayTomorrow", "Tomorrow");
            }

            return date.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        }

        return startDate == endDate ? Day(startDate) : Day(startDate) + "–" + Day(endDate);
    }

    /// <summary>
    /// One pending receipt at most; a record only says it was issued. Delivery, confirmation and
    /// undo are left to the host's command authority, never inferred here.
    /// </summary>
    private CommandReceiptViewModel? ReceiptViewModelOf(
        IReadOnlyList<CommandReceiptRecord> pending, DateTimeOffset at)
    {
        if (pending.Count == 0)
        {
            return null;
        }

        var receipt = pending[0];
        return new CommandReceiptViewModel
        {
            ReceiptId = receipt.ReceiptId,
            Status = receipt.State == CommandReceiptStatus.Confirmed
                ? CommandReceiptState.Confirmed
                : receipt.OutcomeUncertain ? CommandReceiptState.Uncertain : CommandReceiptState.Delivered,
            CommandTitleText = receipt.Command.ToString(),
            DetailText = Localized("NowReceiptIssued", "Issued {0}", AgePhrase(receipt.IssuedAt, at)),
            CanVerify = receipt.State == CommandReceiptStatus.Pending,
            CanRetry = false,
            ShowUndo = false
        };
    }

    /// <summary>
    /// An account exists when a car is selected, a completed sign-in happened this run, or the
    /// coordinator can restore the default account of either provider. Nothing here reads a token.
    /// </summary>
    private bool IsSignedIn()
    {
        if (session?.SelectedScope() is not null || accountPresent || signIn is null)
        {
            return session?.SelectedScope() is not null || accountPresent;
        }

        return signIn.CanRestoreSession(ProviderRegistry.PolestarProviderName, "default")
            || signIn.CanRestoreSession(ProviderRegistry.VolvoProviderName, "default");
    }

    /// <summary>
    /// Domain defaults plus the remote-control opt-in the reader granted. A preset saved on a
    /// different machine cannot enable commands here without its own consent preference.
    /// </summary>
    private IReadOnlySet<string> EnabledFeaturesOf()
    {
        var enabled = new HashSet<string>(
            preferences?.Get(PreferenceKeys.EnabledDataFeatures)
                ?? PreferenceKeys.EnabledDataFeatures.Default, StringComparer.Ordinal);
        if (preferences?.Get(PreferenceKeys.RemoteControlsConsent) is true)
        {
            foreach (var feature in AppFeatures.Remote)
            {
                enabled.Add(AppFeatures.Id(feature));
            }
        }

        return enabled;
    }

    private string ErrorOf(SessionRefreshResult result)
    {
        if (!result.Selected)
        {
            return string.Empty;
        }

        return result.Status switch
        {
            RefreshStatus.Failed => Localized("NowRefreshFailed",
                "The vehicle could not be reached. No new readings were shown."),
            RefreshStatus.Cancelled => Localized("NowRefreshCancelled",
                "The refresh was cancelled. Readings were not changed."),
            _ => string.Empty
        };
    }

    private static string SourceOf(string? provider) => provider switch
    {
        ProviderRegistry.PolestarProviderName => "Polestar",
        ProviderRegistry.VolvoProviderName => "Volvo",
        _ => "vehicle"
    };

    private PlanFigures? FiguresOf(
        ReadingSnapshot? reading, string source, double? battery, int? targetValue,
        DateTimeOffset now, TripHistoryScope? scope, bool stale)
    {
        if (reading is null)
        {
            return null;
        }

        var target = Number(reading, VolvoProvider.TargetChargeLevelKey);
        var amps = Number(reading, VolvoProvider.ChargingCurrentLimitKey);
        var figures = new PlanFigures(
            ChargeTargetPercent: target is { } percent ? new PlanReading(percent, source) : null,
            ChargeCurrentAmps: amps is { } current ? new PlanReading(current, source) : null,
            ClimateTemperatureCelsius: Number(reading, NowTelemetry.ClimateRequestedTemperature) is { } degrees
                ? new PlanReading(degrees, source) : null,
            DriverSeatHeatingLevel: HeatingLevelOf(reading, NowTelemetry.DriverSeatHeating),
            SteeringWheelHeatingLevel: HeatingLevelOf(reading, NowTelemetry.SteeringWheelHeating));
        return ApplyPlannerPrices(figures, reading, battery, targetValue, now,
            providers?.Fleet.Selected is { } vehicle && vehicle.Scope == scope ? vehicle : null, stale);
    }

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number) ? number : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool Bool(JsonElement element, string name, bool fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : fallback;

    private static DateTimeOffset? Instant(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var at) ? at : null;

    private (VehicleSpecifications? Specifications, FactoryBuild? Build,
        IReadOnlySet<SpecificationCategory> Supported) SpecificationsOf(
        SessionRefreshResult result, string source)
    {
        if (result.Scope is not { } scope || result.Reading?.Snapshot is not { } reading)
        {
            return (null, null, new HashSet<SpecificationCategory>());
        }

        var observed = new Dictionary<SpecificationCategory, SpecificationObservation>();
        var providerSource = source == "Polestar" ? SpecificationSource.PolestarGraphQL
            : source == "Volvo" ? SpecificationSource.VolvoCloud : SpecificationSource.Unknown;

        void Observe(SpecificationCategory category) => observed.TryAdd(category,
            new SpecificationObservation(reading.FetchedAt,
                Source: providerSource, IsCached: result.IsCached));

        if (Number(reading, VolvoProvider.BatteryChargeLevelKey) is not null
            || Number(reading, VolvoProvider.ElectricRangeKey) is not null)
        {
            Observe(SpecificationCategory.Powertrain);
        }

        if (Number(reading, VolvoProvider.FuelLevelKey) is not null)
        {
            Observe(SpecificationCategory.Fluids);
        }

        if (Number(reading, VolvoProvider.OdometerKey) is not null)
        {
            Observe(SpecificationCategory.Identity);
        }

        if (NowTelemetry.Openings.Any(key => NowTelemetry.Opening(reading, key) != DomainOpeningState.Unknown))
        {
            Observe(SpecificationCategory.Openings);
        }

        if (NowTelemetry.Wheels.Any(wheel => TyreValue(reading, wheel) is not null))
        {
            Observe(SpecificationCategory.Tyres);
        }

        if (Number(reading, "latitude") is not null && Number(reading, "longitude") is not null)
        {
            Observe(SpecificationCategory.Parking);
        }

        if (Number(reading, "daysToService") is not null
            || Number(reading, "distanceToServiceKm") is not null)
        {
            Observe(SpecificationCategory.Service);
        }

        var carData = CarDataOf(scope);
        foreach (var category in CategoriesWith(carData, reading))
        {
            Observe(category);
        }

        // The fetch instant is always reported by a reading that exists.
        Observe(SpecificationCategory.TimestampDetails);

        var specifications = new VehicleSpecifications(
            scope.Vin, reading.FetchedAt, observed,
            VehicleReportedAt: reading.FetchedAt, IsCached: result.IsCached);
        // The discovered car carries what the provider says about it as built.
        var build = providers?.Fleet.Selected is { } selected && selected.Scope == scope
            ? selected.Build ?? new FactoryBuild(scope.Vin, ModelName: selected.Label)
            : new FactoryBuild(scope.Vin);
        return (specifications, WithEquipment(build, carData),
            new HashSet<SpecificationCategory>(observed.Keys));
    }

    private static double? Number(JsonElement values, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (values.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number)
                && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static double? Number(ReadingSnapshot? reading, params string[] keys)
    {
        if (reading is not { } snapshot)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (snapshot.Values.TryGetValue(key, out var value)
                && value is { } number && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static int? Target(ReadingSnapshot? reading) =>
        Number(reading, VolvoProvider.TargetChargeLevelKey) is { } value
            ? (int)Math.Clamp(Math.Round(value), 0, 100) : null;

    private static string? Text(ReadingSnapshot? reading, string key, string unit) =>
        Number(reading, key) is { } value ? FormattableString.Invariant($"{value:0.#} {unit}") : null;

    private static string FormatPower(double watts) =>
        watts >= 1000d
            ? FormattableString.Invariant($"{watts / 1000d:0.0} kW")
            : FormattableString.Invariant($"{Math.Round(watts):0} W");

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

    /// <summary>
    /// Posts a banner only for a real state change the reader needs to know about. A successful
    /// refresh with no warning posts nothing; every draft uses the scoped VIN and no reading value.
    /// The notification policy decides whether the OS is actually asked.
    /// </summary>
    private void PublishRefreshNotice(SessionRefreshResult result)
    {
        if (notifications is null || result.Scope is null)
        {
            return;
        }

        PublishReadingChanges(result, notifications);
        // A successful, non-offline refresh ends any earlier offline episode for this car (BUG-33).
        if (!result.IsOffline)
        {
            notifications.MarkOnline(result.Scope.Vin);
        }

        var (kind, title, body, urgent) = result.IsOffline
            ? (NotificationKind.StaleTelemetry, "Vehicle unavailable",
               "The vehicle's readings are temporarily unavailable.", false)
            : result.Tray.AlarmTriggered
                ? (NotificationKind.VehicleWarning, "Vehicle warning",
                   "The vehicle reported a warning.", true)
                : ((NotificationKind?)null, string.Empty, string.Empty, false);
        if (kind is null)
        {
            return;
        }

        TryRun("notification", () => notifications.Publish(
            new NotificationDraft(kind.Value, title, body, urgent, result.Scope.Vin)));
    }

    /// <summary>Compares this fresh reading with the previous one for the same car.</summary>
    private void PublishReadingChanges(SessionRefreshResult result, NativeNotificationPublisher publisher)
    {
        // The reader's saved threshold, not an assumption baked into the notice rules.
        var lowBatteryThreshold = LowBatteryLimit();
        if (result.Scope is not { } scope || result.Reading?.Snapshot is not { } reading
            || result.IsCached || result.IsOffline)
        {
            return;
        }

        ReadingSnapshot? previous = lastReadingByVin.TryGetValue(scope.Vin, out var prior) ? prior : null;
        lastReadingByVin[scope.Vin] = reading;
        var privateDetails = preferences?.Get(PreferenceKeys.PrivateNotificationDetails) ?? true;
        foreach (var draft in VehicleNotificationRules.Evaluate(
            previous, reading, scope.Vin, lowBatteryThreshold, privateDetails))
        {
            TryRun("notification", () => publisher.Publish(draft));
        }
    }

    private void OnRefreshRequested()
    {
        // A real refresh goes through the session host: selection -> provider read -> guarded
        // recorder -> tray projection. With no selected car the host fails closed and no data is
        // invented. The host event lets other observers react without owning the pipeline.
        // The schedule keeps one attempt in flight. Without it, or while it holds back because the
        // network is reported down, a manual request still tries once so the failure is shown.
        if (schedule is { IsSleeping: false, IsNetworkAvailable: true } scheduled)
        {
            scheduled.RequestRefresh();
        }
        else if (session is { } active)
        {
            _ = RefreshAndPresentAsync(active);
        }

        RefreshRequested?.Invoke();
    }

    internal void ShowExpanded()
    {
        if (window is { } main)
        {
            panelController?.OpenExpanded();
            main.ShowExpanded();
            return;
        }

        recoveryWindow?.Activate();
    }

    private void ShowExpandedSurface()
    {
        compactPanel?.HidePanel();
        window?.ShowExpanded();
    }

    private void HideExpandedSurface()
    {
        taskbarProgress?.Clear();
        window?.HideForPanel();
    }

    private static ShellRect DesktopWorkArea(DisplayArea display)
    {
        var workArea = display.WorkArea;
        var outerBounds = display.OuterBounds;
        return new ShellRect(
            outerBounds.X + workArea.X, outerBounds.Y + workArea.Y, workArea.Width, workArea.Height);
    }

    private void Quit()
    {
        Enqueue(() =>
        {
            StopRefreshSchedule();
            keepAwakeTimer?.Stop();
            keepAwakeTimer = null;
            keepAwake?.Dispose();
            keepAwake = null;
            taskbarProgress?.Clear();
            taskbarProgress?.Dispose();
            taskbarProgress = null;
            powerWatcher?.Dispose();
            powerWatcher = null;
            panelController?.Close();
            compactPanel?.HidePanel();
            window?.CloseForQuit();
            Application.Current.Exit();
        });
    }

    private void ShowRecoveryWindow()
    {
        if (window is not null || recoveryWindow is not null)
        {
            return;
        }

        try
        {
            var retry = new Button { Content = Localized("WelcomeRetryButton.Content", "Retry") };
            var quit = new Button { Content = Localized("QuitHisingen", "Quit Hisingen") };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            buttons.Children.Add(retry);
            buttons.Children.Add(quit);
            var content = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
            content.Children.Add(new TextBlock
            {
                Text = Localized("RecoveryWindowMessage", "Hisingen could not open its window. Try again or quit the app."),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(buttons);
            var fallback = new Window { Title = "Hisingen", Content = content };
            recoveryWindow = fallback;
            retry.Click += (_, _) =>
            {
                recoveryWindow = null;
                fallback.Close();
                CreateWindow();
            };
            quit.Click += (_, _) => Quit();
            fallback.Closed += (_, _) =>
            {
                if (ReferenceEquals(recoveryWindow, fallback))
                {
                    recoveryWindow = null;
                    Quit();
                }
            };
            fallback.Activate();
        }
        catch (Exception exception)
        {
            StartupLog.Write("recovery-window", exception);
        }
    }

    // Mirrors the stored remote-control consent into the command authority. A missing or unreadable
    // preference reads as not granted, so remote commands stay denied.
    /// <summary>The live Polestar sender, or null (every command refused) without a provider.</summary>
    private IProviderCommandSink? PolestarCommands()
    {
        if (polestarProvider is not { } provider)
        {
            return null;
        }

        if (polestarCommandClient is not { } client)
        {
            return null;
        }

        return new PolestarLiveCommandSink(client,
            (account, needsCommandClient, token) =>
                provider.CommandTokensAsync(account, needsCommandClient, token));
    }

    private static readonly IReadOnlySet<CommandCase> NoPolestarCapabilities = new HashSet<CommandCase>();

    private IReadOnlySet<CommandCase> PolestarCapabilitiesFor(TripHistoryScope scope) =>
        polestarCommandCapabilities is { } cached && cached.CanUseFor(scope, DateTimeOffset.UtcNow)
            ? cached.Profile.Supported : NoPolestarCapabilities;

    private IReadOnlySet<CommandCase> CommandCapabilitiesFor(TripHistoryScope scope) =>
        scope.Provider == PolestarProvider.ProviderName
            ? PolestarCapabilitiesFor(scope)
            : volvoCommandCapabilities is { } cached && cached.IsCurrent(scope, DateTimeOffset.UtcNow)
                ? cached.Commands : NoPolestarCapabilities;

    private async Task<bool> RefreshPolestarCommandCapabilitiesAsync(TripHistoryScope scope, CancellationToken token)
    {
        try
        {
            if (scope.Provider != PolestarProvider.ProviderName || session?.SelectedScope() != scope
                || polestarProvider is not { } provider || polestarCommandClient is not { } client
                || !TryGetPreference(PreferenceKeys.RemoteControlsConsent, false)
                || !provider.HasCommandGrant(scope.AccountId)
                || (polestarCommandCapabilities is { } cached && cached.Scope == scope
                    && !cached.IsRefreshDue(DateTimeOffset.UtcNow)))
            {
                return false;
            }

            var tokens = await provider.CommandTokensAsync(scope.AccountId, true, token).ConfigureAwait(false);
            var profile = await client.ReadCommandProfileAsync(
                    scope.Vin, tokens.AccessToken, tokens.CommandToken, token)
                .ConfigureAwait(false);
            if (!token.IsCancellationRequested && session?.SelectedScope() == scope)
            {
                polestarCommandCapabilities = new(scope, DateTimeOffset.UtcNow, profile);
                polestarCapabilityFailure = null;
                return true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested && session?.SelectedScope() == scope)
            {
                polestarCapabilityFailure = scope;
                if (exception is not (HttpRequestException or IOException or TimeoutException
                    or PolestarCommandProfileUnavailableException or CommandOutcomeUnknownException))
                {
                    polestarCommandCapabilities = null;
                }
            }

            StartupLog.Write("polestar-command-capabilities", exception);
            return true;
        }

        return false;
    }

    private void SyncRemoteCommandCapabilities(bool consent)
    {
        if (commands is null)
        {
            return;
        }

        if (session?.SelectedScope() is not { } scope)
        {
            commands.ClearSelection();
            return;
        }

        try
        {
            commands.Select(scope.Provider, scope.AccountId, scope.Vin);
            var authorized = consent
                && scope.Provider == ProviderRegistry.PolestarProviderName
                && polestarProvider?.HasCommandGrant(scope.AccountId) == true;
            var supported = consent && (authorized || scope.Provider == ProviderRegistry.VolvoProviderName)
                ? CommandCapabilitiesFor(scope) : NoPolestarCapabilities;
            commands.SetCapabilities(scope, supported.Select(command => command.ToString()));
        }
        catch (Exception exception)
        {
            commands.SetCapabilities(scope, Array.Empty<string>());
            StartupLog.Write("remote-capabilities", exception);
        }
    }

    private void SyncRemoteCommandConsent()
    {
        if (commands is null)
        {
            return;
        }

        bool granted;
        try
        {
            granted = preferences?.Get(PreferenceKeys.RemoteControlsConsent) ?? false;
        }
        catch (Exception exception)
        {
            StartupLog.Write("remote-consent", exception);
            granted = false;
        }

        commands.SetOptIn(CommandAuthority.RemoteCommandsFeature, granted);
        foreach (var feature in AppFeatures.Remote)
        {
            commands.SetOptIn(AppFeatures.Id(feature), granted);
        }

        SyncRemoteCommandCapabilities(granted);
    }

    // Without a preference store the stricter setting applies.
    private bool RequireOwnerForEveryCommand() =>
        preferences?.Get(PreferenceKeys.RequireBiometricsForRemoteControls) ?? true;

    // Called on the UI thread by the hidden window when Windows suspends.
    private void OnSystemSuspend() => TryRun("suspend", () =>
    {
        schedule?.Suspend();
        lifecycle?.Suspend();
        SetDisplaySleeping(true);
        keepAwake?.Release();
    });

    // Called on the UI thread by the hidden window: system resume or a session unlock.
    private void OnSystemResume() => TryRun("resume", () =>
    {
        lifecycle?.Resume();
        schedule?.Resume();
        SetDisplaySleeping(powerWatcher?.DisplaySleeping == true);
        UpdateKeepAwake();
    });

    private void SetDisplaySleeping(bool sleeping)
    {
        panelController?.SetDisplaySleeping(sleeping);
        window?.Tray?.SetDisplaySleeping(sleeping);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (currentInstance is { } current)
        {
            current.Activated -= OnAppActivated;
            currentInstance = null;
        }

        TryRun("schedule-dispose", StopRefreshSchedule);
        TryRun("keep-awake-dispose", () =>
        {
            keepAwakeTimer?.Stop();
            keepAwakeTimer = null;
            keepAwake?.Dispose();
            keepAwake = null;
        });
        TryRun("taskbar-progress-dispose", () =>
        {
            taskbarProgress?.Dispose();
            taskbarProgress = null;
        });
        TryRun("notifications-dispose", () => notifications?.Dispose());
        TryRun(Identifier("cli-host-stop", "CLI host stop"), () => cliCommandHost?.Dispose());
        cliCommandHost = null;
        TryRun(
            Identifier("protocol-dispose", "protocol dispose"),
            () => protocolRegistration?.Dispose());
        TryRun("animation-events-dispose", () =>
        {
            if (animationSettings is { } settings)
            {
                settings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
                animationSettings = null;
            }
        });
        compactPanel?.HidePanel();
        panelController = null;
        shell = null;
    }

    private static async Task ObserveStartupRestoreAsync(Task restore, string stage)
    {
        try
        {
            await restore.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            StartupLog.Write(stage, exception);
        }
    }

    /// <summary>
    /// A hidden top-level window on the UI thread that receives WM_POWERBROADCAST (system suspend and
    /// resume) and WM_WTSSESSION_CHANGE (session lock and unlock). It needs no package reference and
    /// is created on the UI thread, so its callbacks already run there.
    /// </summary>
    private sealed class SystemPowerWatcher : IDisposable
    {
        private const string ClassName = "Hisingen.SystemPowerWatcher";
        private const uint WmPowerBroadcast = 0x0218;
        private const uint WmWtsSessionChange = 0x02B1;
        private const long PbtApmSuspend = 0x0004;
        private const long PbtApmResumeSuspend = 0x0007;
        private const long PbtApmResumeAutomatic = 0x0012;
        private const long PbtPowerSettingChange = 0x8013;
        private const long WtsSessionUnlock = 0x8;
        private static readonly Guid SessionDisplayStatus = new(0x2b84c20e, 0xad23, 0x4ddf,
            0x93, 0xdb, 0x05, 0xff, 0xbd, 0x7e, 0xfc, 0xa5);
        private const uint WsPopup = 0x80000000;
        private const int NotifyForThisSession = 0;
        private const int ErrorClassAlreadyExists = 1410;

        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint Size;
            public uint Style;
            public IntPtr WindowProcedure;
            public int ClassExtra;
            public int WindowExtra;
            public IntPtr Instance;
            public IntPtr Icon;
            public IntPtr Cursor;
            public IntPtr Background;
            public string? MenuName;
            public string ClassName;
            public IntPtr SmallIcon;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WindowClass windowClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? moduleName);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hwnd, int flags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, in Guid setting, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        // Keeps the native callback alive for the life of the window.
        private readonly WindowProc procedure;
        private readonly Action onSuspend;
        private readonly Action onResume;
        private readonly Action<bool> onDisplaySleeping;
        private IntPtr hwnd;
        private IntPtr displayRegistration;

        public bool DisplaySleeping { get; private set; }

        private SystemPowerWatcher(Action onSuspend, Action onResume, Action<bool> onDisplaySleeping)
        {
            this.onSuspend = onSuspend;
            this.onResume = onResume;
            this.onDisplaySleeping = onDisplaySleeping;
            procedure = WindowMessage;
        }

        /// <summary>Returns null, with the failure logged, when the window cannot be created.</summary>
        public static SystemPowerWatcher? TryCreate(Action onSuspend, Action onResume, Action<bool> onDisplaySleeping)
        {
            var watcher = new SystemPowerWatcher(onSuspend, onResume, onDisplaySleeping);
            try
            {
                watcher.Create();
                return watcher;
            }
            catch (Exception exception)
            {
                StartupLog.Write("power-watcher", exception);
                watcher.Dispose();
                return null;
            }
        }

        private void Create()
        {
            var instance = GetModuleHandle(null);
            var windowClass = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                WindowProcedure = Marshal.GetFunctionPointerForDelegate(procedure),
                Instance = instance,
                ClassName = ClassName
            };
            if (RegisterClassEx(ref windowClass) == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            hwnd = CreateWindowEx(0, ClassName, ClassName, WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            if (!WTSRegisterSessionNotification(hwnd, NotifyForThisSession))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            displayRegistration = RegisterPowerSettingNotification(hwnd, in SessionDisplayStatus, 0);
            if (displayRegistration == IntPtr.Zero)
            {
                StartupLog.Write("display-power", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
        }

        private IntPtr WindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (message == WmPowerBroadcast)
                {
                    var mode = wParam.ToInt64();
                    if (mode == PbtApmSuspend)
                    {
                        onSuspend();
                    }
                    else if (mode is PbtApmResumeAutomatic or PbtApmResumeSuspend)
                    {
                        onResume();
                    }
                    else if (mode == PbtPowerSettingChange && lParam != IntPtr.Zero
                        && Marshal.PtrToStructure<Guid>(lParam) == SessionDisplayStatus
                        && Marshal.ReadInt32(lParam, 16) >= sizeof(uint))
                    {
                        DisplaySleeping = Marshal.ReadInt32(lParam, 20) == 0;
                        onDisplaySleeping(DisplaySleeping);
                    }

                    return new IntPtr(1);
                }

                if (message == WmWtsSessionChange)
                {
                    var reason = wParam.ToInt64();
                    if (reason == WtsSessionUnlock)
                    {
                        onResume();
                    }

                    return IntPtr.Zero;
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("power-event", exception);
            }

            return DefWindowProc(window, message, wParam, lParam);
        }

        public void Dispose()
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (displayRegistration != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(displayRegistration);
                displayRegistration = IntPtr.Zero;
            }

            WTSUnRegisterSessionNotification(hwnd);
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }
    }
}

/// <summary>What the Log page may read from the real stores for one car.</summary>
internal sealed record ShellHistoryData(
    IReadOnlyList<TelemetrySample> Samples,
    IReadOnlyList<DetectedTrip> Trips,
    IReadOnlyList<HistoryChargingSession> Sessions,
    string? ReadError,
    IReadOnlyList<LogSessionDetail>? SessionDetails = null,
    IReadOnlyList<OdometerSample>? OdometerSamples = null,
    IReadOnlyList<LogMeterReading>? BatteryHealthReadings = null);

/// <summary>The stored shell sizing preferences the host applies to its window and panel.</summary>
public sealed record ShellLayoutPreset(string PanelSize, string ContentDensity);

/// <summary>The account context passed to the one-time setup pass; no credential is included.</summary>
public sealed record SetupPassLaunch(string Provider, string AccountLabel);

/// <summary>
/// The host's single per-refresh projection. Read surfaces only apply it; they never fetch,
/// interpret a missing key or fall back to a zero. Every nullable member means not reported.
/// </summary>
internal sealed record ShellSnapshot(
    SessionRefreshResult Result,
    NowVehicleSnapshot Now,
    TrayStatusInputs Tray,
    TrayMenuInputs TrayMenu,
    CompactReadouts Compact,
    FactoryBuild? Build,
    VehicleSpecifications? Specifications,
    IReadOnlySet<SpecificationCategory> Supported,
    PlanFigures? Figures,
    IReadOnlyList<PlanSchedule>? Schedules,
    ShellHistoryData History,
    bool SignedIn,
    IReadOnlySet<string> EnabledFeatures,
    string? Notice,
    DepartureAssessment? Readiness = null,
    ChargingPlannerViewModel? Planner = null,
    HomeChargerViewModel? HomeCharger = null,
    CommandReceiptViewModel? Receipt = null,
    Uri? VehicleImage = null,
    Views.Car.CarInfoDetails? CarDetails = null)
{
    public bool Selected => Result.Selected;
}
