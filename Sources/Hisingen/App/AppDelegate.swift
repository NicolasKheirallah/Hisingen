import AppKit
import CoreSpotlight
import HisingenIntents
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, RemoteCommandDispatching {
    /// The process-wide store: intents and other non-view call sites read the same
    /// `.shared` instance, so per-instance caches cannot drift between the shell and them.
    let preferences = PreferencesStore.shared
    /// The one process-wide storage handle: intents, image caching, and Settings default to
    /// `VehicleDatabase.shared`, so every consumer must share this same instance (and its
    /// SQLite handle) rather than opening parallel connections to the same file.
    let vehicleDatabase = VehicleDatabase.shared
    lazy var stateStore = VehicleStateStore(database: vehicleDatabase, preferences: preferences)
    lazy var fleetStore = FleetStore(stateStore: stateStore, preferences: preferences)
    let reverseGeocoder = ReverseGeocoder()
    lazy var miniPanel = ChargingMiniPanelController(preferences: preferences)
    /// The same instance `VehicleArtworkStore` reads and `LocalDataEraser` clears. A second
    /// instance meant sign-out erased a cache the renderer never used.
    let imageCache = CarImageCache.shared
    private lazy var polestarAPI = PolestarAPI(imageCache: imageCache, preferences: preferences)
    private lazy var polestarDataPortalAPI = PolestarDataPortalAPI(imageCache: imageCache, preferences: preferences)
    private lazy var volvoAPI = VolvoAPI(imageCache: imageCache, preferences: preferences)
    /// The one authority for which adapter backs which brand; every other holder of a brand asks
    /// this rather than repeating the choice.
    private lazy var providerRegistry = ProviderRegistry(
        polestar: polestarAPI, polestarDataPortal: polestarDataPortalAPI, volvo: volvoAPI, preferences: preferences)
    private let sessionManager = SessionManager()
    private var commandLineHost: CommandLineLocalHost?
    let resultPresenter = RemoteResultPresenter()
    lazy var dockWarningBadge = DockWarningBadge(preferences: preferences)
    lazy var connectionTester = ConnectionTester(
        sessionManager: sessionManager, providers: providerRegistry, preferences: preferences)
    lazy var launchAtLoginController = LaunchAtLoginController(preferences: preferences)
    private lazy var remoteAuthorizer = RemoteActionAuthorizer(preferences: preferences)
    lazy var notifier = Notifier(stateStore: stateStore, preferences: preferences)
    var vehicleSession: VehicleSessionController!
    var signInCoordinator: SignInCoordinator!
    var garageScanner: GarageScanner!
    /// Kept for the garage scan's reachability interlock.
    let networkPath = NetworkPathStatus()
    private var urlRouter: URLCommandRouter!
    var updateController: UpdateController!
    private var mainMenuController: MainMenuController!
    var statusController: StatusItemController!
    /// Re-checks the weekly history prune while the app stays running.
    private var retentionTimer: Timer?
    private var backupTimer: Timer?
    /// Most recent remote-command outcome, shown by the panel under its tab bar.
    var lastRemoteCommandFeedback: RemoteCommandFeedback?
    var commandCoordinator: CommandCoordinator!
    var diagnosticReportWindow: NSWindow?
    var calendarPreconditioning: CalendarPreconditioningController!
    var chargingPlannerController: ChargingPlannerController!
    let sleepLog = SystemSleepLog()
    /// Watches the market price against the reader's alert level, independently of the planner.
    var priceAlertController: PriceAlertController!
    /// The single lane every unattended command crosses: queue, per-command cooldown, dispatch.
    var automationDispatcher: AutomationCommandDispatcher!
    /// Fires the reader's scheduled actions.
    var scheduledCommands: ScheduledCommandController!
    /// Fires the reader's arrival and departure actions from the car's own position.
    var locationTriggers: ChargeLocationTriggerController!
    var conditionTriggers: ConditionTriggerController!
    /// Sends one command to every configured vehicle and reports which ones answered.
    var fleetBroadcaster: FleetCommandBroadcaster!
    /// Posts the weekly or monthly report once each completed window.
    var recurringReports: RecurringReportController!
    var monthlyBudget: MonthlyBudgetController?
    /// The history seam the report card and the recurring scheduler both read through.
    lazy var reportingWorkspace = HistoryWorkspace(database: vehicleDatabase, preferences: preferences)
    /// Optional Home Assistant integration for a home charger. Inert until the reader pairs one.
    lazy var homeCharging = HomeChargingModel(preferences: preferences, database: vehicleDatabase)
    var settingsWindow: NSWindow?
    let settingsModel = SettingsWindowModel()
    private let servicesProvider = HisingenServicesProvider()

    func applicationDidFinishLaunching(_ notification: Notification) {
        // Drop expired caches before restoring the session.
        stateStore.activate()
        mainMenuController = MainMenuController(
            onCheckForUpdates: { [weak self] in self?.updateController.checkNow() },
            onOpenSettings: { [weak self] in self?.toggleSettingsInPopover() }
        )
        mainMenuController.install()
        NSApp.servicesProvider = servicesProvider
        DistributedNotificationCenter.default().addObserver(
            self,
            selector: #selector(systemAppearanceDidChange),
            name: NSNotification.Name("AppleInterfaceThemeChangedNotification"),
            object: nil
        )
        preferences.migrateLegacyDefaults()
        preferences.migrateRenamedThemeIdentifiersOnce()
        preferences.migrateMarketCountryOnce()
        preferences.migrateLegacyPassword()
        preferences.removeUnusedPortalToken()
        // Applied after the legacy-defaults migration: on the one launch that carries the
        // old domain's keys over, the migrated appearance is the one that must take effect.
        preferences.applyAppearance()
        retentionTimer = HistoryRetention.startPeriodicChecks(database: vehicleDatabase) { [preferences] in
            preferences.electricityRatePolicy
        }
        backupTimer = AutomaticBackup.startPeriodicChecks(database: vehicleDatabase, defaults: preferences.d,
                                                          keychain: preferences.keychain)
        statusController = StatusItemController(
            onRefresh: { [weak self] in self?.vehicleSession.refreshNow() },
            onSettings: { [weak self] in self?.toggleSettingsInPopover() },
            onCheckForUpdates: { [weak self] in self?.updateController.checkNow() },
            onRemoteCommand: { [weak self] command in self?.performRemoteCommand(command) },
             database: vehicleDatabase,
             reverseGeocoder: reverseGeocoder, imageCache: imageCache,
             preferences: preferences, fleetStore: fleetStore
        )
        statusController.homeCharging = homeCharging
        statusController.onSelectCar = { [weak self] vin in self?.selectVehicle(vin: vin) }
        statusController.onCommandBrand = { [weak self] in
            guard let self else { return .polestar }
            return self.vehicleSession.currentProvider().brand
        }
        statusController.onDismissCommandReceipt = { [weak self] id in
            self?.vehicleSession.dismissCommandReceipt(id: id)
        }
        statusController.onOpenUpdate = { [weak self] in self?.updateController.checkNow() }
        statusController.onSettingsChanged = { [weak self] change in self?.settingsChanged(change) }
        statusController.onSignOut = { [weak self] selection in self?.signOut(selection: selection) }
        statusController.onTestConnection = { [weak self] brand in
            guard let self else { return ConnectionCheck(success: false, message: L10n.text("Hisingen is no longer running."), failureKind: nil) }
            return await self.connectionTester.test(brand: brand)
        }
        notifier.onPermissionChanged = { [weak self] permission in
            self?.statusController.updateNotificationPermission(permission)
        }
        notifier.onQuickAction = { [weak self] action, vin in
            guard let self else { return }
            let targetBrand = self.vehicleSession.resolvedBrand(for: vin)
            guard self.preferences.hasResumableSession(for: targetBrand) else { return }
            switch action {
            case .lockVehicle:
                self.performNotificationCommand(.lock, targetVIN: vin)
            case .unlockVehicle:
                self.performNotificationCommand(.unlock, targetVIN: vin)
            case .startClimate:
                // The banner carries no temperature, so the saved comfort setpoint applies;
                // the same default the deep link uses.
                self.performNotificationCommand(
                    .startClimate(temperatureCelsius: Float(self.preferences.remoteClimateTemperature),
                                  frontLeftSeat: .off, frontRightSeat: .off,
                                  rearLeftSeat: .off, rearRightSeat: .off, steeringWheel: .off),
                    targetVIN: vin
                )
            case .viewDetails:
                self.openVehicleFromNotification(vin: vin)
            case .resumeChargeSchedule:
                if targetBrand == .polestar {
                    self.performNotificationCommand(.stopChargingOverride, targetVIN: vin)
                }
            }
        }
        notifier.onOpen = { [weak self] vin in
            self?.openVehicleFromNotification(vin: vin)
        }
        notifier.onWarningVehicleCountChanged = { [weak self] count in
            self?.dockWarningBadge.update(vehicleCount: count)
        }
        // The in-memory tiers an erase has to reach. Registered here because both holders are
        // built from `stateStore`, so an initializer edge back into the eraser would be a
        // cycle; Settings drives an eraser of its own, which shares this registry.
        VehicleMemoryCacheRegistry.shared.register(notifier)
        VehicleMemoryCacheRegistry.shared.register(fleetStore)
        statusController.updateNotificationPermission(notifier.permission)
        commandCoordinator = CommandCoordinator(
            context: self, preferences: preferences,
            database: vehicleDatabase, authorizer: remoteAuthorizer)
        automationDispatcher = AutomationCommandDispatcher(
            dispatch: { [weak self] command, vin in
                guard let self else {
                    return .deferred(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.commandCoordinator.perform(
                    command, origin: .automation, expectedVIN: vin)
            }
        )
        let effects = RuleEffectRunner(preferences: preferences, notify: { [weak self] title, body in
            self?.notifier.notifyCommandNotice(title: title, body: body)
        })
        let perform: @MainActor (RuleEffect, UUID, String) async -> Void = { effect, id, kind in
            await effects.run(effect, ruleID: id, kind: kind)
        }
        scheduledCommands = ScheduledCommandController(
            preferences: preferences,
            send: { [weak self] command, targetVIN in
                guard let self else {
                    return .failed(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.sendRuleCommand(command, to: targetVIN)
            },
            runRoutine: { [weak self] id, targetVIN in
                guard let self else { return .failed(reason: L10n.text("Hisingen is no longer running.")) }
                return await self.runAutomationRoutine(id, to: targetVIN)
            },
            isPaused: { [weak self] vin, due, now in self?.automationIsPaused(vin, due: due, now: now) ?? true },
            perform: perform
        )
        locationTriggers = ChargeLocationTriggerController(
            preferences: preferences,
            send: { [weak self] command, targetVIN in
                guard let self else {
                    return .failed(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.sendRuleCommand(command, to: targetVIN)
            },
            runRoutine: { [weak self] id, targetVIN in
                guard let self else { return .failed(reason: L10n.text("Hisingen is no longer running.")) }
                return await self.runAutomationRoutine(id, to: targetVIN)
            },
            isPaused: { [weak self] vin in self?.automationIsPaused(vin) ?? true },
            namedPlaces: { [vehicleDatabase] in
                vehicleDatabase.storageAvailable ? vehicleDatabase.history.namedPlaces() : nil
            },
            perform: perform
        )
        conditionTriggers = ConditionTriggerController(
            preferences: preferences,
            send: { [weak self] command, targetVIN in
                guard let self else { return .failed(reason: L10n.text("Hisingen is no longer running.")) }
                return await self.sendRuleCommand(command, to: targetVIN)
            },
            runRoutine: { [weak self] id, targetVIN in
                guard let self else { return .failed(reason: L10n.text("Hisingen is no longer running.")) }
                return await self.runAutomationRoutine(id, to: targetVIN)
            },
            currentPrice: { [weak self] in await self?.currentReaderPrice() },
            isPaused: { [weak self] vin in self?.automationIsPaused(vin) ?? true },
            namedPlaces: { [vehicleDatabase] in
                vehicleDatabase.storageAvailable ? vehicleDatabase.history.namedPlaces() : []
            },
            perform: perform
        )
        fleetBroadcaster = FleetCommandBroadcaster(
            vehicles: { [weak self] in self?.configuredFleetVehicles() ?? [] },
            send: { [weak self] command, vin in
                guard let self else {
                    return .failed(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.sendAutomationCommand(command, to: vin)
            }
        )
        calendarPreconditioning = CalendarPreconditioningController(
            preferences: preferences,
            isPaused: { [weak self] vin, due, now in self?.automationIsPaused(vin, due: due, now: now) ?? true },
            sendClimateStart: { [weak self] targetVIN in
                guard let self else {
                    return .deferred(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.startCalendarClimate(targetVIN: targetVIN)
            }
        )
        // Tibber first when connected, Elpriser when it is not or cannot answer.
        let plannerPrices = PlannerPriceProvider.shared
        plannerPrices.setEuropeanSource { [weak self] in
            await MainActor.run {
                guard let preferences = self?.preferences, let zone = preferences.advisorySpotZone else { return nil }
                let keychain = preferences.keychain
                return PlannerPriceProvider.EuropeanSource(zone: zone) {
                    let token = zone.isOctopusAgile ? "" : (try? keychain.readENTSOEToken()) ?? nil
                    guard let token else { return nil }
                    return await ENTSOEDayAheadClient.shared.prices(zone: zone, token: token)
                }
            }
        }
        plannerPrices.setTibberSource { [weak self] in
            await MainActor.run { self?.homeCharging.plannerTibberSource() }
        }
        plannerPrices.setMarketPricingSource { [weak self] in
            await MainActor.run {
                guard let self else { return nil }
                return PlannerPriceProvider.MarketPricing(
                    tariff: self.homeCharging.gridTariff,
                    policy: self.preferences.electricityRatePolicy
                )
            }
        }
        sleepLog.start()
        chargingPlannerController = ChargingPlannerController(
            preferences: preferences,
            notifier: notifier,
            priceSource: PlannerPriceProvider.shared,
            database: vehicleDatabase,
            latestState: { [weak self] in self?.vehicleSession.latest },
            stateForVIN: { [weak self] vin in
                guard let self else { return nil }
                let normalized = vin.normalizedVIN
                if let latest = self.vehicleSession.latest,
                   latest.identity.vin.normalizedVIN == normalized {
                    return latest
                }
                return self.fleetStore.snapshot(for: normalized)
            },
            // While Home Assistant runs a plan for the car, the vehicle-side scheduler waits.
            plannerOwnedByHomeAssistant: { [weak self] vin in self?.homeCharging.ownsPlan(for: vin) ?? false },
            activeVINs: { [weak self] in self?.automationVehicleVINs ?? [] },
            startCharging: { [weak self] vin in
                guard let self else {
                    return .deferred(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.startPlannerCharging(targetVIN: vin)
            },
            stopCharging: { [weak self] vin in
                guard let self else {
                    return .deferred(reason: L10n.text("Hisingen is no longer running."))
                }
                return await self.stopPlannerCharging(targetVIN: vin)
            },
            commandCharger: { [weak self] kind, vin, identity in
                guard let self else { return .deferred }
                if kind == .start, let latest = self.vehicleSession.latest?.identity.vin.normalizedVIN == vin.normalizedVIN
                    ? self.vehicleSession.latest : self.fleetStore.snapshot(for: vin.normalizedVIN),
                   self.homeCharging.carIsAwayFromCharger(latest, identity: identity) {
                    return .notSent(reason: L10n.text("The car is not at the location of this charger."))
                }
                guard self.preferences.features.contains(.remoteCharging) else {
                    return .notSent(reason: RemoteCommandError.disabled.localizedDescription)
                }
                return await self.homeCharging.sendPlannerCommand(kind, vin: vin, identity: identity)
            },
            powerLimit: { [weak self] state in
                guard let self else { return nil }
                return await self.homeCharging.plannerPowerLimit(for: state)
            },
            sleepIntervals: { [weak self] in self?.sleepLog.known ?? [] },
            peakFee: { [weak self] state, chargerKw in
                await self?.homeCharging.plannerPeakFee(for: state, chargerKw: chargerKw)
            },
            readCharger: { [weak self] identity, vin in
                await self?.homeCharging.plannerDestination(vin: vin, identity: identity)
            },
            writeCar: { [weak self] command, vin in
                guard let self else { return .deferred(reason: L10n.text("Hisingen is no longer running.")) }
                return await self.writePlannerCarCommand(command, targetVIN: vin)
            },
            negativePriceEnd: { zone in
                // Only a price that already carries the reader's network fee is a total price.
                let prices = await PlannerPriceProvider.shared.resolve(zone: zone)
                guard prices.origin == .tibber, prices.includesNetworkFee else { return nil }
                return ChargeLimitOverride.negativeRunEnd(starts: prices.points.map(\.startDate),
                    ends: prices.points.map(\.endDate), prices: prices.points.map(\.sekPerKwh), now: Date())
            }
        )
        priceAlertController = PriceAlertController(
            preferences: preferences,
            notifier: notifier,
            priceSource: PlannerPriceProvider.shared
        )
        vehicleSession = VehicleSessionController(
            context: self, preferences: preferences, stateStore: stateStore,
            imageCache: imageCache, sessionManager: sessionManager,
            providers: providerRegistry, fleetStore: fleetStore)
        recurringReports = RecurringReportController(
            preferences: preferences,
            notifier: notifier,
            activeVehicle: { [weak self] in
                guard let self, let state = self.vehicleSession.latest,
                      !state.identity.vin.isEmpty else { return nil }
                return (state.identity.vin, self.preferences.formattedVehicleTitle(
                    vin: state.identity.vin,
                    modelName: state.identity.modelName,
                    modelYear: state.identity.modelYear,
                    registrationNo: state.identity.registrationNo,
                    fallbackBrand: self.vehicleSession.currentProvider().brand))
            },
            loadReport: { [weak self] period, name in
                guard let self else { return nil }
                let vin = (self.vehicleSession.latest?.identity.vin ?? self.preferences.vin).normalizedVIN
                guard !vin.isEmpty else { return nil }
                return await self.reportingWorkspace.periodReport(
                    vin: vin, vehicleName: name, period: period,
                    redacted: self.preferences.privacyRedactionEnabled)
            }
        )
        signInCoordinator = SignInCoordinator(
            context: self, preferences: preferences,
            polestarAPI: polestarAPI, volvoAPI: volvoAPI)
        garageScanner = GarageScanner(
            context: self,
            preferences: preferences,
            provider: { [providerRegistry] brand in providerRegistry.provider(for: brand) },
            hasResumableSession: { [preferences] brand in preferences.hasResumableSession(for: brand) },
            restoreDormantSession: { [sessionManager, providerRegistry, preferences] brand in
                let provider = providerRegistry.provider(for: brand)
                try await sessionManager.restore(api: provider, preferences: preferences)
            },
            isVehicleDetached: { [preferences] vin in preferences.isVehicleDetached(vin) },
            isNetworkReachable: { [networkPath] in networkPath.isReachable },
            observesSystemSleep: true)
        urlRouter = URLCommandRouter(context: self)
        // Composition is complete: Shortcuts intents may now dispatch in-process. They
        // await this install, so a cold-launch intent waits here instead of round-tripping
        // through a URL open and polling the command audit table.
        AutomationHandoff.install(self)
        // Siri matches spoken car names against what was last registered.
        HisingenShortcuts.updateAppShortcutParameters()
        // A removed trip or charge must leave search at once, not at the next refresh.
        NotificationCenter.default.addObserver(forName: .historyRemovalChanged, object: nil, queue: .main) {
            [preferences, vehicleDatabase] _ in
            MainActor.assumeIsolated {
                SpotlightHistoryIndexer.refresh(preferences: preferences, database: vehicleDatabase, force: true)
            }
        }
        AutomationHandoff.installRefreshAction { [weak self] in self?.refreshNow() }
        AutomationHandoff.homeCharging = homeCharging
        // The shared widget intents run in this process (openAppWhenRun), so they need the
        // app's dispatcher registered before a button tap can perform one.
        VehicleWidgetCommandRouter.install(WidgetIntentCommandHandler())
        updateController = UpdateController(context: self, preferences: preferences)
        vehicleSession.primeDisplayState()
        // Before any sign-in flow can run: installs upgrading from earlier versions carry
        // session material and must never be greeted by the first-run setup pass.
        preferences.seedSetupPassForExistingInstall()
        launchAtLoginController.reconcile(userInitiated: false)
        // Restores the Dock tile before the session resumes, so a reader who turned the icon on
        // sees it in the first second instead of after the first visit to Appearance.
        applyDockIconPolicy()
        if !preferences.isDemoMode { updateController.applyConfiguration() }
        vehicleSession.resume()
        startCommandLineHost()
        urlRouter.startHandlingAppleEvents()
        Task { @MainActor [vehicleDatabase, preferences] in
            await DueDateReminders.syncStored(database: vehicleDatabase, preferences: preferences)
        }
        scheduledCommands.rememberSchedules()
        if !preferences.isDemoMode {
            // Demo mode is a local sample: no provider session, no garage scan, no price or
            // charger traffic. The session controller already served the seeded snapshot.
            garageScanner.startLoop()
            calendarPreconditioning.start()
            chargingPlannerController.reload()
            priceAlertController.reload()
            scheduledCommands.start()
            conditionTriggers.reload()
            recurringReports.start()
            let workspace = HistoryWorkspace(database: vehicleDatabase, preferences: preferences)
            monthlyBudget = MonthlyBudgetController(preferences: preferences, notifier: notifier) {
                await workspace.chargingBudget()
            }
            monthlyBudget?.start()
            homeCharging.onSavedLoginRejected = { [weak self] provider in
                self?.notifier.notifyChargerSignInRequired(provider: provider)
            }
            homeCharging.start()
            homeCharging.houseMeter.start()
        }
        if vehicleSession.signInRequired {
            statusController.openPopover()
        }
    }

    func selectVehicle(vin: String) {
        vehicleSession.selectVehicle(vin: vin)
    }

    /// Banner tap: surface the app focused on the tapped vehicle, switching brand when
    /// the VIN belongs to the dormant account.
    private func openVehicleFromNotification(vin: String) {
        guard !vin.isEmpty else { return }
        NSApp.activate(ignoringOtherApps: true)
        selectVehicle(vin: vin)
        statusController.openPopover()
    }

    private func startCommandLineHost() {
        guard let directory = CommandLineLocalSocket.directory else { return }
        let session = CommandLineSession(preferences: preferences, database: vehicleDatabase,
                                         liveProviders: providerRegistry, sessionManager: sessionManager)
        commandLineHost = CommandLineLocalHost(directory: directory) { arguments in
            let capture = CommandLineOutputCapture()
            let result = await CommandLineEntryPoint.execute(arguments, output: capture.output, liveSession: session)
            return capture.reply(exitCode: result)
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        retentionTimer?.invalidate()
        backupTimer?.invalidate()
        commandLineHost = nil
        calendarPreconditioning.stop()
        scheduledCommands.stop()
        conditionTriggers.stop()
        recurringReports.stop()
        monthlyBudget?.stop()
        chargingPlannerController.stop()
        priceAlertController.stop()
        garageScanner.stop()
        vehicleSession.stop()

        // The diagnostic store persists on a debounce; bridge one final flush onto a
        // semaphore so records from the last few seconds survive a normal quit. Bounded
        // wait: a hung write must not delay termination.
        let flushed = DispatchSemaphore(value: 0)
        let database = vehicleDatabase
        // `applicationWillTerminate` runs on the main actor. A child `Task {}` inherits that
        // actor, so waiting on the semaphore below would prevent its continuation from ever
        // returning to the main actor to signal it. Keep this tiny final flush detached.
        Task.detached(priority: .utility) {
            await APIDiagnosticLogStore.shared.flushPendingWrites()
            // Receipts and baselines from the last moments can still be queued for SQLite.
            database.waitForQueuedRowWrites()
            flushed.signal()
        }
        _ = flushed.wait(timeout: .now() + 2)
    }

    /// Spotlight handoff: searching the car's name and pressing Return opens Hisingen on that
    /// car. The index key is a digest, never the VIN, so the match is resolved against the
    /// vehicles this Mac already knows — otherwise two indexed cars both landed on whichever
    /// one happened to be active.
    func application(_ application: NSApplication, continue userActivity: NSUserActivity,
                     restorationHandler: @escaping ([any NSUserActivityRestoring]) -> Void) -> Bool {
        guard SpotlightIndexer.isHisingenActivity(userActivity) else { return false }
        let identifier = userActivity.userInfo?[CSSearchableItemActivityIdentifier] as? String
        let known = VehicleBrand.allCases.flatMap { preferences.knownVINs(for: $0) }
        if let identifier, let trip = SpotlightHistoryIndexer.target(of: identifier, among: known) {
            NSApp.activate(ignoringOtherApps: true)
            selectVehicle(vin: trip.vin)
            LogDayRequest.shared.target = trip
            statusController.openDetachedWindow(initialTab: .history)
            return true
        }
        if let identifier,
           let vin = SpotlightIndexer.vin(forActivityIdentifier: identifier, among: known) {
            NSApp.activate(ignoringOtherApps: true)
            selectVehicle(vin: vin)
        }
        statusController.togglePopover()
        return true
    }

    func applicationDidResignActive(_ notification: Notification) { SettingsSync.writeSoon(preferences) }

    func applicationDidBecomeActive(_ notification: Notification) {
        statusController.refreshGlobalHotKeyAccess()
        notifier.refreshAuthorizationStatus()
        // A Focus or a shortcut may have changed settings meanwhile. That is not the reader's change to undo.
        preferences.settingsHistory.synchronize()
        if vehicleSession.sessionValid { vehicleSession.refreshIfStale() }
    }

    func render() {
        statusController.remoteCommandInProgress = commandCoordinator.isInProgress
        statusController.inFlightRemoteCommandID = commandCoordinator.inProgressCommandIdentifier
        statusController.lastRemoteCommandFeedback = lastRemoteCommandFeedback
        statusController.render(data: vehicleSession.latest, error: vehicleSession.lastError,
                               signInRequired: vehicleSession.signInRequired,
                               diagnostics: vehicleSession.lastDiagnostics)
        updateSettingsWindow()
    }

    @objc private func systemAppearanceDidChange() {
        // The observer is registered before the shell is fully wired; ignore a theme flip
        // that lands in that window. `vehicleSession` is the last dependency `render()` needs
        // to come online, so its presence implies the rest are too.
        guard preferences.appearanceMode == .system, vehicleSession != nil else { return }
        render()
        statusController?.refreshPopoverIfNeeded()
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        for url in urls {
            urlRouter.route(url)
        }
    }
}
