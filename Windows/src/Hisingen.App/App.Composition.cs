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

public sealed partial class App
{
    private void InitializeSubsystems()
    {
        ConfigureApiLogging();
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
            TryRun("legacy-preferences", () =>
            {
                var legacy = preferences.Get(LegacyNowControlsKey);
                if (!string.IsNullOrWhiteSpace(legacy)
                    && preferences.Get(NowControlsKey) == NowQuickControls.Serialize(NowQuickControls.Defaults))
                {
                    preferences.Set(NowControlsKey, legacy);
                }
            });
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
                var storedClient = ProviderClientCredentialsStore.Read(
                    credentials, ProviderRegistry.PolestarProviderName);
                var options = PolestarLiveOptions.FromEnvironment();
                if (storedClient is not null)
                {
                    options = options with
                    {
                        ClientId = storedClient.ClientId,
                        ClientSecret = storedClient.ClientSecret
                    };
                }

                var transport = new PolestarHttpTransport(ApiHttpClients, options);
                var readLifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.FromMinutes(1)));
                polestarCommandClient = new PolestarCommandClient(PolestarCommandClient.CreateHttpClient(
                    apiHttpFactory ?? TypedHttpClientFactory.Default));
                // The daily portal budget survives a restart; an archive never carries it.
                var quota = new PolestarQuotaBudget(
                    preferences?.Get(PreferenceKeys.PolestarQuotaBudget) ?? default);
                var connectionMode = preferences?.Get(PreferenceKeys.PolestarConnectionMode) switch
                {
                    "dataPortal" => PolestarMode.DataPortal,
                    "augmented" => PolestarMode.Augmented,
                    _ => PolestarMode.Consumer
                };
                var provider = new PolestarProvider(
                    transport, credentials, readLifecycle, () => DateTimeOffset.UtcNow,
                    mode: connectionMode,
                    callbacks: oauthAuthority, nowTransport: polestarCommandClient,
                    quota: quota,
                    persistQuota: state => preferences?.Set(PreferenceKeys.PolestarQuotaBudget, state),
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
            if (credentials is null || oauthAuthority is null)
            {
                return;
            }

            var storedClient = ProviderClientCredentialsStore.Read(
                credentials, ProviderRegistry.VolvoProviderName);
            if (storedClient is null && !VolvoHttpTransport.IsConfigured)
            {
                return;
            }

            var transport = storedClient is null
                ? new VolvoHttpTransport()
                : new VolvoHttpTransport(
                    ApiHttpClients,
                    storedClient.ClientId, storedClient.ClientSecret, storedClient.ApiKey!);
            var tokens = new TokenLifecycle(new TokenLifecycle.Policy(
                lifetime => lifetime > 0 ? Math.Min(300, lifetime / 2) : 300, TimeSpan.FromSeconds(10)));
            volvoProvider = new VolvoProvider(
                transport, credentials, tokens, () => DateTimeOffset.UtcNow,
                options: transport.CreateProviderOptions(), authority: oauthAuthority,
                scopeStore: preferences is null ? null : new PreferencesVolvoScopeStore(preferences));
            volvoSignIn = new VolvoSignInHost(volvoProvider);
        });

        TryRun("refresh", () =>
        {
            refresh = new VehicleRefreshCoordinator(
                snapshotCache: history is null ? null : new HistorySnapshotCache(history));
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
            carImages = new PolestarImageClient(ApiHttpClients, BuiltinImageKey());
            recorder = new TelemetryRecorder(trips, history, preferences,
                chargingPrice: ChargingPriceAt,
                usableCapacity: scope =>
                    VehiclePreferenceStore.Specification(preferences, scope.Vin).Capacity
                    ?? providers.Fleet.Vehicles
                        .Where(vehicle => vehicle.Scope.Equals(scope))
                        .Select(vehicle => vehicle.ReportedBatteryCapacityKwh)
                        .FirstOrDefault());
            session = new VehicleSessionHost(
                providers, recorder, history, trips, preferences, retention, receipts,
                () => DateTimeOffset.UtcNow, credentials, null,
                priceSlots: _ => PlannerMarketSlots(),
                historicalPriceSlots: HistoricalMarketSlotsAsync);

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
            commandSink = ProviderCommandSink.Create(
                volvo: volvoProvider?.CreateCommandSink(), polestar: PolestarCommands());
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
            // Direct vendor accounts live in protected storage. Each adapter is built only when its
            // saved account and credential are both readable; a missing one stays absent.
            RestoreDirectChargers();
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

    private async Task<(bool Ok, string Message)> ConnectPolestarDataPortalAsync(
        string accountId, string vin)
    {
        if (credentials is null || preferences is null)
        {
            return (false, Localized("OnboardingDeveloperUnavailable",
                "Developer account sign-in is not available in this build."));
        }

        try
        {
            var stored = ProviderClientCredentialsStore.Read(
                credentials, ProviderRegistry.PolestarProviderName);
            var options = PolestarLiveOptions.FromEnvironment();
            if (stored is not null)
            {
                options = options with
                {
                    ClientId = stored.ClientId,
                    ClientSecret = stored.ClientSecret
                };
            }

            if (string.IsNullOrWhiteSpace(options.ClientId)
                || string.IsNullOrWhiteSpace(options.ClientSecret))
            {
                return (false, Localized("OnboardingDeveloperKeys",
                    "Add the Developer Portal client ID and secret in Settings, then try again."));
            }

            using var transport = new PolestarHttpTransport(ApiHttpClients, options);
            var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
            var provider = new PolestarProvider(
                transport, credentials, tokens, () => DateTimeOffset.UtcNow, PolestarMode.DataPortal);
            var discovery = await provider.DiscoverAsync(accountId, CancellationToken.None)
                .ConfigureAwait(false);
            if (!discovery.Cars.Any(car => string.Equals(car.Vin.Value, vin, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, Localized("OnboardingDeveloperVehicleMissing",
                    "These Developer Portal credentials do not list this VIN."));
            }

            preferences.Set(PreferenceKeys.PolestarConnectionMode, "dataPortal");
            // The M2M session has no user grant. This marker lets the account restore on the next
            // launch without pretending to be a token; Data Portal mode mints its own bearer.
            credentials.Write(
                new CredentialScope(PolestarProvider.ProviderName, accountId, CredentialGrant.Read),
                "data-portal");
            accounts?.RememberAccount(PolestarProvider.ProviderName, accountId);
            return (true, Localized("OnboardingDeveloperRestart",
                "Developer Portal connected. Restart Hisingen to load its data."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("polestar-data-portal", exception);
            return (false, Localized("OnboardingDeveloperRefused",
                "The Developer Portal refused these credentials. Check them in Settings."));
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
            created.ConnectDataPortalAsync = ConnectPolestarDataPortalAsync;
            var updater = WindowsPackageUpdater.FromInstalledPackage();
            packageUpdater = updater;
            if (updater is not null)
            {
                _ = CheckForUpdateInBackgroundAsync(updater);
            }
            created.AttachSettingsServices(new MainWindow.SettingsHostServices(
                accounts?.Accounts ?? Array.Empty<ConnectedAccount>(), providers?.Fleet.Vehicles ?? Array.Empty<FleetVehicle>(), automationRules,
                // Database statistics remain host-supplied; the API inspector reads the live
                // redacted ring this process records, never a hand-built empty list.
                Array.Empty<string>(), apiLog.Lines,
                OnAccountAction: HandleSettingsAccount,
                OnHomeAssistant: HandleHomeAssistant, OnHomeAssistantPair: HandleHomeAssistantPair,
                OnProvider: HandleEnergyProvider,
                OnGridKey: HandleGridKey, OnAutomationRun: HandleAutomationRun,
                OnDataWipe: HandleSettingsDataWipe, OnHistoryExport: HandleSettingsHistoryExport,
                OnBackupAction: HandleBackupAction,
                OnNotificationTest: HandleSettingsNotificationTest,
                OnUpdateCheck: updater is null ? null : _ => created.CheckForPackageUpdateAsync(updater),
                UpdateCheckAvailable: updater is not null,
                ReadDatabaseStatistics: ReadLocalDatabaseStatistics,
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
                    TryGetPreference(PreferenceKeys.FloatingChargingPanel, false)));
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
            // The planner owns its minute tick, persisted window and keep-awake assertion once
            // these services exist; no panel has to be open for a window to start.
            StartChargingPlannerController();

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
                HideExpandedSurface,
                preferences);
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
                    preferences?.Get(PreferenceKeys.FloatingChargingPanel) ?? false, defaultFrame);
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
            panelController.SettingsRequested += () => Enqueue(() =>
            {
                ShowExpanded();
                window?.OpenSettings();
            });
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
            startupEnergyProvidersRestore = RestoreEnergyProvidersAsync();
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
}
