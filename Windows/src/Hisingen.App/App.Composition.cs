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
    // Guards the one deferred resource-coverage sweep (see ScheduleDeferredResourceCoverage).
    private int resourceCoverageScheduled;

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

        // The resource-coverage sweep used to run here, synchronously over every shell key
        // before the window existed. Its report has no consumer beyond the log line below
        // (callers render their English fallbacks per key), so it is deferred instead:
        // ScheduleDeferredResourceCoverage runs it at Low priority after the first frame.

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
            credentials = new DpapiCredentialStore(Path.Combine(DataDirectory, "Credentials"),
                report: exception => StartupLog.Write("credential-read", exception));
            // Type-only for the callback authority: a faulted validation must never log a
            // callback value, so only the exception type name reaches the log.
            oauthAuthority = new OAuthCallbackAuthority(
                () => DateTimeOffset.UtcNow,
                report: exception => StartupLog.Write("oauth-callback",
                    new InvalidOperationException(exception.GetType().Name)));
            // No provider token exchange is wired to the UI yet. Fail closed: never store a raw
            // authorization code as if it were a token (the coordinator's default stand-in).
            TokenLifecycle.Grant FailClosedExchange(string code, string verifier, CredentialGrant grant) =>
                throw new InvalidOperationException(
                    "A provider token exchange is not wired; no authorization code is persisted.");
            signIn = new SignInCoordinator(
                oauthAuthority, credentials, () => DateTimeOffset.UtcNow, trips, preferences,
                FailClosedExchange,
                report: exception => StartupLog.Write("signin-token-lifecycle", exception));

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
                var readLifecycle = new TokenLifecycle(
                    new TokenLifecycle.Policy(_ => 60, TimeSpan.FromMinutes(1)),
                    report: exception => StartupLog.Write("polestar-token-lifecycle", exception));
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
                        new InvalidOperationException(message)),
                    report: exception => StartupLog.Write("polestar-provider", exception));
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
            // First-time users have no stored client registration yet: the build-time embedded
            // registration (see Hisingen.App.csproj) lets the first sign-in proceed, and the
            // process environment stays the last-resort developer fallback. No complete tier
            // leaves volvoSignIn null; the sign-in page then offers credential entry instead.
            if (BuildVolvoRegistration() is { } built)
            {
                volvoProvider = built.Provider;
                volvoSignIn = built.SignIn;
            }
        });

        TryRun("refresh", () =>
        {
            refresh = new VehicleRefreshCoordinator(
                snapshotCache: history is null ? null : new HistorySnapshotCache(history),
                report: exception => StartupLog.Write("refresh-coordinator", exception));
            // A provider that could not be built stays null: its adapter lists no cars and
            // reports every reading missing.
            var volvo = new VolvoProviderAdapter(
                volvoProvider, EnabledFeaturesOf,
                report: exception => StartupLog.Write("volvo-read", exception));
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
            var store = credentials ?? new DpapiCredentialStore(
                Path.Combine(DataDirectory, "Credentials"),
                report: exception => StartupLog.Write("credential-read", exception));
            credentials = store;
            commands = new CommandAuthority(
                receiptStore: receipts,
                report: exception => StartupLog.Write("command-unknown-receipt", exception));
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

            // The session host owns real setup and discovery. It stays unconfigured until a reader
            // supplies an address and token; no socket opens and no charger is invented before then.
            homeAssistantSession = new HomeAssistantSessionHost(
                credentials,
                (address, token) => new HomeAssistantHttpTransport(
                    address, token,
                    report: exception => StartupLog.Write("home-assistant-socket", exception)));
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

    /// <summary>
    /// Runs the shell resource-coverage sweep once, at Low priority after the window milestone
    /// (the same first-frame hook ObserveFirstSnapshot uses). The sweep walks every required
    /// shell key through AppStrings.Find; that lookup is serialized by its own gate and is read
    /// from background threads elsewhere, but its lazy ResourceManager map creation marks a
    /// subtree permanently unavailable when the first creation attempt fails, so the sweep
    /// stays on the UI thread rather than becoming the first caller from a worker thread. A
    /// missing shell string is a packaging defect, not a launch blocker: report the gap and
    /// let the callers' English fallbacks render. Never log the strings themselves, and never
    /// throw: a failed enqueue or sweep only loses this diagnostic.
    /// </summary>
    private void ScheduleDeferredResourceCoverage()
    {
        try
        {
            if (Interlocked.Exchange(ref resourceCoverageScheduled, 1) != 0)
            {
                return;
            }

            var queue = dispatcher ?? DispatcherQueue.GetForCurrentThread();
            if (queue is null || !queue.TryEnqueue(
                    DispatcherQueuePriority.Low, RunDeferredResourceCoverage))
            {
                // No dispatcher to defer to (the CLI path never reaches here, and a dropped
                // enqueue loses only the diagnostic): run nothing rather than paying the
                // sweep synchronously ahead of the first frame.
                StartupLog.Write("resource-coverage", new InvalidOperationException(
                    "The deferred resource-coverage sweep could not be queued."));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("resource-coverage", exception);
        }
    }

    private void RunDeferredResourceCoverage()
    {
        try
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
        }
        catch (Exception exception)
        {
            StartupLog.Write("resource-coverage", exception);
        }
    }

    /// <summary>Volvo client registration precedence: the DPAPI-stored registration wins, then
    /// the build-time embedded one, then the process environment. A tier counts only when it is
    /// complete (Volvo needs all three values); an incomplete tier falls through instead of
    /// failing transport construction, and no complete tier resolves to null.</summary>
    internal static ProviderClientCredentials? ResolveVolvoClientCredentials(
        ProviderClientCredentials? stored, ProviderClientCredentials? embedded,
        ProviderClientCredentials? environment) =>
        CompleteVolvoCredentials(stored) ?? CompleteVolvoCredentials(embedded)
        ?? CompleteVolvoCredentials(environment);

    /// <summary>The registration embedded at build time as assembly metadata (see
    /// Hisingen.App.csproj), read the same way as the Polestar image key. Fixture builds and
    /// builds without the values embed nothing and resolve to null.</summary>
    internal static ProviderClientCredentials? EmbeddedVolvoClientCredentials() =>
        CompleteVolvoCredentials(
            EmbeddedMetadata("VolvoClientId"), EmbeddedMetadata("VolvoClientSecret"),
            EmbeddedMetadata("VolvoVccApiKey"));

    /// <summary>The registration from the process environment, the developer fallback the
    /// env-only transport construction read before embedding existed.</summary>
    internal static ProviderClientCredentials? EnvironmentVolvoClientCredentials() =>
        CompleteVolvoCredentials(
            Environment.GetEnvironmentVariable(VolvoHttpTransport.ClientIdVariable),
            Environment.GetEnvironmentVariable(VolvoHttpTransport.ClientSecretVariable),
            Environment.GetEnvironmentVariable(VolvoHttpTransport.ApiKeyVariable));

    private static string? EmbeddedMetadata(string key) => typeof(App).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == key)?.Value;

    private static ProviderClientCredentials? CompleteVolvoCredentials(
        ProviderClientCredentials? credentials) =>
        credentials is null
            ? null
            : CompleteVolvoCredentials(credentials.ClientId, credentials.ClientSecret, credentials.ApiKey);

    private static ProviderClientCredentials? CompleteVolvoCredentials(
        string? clientId, string? clientSecret, string? apiKey) =>
        string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret)
            || string.IsNullOrWhiteSpace(apiKey)
            ? null
            : new ProviderClientCredentials(clientId.Trim(), clientSecret.Trim(), apiKey.Trim());

    /// <summary>Builds the Volvo provider and its sign-in host from the best complete
    /// registration tier, or null when no tier is complete. The single construction site, so
    /// startup and a credentials save rebuild exactly the same objects.</summary>
    internal (VolvoProvider Provider, VolvoSignInHost SignIn)? BuildVolvoRegistration()
    {
        if (credentials is null || oauthAuthority is null)
        {
            return null;
        }

        var storedClient = ProviderClientCredentialsStore.Read(
            credentials, ProviderRegistry.VolvoProviderName);
        var resolvedClient = ResolveVolvoClientCredentials(
            storedClient, EmbeddedVolvoClientCredentials(), EnvironmentVolvoClientCredentials());
        if (resolvedClient is null)
        {
            return null;
        }

        var transport = new VolvoHttpTransport(
            ApiHttpClients,
            resolvedClient.ClientId, resolvedClient.ClientSecret, resolvedClient.ApiKey!);
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(
            lifetime => lifetime > 0 ? Math.Min(300, lifetime / 2) : 300, TimeSpan.FromSeconds(10)),
            report: exception => StartupLog.Write("volvo-token-lifecycle", exception));
        var provider = new VolvoProvider(
            transport, credentials, tokens, () => DateTimeOffset.UtcNow,
            options: transport.CreateProviderOptions(), authority: oauthAuthority,
            scopeStore: preferences is null ? null : new PreferencesVolvoScopeStore(preferences),
            report: exception => StartupLog.Write("volvo-provider", exception));
        return (provider, new VolvoSignInHost(provider));
    }

    /// <summary>Rebuilds the Volvo registration from protected storage and swaps it into every
    /// slot that captured the startup provider or host: the sign-in host, the provider
    /// registry adapter (Register replaces by name), the command sink and the window's host.
    /// Without the adapter and sink swaps a save would let sign-in start while reads still
    /// went through the null startup provider. False leaves the previous registration.</summary>
    internal bool RebuildVolvoRegistration()
    {
        try
        {
            if (BuildVolvoRegistration() is not { } built)
            {
                return false;
            }

            volvoSignIn?.Cancel();
            volvoProvider = built.Provider;
            volvoSignIn = built.SignIn;
            providers?.Register(new VolvoProviderAdapter(
                built.Provider, EnabledFeaturesOf,
                report: exception => StartupLog.Write("volvo-read", exception)));
            commandSink = ProviderCommandSink.Create(
                volvo: built.Provider.CreateCommandSink(), polestar: PolestarCommands());
            if (window is { } created && commandRouter is { } router && ownerVerifier is { } verifier
                && commandSink is { } sink)
            {
                created.AttachCommandPath(router, verifier, sink);
            }

            window?.SetVolvoSignIn(built.SignIn);
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("volvo-credentials-rebuild", exception);
            return false;
        }
    }

    /// <summary>Stores the Volvo registration entered on the sign-in page and applies it
    /// without a restart. Errors are generic text for the page; credential values are never
    /// returned or logged (the store's own exceptions carry no values).</summary>
    internal (bool Saved, string? Error) SaveVolvoCredentials(
        string clientId, string clientSecret, string apiKey)
    {
        if (credentials is null)
        {
            return (false, Localized("SignInVolvoCredentialsUnavailable",
                "Protected credential storage is not available in this build."));
        }

        try
        {
            ProviderClientCredentialsStore.Write(
                credentials, ProviderRegistry.VolvoProviderName, clientId, clientSecret, apiKey);
        }
        catch (ArgumentException)
        {
            return (false, Localized("SignInVolvoCredentialsIncomplete",
                "Enter the client ID, client secret and VCC API key."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("volvo-credentials-save", exception);
            return (false, Localized("SignInVolvoCredentialsFailed",
                "The credentials could not be saved. Nothing changed."));
        }

        return RebuildVolvoRegistration()
            ? (true, null)
            : (false, Localized("SignInVolvoCredentialsApplyFailed",
                "The credentials were saved but Volvo sign-in could not start. Restart Hisingen and try again."));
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
            var tokens = new TokenLifecycle(
                new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero),
                report: exception => StartupLog.Write("polestar-token-lifecycle", exception));
            var provider = new PolestarProvider(
                transport, credentials, tokens, () => DateTimeOffset.UtcNow, PolestarMode.DataPortal,
                report: exception => StartupLog.Write("polestar-provider", exception));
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
            var startupProbeActive = true;
            var created = new MainWindow(
                preferences, signIn, session, interactiveSignIn: interactiveSignIn,
                launchAtLogin: launchAtLogin, diagnostics: fileLog, volvoSignIn: volvoSignIn,
                remoteSignIn: polestarProvider is { } provider ? new InteractiveSignInHost(provider) : null,
                startupMilestone: stage =>
                {
                    if (startupProbeActive)
                    {
                        LogStartupMilestone(stage);
                    }
                });
            window = created;
            created.ConnectDataPortalAsync = ConnectPolestarDataPortalAsync;
            created.SaveVolvoCredentialsHandler = SaveVolvoCredentials;
            var updater = WindowsPackageUpdater.FromInstalledPackage();
            packageUpdater = updater;
            if (updater is not null)
            {
                AsyncFaults.FireAndForget("check-for-update-in-background", () => CheckForUpdateInBackgroundAsync(updater));
            }

            LogStartupMilestone("startup-window-construct");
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
            LogStartupMilestone("startup-window-attach-settings");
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

            LogStartupMilestone("startup-window-attach-command");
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
            LogStartupMilestone("startup-window-services");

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
                ShowExpandedSurfaceForActivation,
                HideExpandedSurface,
                preferences);
            // A compact Open while a car is showing is a shell request, not a plain expand:
            // route it through the same connected-account-to-Now logic as a plain second launch.
            panelWindow.OpenSignedInShellRequested += () => Enqueue(ShowExpandedForPlainActivation);
            // A delegated compact tab (Plan/Log/Car/Settings/custom) expands the main window
            // AT that tab: the destination key rides the controller seam end-to-end and is
            // never dropped for the generic destination-less expand. The tray wiring
            // (App.Tray) subscribes the same landing directly on the panel; both enqueued
            // landings name the same key, so the second is an idempotent re-selection.
            panelController.TabActivated += key => Enqueue(() =>
            {
                ShowExpanded();
                window?.OpenTab(key);
            });
            LogStartupMilestone("startup-window-compact-panel");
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

            LogStartupMilestone("startup-window-floating-panel");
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
            LogStartupMilestone("startup-window-tray-wire");
            created.ExplorerRestarted += () => Enqueue(() =>
            {
                panelController?.OnExplorerRestart();
                if (created.Tray?.IsRegistered != true)
                {
                    created.EnsureWindowOnScreen();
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
                AsyncFaults.FireAndForget("connect-account", () => ConnectAccountAsync(provider, account, polestarVin));
            };

            // Start() freezes its onboarding decision from OnboardingComplete alone, before
            // the async account restore below runs, and a reader who skipped Welcome has no
            // completion recorded. A remembered or restorable account has already signed in
            // on an earlier launch, so record completion now or this window stays on
            // Welcome for the whole session (and every re-activation lands there).
            if (HasAnyAccountForActivationRouting())
            {
                TryRun("onboarding-complete",
                    () => preferences?.Set(PreferenceKeys.OnboardingComplete, true));
            }

            // MainWindow sizes itself from its own monitor before it is first shown.
            created.Start();
            startupProbeActive = false;
            LogStartupMilestone("startup-window-started");
            PresentUnavailable();
            LogStartupMilestone("startup-window-present-unavailable");

            // A cold launch opens the expanded surface through the shell controller so its
            // state matches the visible window, tray icon or not. The tray keeps the app
            // resident only after a close-to-tray, never instead of the first window.
            panelController.OpenExpanded();
            LogStartupMilestone("startup-window-open-expanded");

            RegisterPanelHotkey(created);
            StartRefreshSchedule();
            startupAccountRestore = RestoreAccountsAsync();
            startupHomeAssistantRestore = RestoreHomeAssistantAsync();
            startupEnergyProvidersRestore = RestoreEnergyProvidersAsync();
            LogStartupMilestone("startup-window-restores-started");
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
