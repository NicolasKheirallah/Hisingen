import AppKit
import ApplicationServices
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
final class StatusItemController: NSObject {
    enum CoreContextAction: String, CaseIterable, Sendable {
        case lock
        case climate
        case refresh
    }

    static func lockCommand(for state: VehicleState?) -> RemoteCommand {
        state?.exteriorStatus?.isLocked == true ? .unlock : .lock
    }

    static func climateCommand(for state: VehicleState?, preferences: PreferencesStore) -> RemoteCommand {
        if state?.isClimateActive == true { return .stopClimate }
        return AutomationCommandPolicy.SavedClimate(preferences: preferences).startCommand
    }
    private let statusItem: NSStatusItem
    private let popover: NSPopover
    private(set) var latestState: VehicleState?
    private var latestError: String?
    private var signInRequired = true
    /// Set at the first successful sign-in and cleared only when the setup pass completes,
    /// so a popover closed mid-pass reopens onto the pass instead of silently skipping it.
    private var setupMode = false
    private var selectedTab: TabRef = .vehicle
    private lazy var popoverRefreshCoalescer = PopoverRefreshCoalescer { [weak self] in
        self?.applyPopoverRefresh()
    }
    private var panelModel: PanelModel?
    /// The detached window's own model. It lives exactly as long as that window, whatever the
    /// popover does.
    private var detachedPanelModel: PanelModel?
    private let database: VehicleDatabase
    private let history: HistoryWorkspace
    let accountConnection: AccountConnectionModel
    private let reverseGeocoder: ReverseGeocoder
    private let imageCache: CarImageCache
    let preferences: PreferencesStore
    private let fleetStore: FleetStore
    /// The optional Home Charging integration, handed over by the app delegate before the panel is built.
    var homeCharging: HomeChargingModel?
    var fleet: FleetSnapshot { fleetStore.snapshot(activeState: latestState) }

    var updateVersion: String?
    var checkingForUpdates = false
    /// Whether the popover is currently on screen. Callers outside AppKit view code use
    /// this to decide between in-panel feedback (banners) and system notifications.
    var isPopoverVisible: Bool { popover.isShown }
    var cars: [CarSummary] { fleet.cars }
    var activeVin: String?
    var diagnostics: DiagnosticsSnapshot?


    var onSelectCar: ((String) -> Void)?
    var remoteCommandInProgress = false
    /// `RemoteCommand.identifier` of the command currently in flight, or `nil`. Lets the
    /// Controls tab show a "Sending…" state on the exact control that was tapped.
    var inFlightRemoteCommandID: String?
    /// Most recent remote-command outcome for the Controls tab's inline banner.
    var lastRemoteCommandFeedback: RemoteCommandFeedback?
    private(set) var notificationPermission: NotificationPermission = .notDetermined

    var onRefresh: () -> Void = {}
    var onSettings: () -> Void = {}
    var onCheckForUpdates: () -> Void = {}
    var onOpenUpdate: () -> Void = {}
    var onRemoteCommand: (RemoteCommand) -> Void = { _ in }
    /// The live session's brand – the availability authority shared by the controls gate
    /// and command dispatch, so a brand-switch window can never make them disagree.
    var onCommandBrand: () -> VehicleBrand = { .polestar }
    var onDismissCommandReceipt: (UUID) -> Void = { _ in }
    var onSettingsChanged: (SettingsChange) -> Void = { _ in }
    var onSignOut: (SignOutSelection) -> Void = { _ in }
    var onTestConnection: (VehicleBrand) async -> ConnectionCheck = { _ in
        ConnectionCheck(success: false, message: L10n.text("Connection testing is not available."), failureKind: nil)
    }

    private var selectedTabBinding: Binding<TabRef> {
        Binding(
            get: { [weak self] in self?.selectedTab ?? .vehicle },
            set: { [weak self] value in self?.selectedTab = value }
        )
    }

    private var globalKeyMonitor: Any?
    private var localKeyMonitor: Any?
    private lazy var detachedWindowController = DetachedDashboardWindowController { [weak self] in
        self?.detachedPanelModel = nil
    }
    /// Ambient animation for the menu-bar glyph (charging breath, remote-op
    /// shimmer, completion settle). Lazily built so `statusItem.button` exists.
    private lazy var iconAnimator = MenuBarIconAnimator(button: statusItem.button)
    /// Tracks the charging → complete edge so the icon can acknowledge a finished
    /// session before settling back to the resting glyph.
    private var chargingWasActive = false
    private var chargingCompletedAt: Date?
    private var completionExpiryTask: Task<Void, Never>?
    /// When the popover last closed. In transient ("Close When Switching Apps") mode the
    /// system closes the panel *before* the click on the status item reaches this class,
    /// so a naive toggle would immediately reopen it – the guard swallows that same click.
    private var lastPopoverCloseDate: Date?

    @MainActor
    init(onRefresh: @escaping () -> Void = {},
         onSettings: @escaping () -> Void = {},
         onCheckForUpdates: @escaping () -> Void = {},
         onRemoteCommand: @escaping (RemoteCommand) -> Void = { _ in },
         database: VehicleDatabase = VehicleDatabase.shared,
         reverseGeocoder: ReverseGeocoder = ReverseGeocoder(),
         imageCache: CarImageCache = CarImageCache.shared,
         preferences: PreferencesStore, fleetStore: FleetStore) {
        self.onRefresh = onRefresh
        self.onSettings = onSettings
        self.onCheckForUpdates = onCheckForUpdates
        self.onRemoteCommand = onRemoteCommand
        self.database = database
        self.history = HistoryWorkspace(database: database, preferences: preferences)
        self.accountConnection = AccountConnectionModel(preferences: preferences)
        self.reverseGeocoder = reverseGeocoder
        self.imageCache = imageCache
        self.preferences = preferences
        self.fleetStore = fleetStore
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.autosaveName = "HisingenStatusItem"
        popover = NSPopover()
        super.init()
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(handleOpenDetachedDashboardNotification),
            name: .hisingenOpenDetachedDashboard,
            object: nil
        )
        let layout = PanelLayout.resolve(from: preferences)
        popover.contentSize = NSSize(width: layout.width, height: layout.height)
        if let button = statusItem.button {
            // The first paint of every launch was the *offline* glyph, which asserts a
            // disconnection nothing has established yet. The resting glyph is the honest one until
            // a reading arrives; `MenuBarGlyph.resolve` decides from then on.
            button.image = MenuBarGlyphImageProvider.shared.image(for: .normal)
                ?? NSImage(systemSymbolName: "bolt.car", accessibilityDescription: L10n.text("Hisingen"))
            button.imagePosition = .imageLeft
            button.font = NSFont.monospacedDigitSystemFont(ofSize: 11, weight: .regular)
            button.target = self
            button.action = #selector(togglePopover(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
        popover.behavior = preferences.panelCloseBehavior.popoverBehavior
        popover.delegate = self
        if Bundle.main.bundleURL.pathExtension == "app" {
            popover.appearance = preferences.appearanceMode.nsAppearance
            installGlobalHotKey()
        }
        popover.contentSize = NSSize(width: layout.width, height: layout.height)
    }

    private func installGlobalHotKey() {
        guard Bundle.main.bundleURL.pathExtension == "app" else { return }
        installLocalHotKey()
        guard AXIsProcessTrusted() else { return }
        installGlobalHotKeyIfAuthorized()
    }

    /// Only ever *installs* the monitor when accessibility is newly granted; never revokes.
    func refreshGlobalHotKeyAccess() {
        guard globalKeyMonitor == nil, AXIsProcessTrusted() else { return }
        installGlobalHotKeyIfAuthorized()
    }

    /// Converts AppKit modifier flags into the portable `GlobalHotkeyBinding.Modifiers` bitset.
    private static func hotkeyModifiers(from flags: NSEvent.ModifierFlags) -> GlobalHotkeyBinding.Modifiers {
        var result: GlobalHotkeyBinding.Modifiers = []
        if flags.contains(.control) { result.insert(.control) }
        if flags.contains(.option)  { result.insert(.option) }
        if flags.contains(.shift)   { result.insert(.shift) }
        if flags.contains(.command) { result.insert(.command) }
        return result
    }

    private static func matches(_ event: NSEvent, binding: GlobalHotkeyBinding) -> Bool {
        binding.matches(key: event.charactersIgnoringModifiers, modifiers: hotkeyModifiers(from: event.modifierFlags))
    }

    /// Default ⌃⌥ modifier pair kept for numbered vehicle shortcuts (`⌃⌥1…9`).
    private static let hotKeyModifiers: NSEvent.ModifierFlags = [.option, .control]

    private static func matchesHotKey(_ event: NSEvent, _ character: Character) -> Bool {
        guard let chars = event.charactersIgnoringModifiers?.lowercased(),
              chars.first == character else { return false }
        let required = hotKeyModifiers
        return event.modifierFlags.isSuperset(of: required)
    }

    private func installGlobalHotKeyIfAuthorized() {
        globalKeyMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self else { return }
            Task { @MainActor in
                let hotkeys = self.preferences.globalHotkeys
                if hotkeys.togglePanel.isValidGlobal, Self.matches(event, binding: hotkeys.togglePanel) {
                    self.toggleFromHotKey()
                } else if hotkeys.detachDashboard.isValidGlobal, Self.matches(event, binding: hotkeys.detachDashboard) {
                    self.toggleDetachedWindow()
                } else if hotkeys.previousVehicle.isValidGlobal, Self.matches(event, binding: hotkeys.previousVehicle) {
                    self.cycleVehicle(forward: false)
                } else if hotkeys.nextVehicle.isValidGlobal, Self.matches(event, binding: hotkeys.nextVehicle) {
                    self.cycleVehicle(forward: true)
                } else if let digit = event.charactersIgnoringModifiers?.first?.wholeNumberValue,
                          digit >= 1 && digit <= 9,
                          Self.matchesHotKey(event, Character("\(digit)")) {
                    self.selectVehicleByIndex(digit - 1)
                }
            }
        }
    }

    private func installLocalHotKey() {
        guard Bundle.main.bundleURL.pathExtension == "app" else { return }
        localKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self else { return event }
            let hotkeys = self.preferences.globalHotkeys
            if hotkeys.commandPalette.isValidLocal, Self.matches(event, binding: hotkeys.commandPalette) {
                NotificationCenter.default.post(name: .hisingenToggleCommandPalette, object: nil)
                return nil
            } else if hotkeys.detachDashboard.isValidLocal, Self.matches(event, binding: hotkeys.detachDashboard) {
                self.toggleDetachedWindow()
                return nil
            } else if hotkeys.togglePanel.isValidLocal, Self.matches(event, binding: hotkeys.togglePanel) {
                self.toggleFromHotKey()
                return nil
            } else if hotkeys.previousVehicle.isValidLocal, Self.matches(event, binding: hotkeys.previousVehicle) {
                self.cycleVehicle(forward: false)
                return nil
            } else if hotkeys.nextVehicle.isValidLocal, Self.matches(event, binding: hotkeys.nextVehicle) {
                self.cycleVehicle(forward: true)
                return nil
            } else if let digit = event.charactersIgnoringModifiers?.first?.wholeNumberValue,
                      digit >= 1 && digit <= 9,
                      Self.matchesHotKey(event, Character("\(digit)")) {
                self.selectVehicleByIndex(digit - 1)
                return nil
            }
            return event
        }
    }

    func openDetachedWindow(initialTab: TabRef? = nil) {
        if let initialTab { selectedTab = initialTab }
        if popover.isShown { popover.performClose(nil) }
        let model = detachedPanelModel ?? PanelModel(
            display: currentPanelDisplay(), actions: makePanelActions(),
            history: history, accountConnection: accountConnection,
            reverseGeocoder: reverseGeocoder, imageCache: imageCache,
            fleetStore: fleetStore
        )
        model.update(currentPanelDisplay())
        detachedPanelModel = model
        let root = AnyView(PopoverRootView(model: model) { [weak self] panel in
            self?.makeRootView(panel: panel) ?? AnyView(EmptyView())
        })
        detachedWindowController.show(rootView: root, appearance: preferences.appearanceMode.nsAppearance)
    }

    @objc private func handleOpenDetachedDashboardNotification() {
        openDetachedWindow()
    }

    func toggleDetachedWindow() {
        if detachedWindowController.isVisible {
            detachedWindowController.close()
        } else {
            openDetachedWindow()
        }
    }

    func togglePopover() {
        if popover.isShown {
            popover.performClose(nil)
        } else {
            showPopover()
        }
    }

    /// True when the popover was already closed by the *current* status-item click
    /// (transient auto-close fires before this action runs); treating that click as a
    /// toggle would instantly reopen the panel the user just dismissed. Only the button
    /// path consults this – the hot-key never triggers an outside-click auto-close.
    private var popoverJustClosedByThisClick: Bool {
        guard let closed = lastPopoverCloseDate else { return false }
        return Date().timeIntervalSince(closed) < 0.3
    }

    private func toggleFromHotKey() {
        togglePopover()
    }

    @objc private func togglePopover(_ sender: NSStatusBarButton) {
        guard let event = NSApp.currentEvent else {
            if !popoverJustClosedByThisClick { showPopover() }
            return
        }
        if event.type == .rightMouseUp {
            showContextMenu(from: sender)
        } else if popover.isShown {
            popover.performClose(nil)
        } else if !popoverJustClosedByThisClick {
            showPopover()
        }
    }

    private func showContextMenu(from button: NSStatusBarButton) {
        if popover.isShown { popover.performClose(nil) }
        lastPopoverCloseDate = nil
        presentContextMenu(from: button)
    }

    /// The stored tab is what decides the surface, so every Settings entry point has to move it:
    /// `HisingenContentView` draws Settings when the selection is `.settings`. A separate flag
    /// left the menu item and the `⌘,` shortcut writing a value nothing read.
    func showSettings() {
        selectedTab = .settings
        if popover.isShown {
            refreshPopoverIfNeeded()
        } else {
            showPopover()
        }
    }

    /// Toggled from the selection, which is the one value that says whether Settings is on screen.
    func toggleSettings() {
        if selectedTab == .settings {
            dismissSettings()
        } else {
            showSettings()
        }
    }

    func dismissSettings() {
        if selectedTab == .settings {
            selectedTab = .vehicle
        }
        refreshPopoverIfNeeded()
    }

    /// Shows the one-time setup pass instead of the dashboard: an interactive sign-in that ends
    /// inside Settings hands off here.
    ///
    /// The stored tab has to leave `.settings`, because the view draws Settings whenever the
    /// selection is `.settings` — that check comes first, so a setup pass requested while Settings
    /// is on screen could never appear.
    func showSetupPass() {
        setupMode = true
        if selectedTab == .settings {
            selectedTab = .vehicle
        }
        if popover.isShown {
            refreshPopoverIfNeeded()
        } else {
            showPopover()
        }
    }

    func completeSetupPass() {
        preferences.hasCompletedSetupPass = true
        setupMode = false
        refreshPopoverIfNeeded()
    }

    func updateNotificationPermission(_ permission: NotificationPermission) {
        notificationPermission = permission
        refreshPopoverIfNeeded()
    }

    private func showPopover() {
        guard !popover.isShown else { return }
         popover.appearance = preferences.appearanceMode.nsAppearance
        // Resolve fresh every open: close behavior, preset/density/custom overrides may
        // have changed since init or since the last refresh while shown.
        popover.behavior = preferences.panelCloseBehavior.popoverBehavior
        let layout = PanelLayout.resolve(from: preferences)
        popover.contentSize = NSSize(width: layout.width, height: layout.height)
        let model = PanelModel(display: currentPanelDisplay(), actions: makePanelActions(),
                               history: history, accountConnection: accountConnection,
                               reverseGeocoder: reverseGeocoder, imageCache: imageCache,
                               fleetStore: fleetStore)
        panelModel = model
        let root = AnyView(PopoverRootView(model: model) { [weak self] panel in
            self?.makeRootView(panel: panel) ?? AnyView(EmptyView())
        })
        let hosting = NSHostingController(rootView: root)
        popover.contentViewController = hosting
        // The popover's own chrome is deliberately left in place.
        //
        // This used to clear the window backing (`isOpaque = false`, `backgroundColor = .clear`) so
        // the SwiftUI material could sample the desktop through the window. That does buy a real
        // glass reading, but `NSPopover` draws its rounded corners, its arrow and its shadow with the
        // very backing being cleared, and nothing re-created them — so the panel rendered as a
        // sharp-cornered, arrowless rectangle. The arrow is not decoration: it is the only thing
        // tying the panel to the menu-bar item that opened it, and without it the panel is an
        // anonymous floating window rather than a popover.
        //
        // The pre-show `clearBacking()` was also a no-op by construction. It guarded on
        // `hosting.view.window`, which is nil until the view is in a window, so it returned early on
        // every open and the flash it existed to prevent still painted. Keeping the standard backing
        // removes the missing chrome and the flash together.
        //
        // `PopoverSurface` is opaque to match: a material over an opaque backing, not over the
        // desktop.
        if let button = statusItem.button {
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        }
    }

    func openPopover() {
        showPopover()
    }

    var availableVehicleVINs: [String] {
        fleet.vehicles
    }

    func selectCar(_ vin: String) {
        activeVin = vin
        onSelectCar?(vin)
    }

    /// The fleet-cycling rule, split out of ``cycleVehicle(forward:)`` so the wrap arithmetic can
    /// be exercised without constructing the controller.
    ///
    /// `init` creates an `NSStatusBar` item and reads panel geometry, and neither survives a
    /// process with no window-server connection: `CGSConnectionByID` asserts and aborts the whole
    /// test run before an assertion can report anything. The ordering rule is what the cycling
    /// tests are actually about, so it lives here and takes the fleet as an argument.
    nonisolated static func cycledVIN(in vins: [String], after current: String?,
                                      forward: Bool) -> String? {
        guard vins.count > 1 else { return nil }
        let currentIndex = vins.firstIndex(of: current ?? vins.first ?? "") ?? 0
        let nextIndex = forward
            ? (currentIndex + 1) % vins.count
            : (currentIndex - 1 + vins.count) % vins.count
        return vins[nextIndex]
    }

    func cycleVehicle(forward: Bool) {
        guard let vin = Self.cycledVIN(in: availableVehicleVINs, after: activeVin,
                                       forward: forward) else { return }
        selectCar(vin)
    }

    func selectVehicleByIndex(_ index: Int) {
        let vins = availableVehicleVINs
        guard index >= 0 && index < vins.count else { return }
        selectCar(vins[index])
    }

    func showLoading() {
        if latestState == nil { statusItem.button?.title = " …" }
        statusItem.button?.setAccessibilityLabel(L10n.text("Hisingen, refreshing"))
    }

    func render(data: VehicleState?, error: String?, signInRequired: Bool, diagnostics: DiagnosticsSnapshot? = nil) {
        latestState = data
        latestError = error
        self.signInRequired = signInRequired
        if let diagnostics { self.diagnostics = diagnostics }
        let title = barTitle(for: data)
        let isStale = data?.isStale() ?? false
        applyMenuBarIcon(for: data, stale: isStale)
        setStatusBarTitle(title, for: data)
        statusItem.button?.setAccessibilityLabel(accessibilitySummary(data: data, title: title))
        updateAccessibilityActions()
        updateFleetToolTip(activeState: data)
        refreshPopoverIfNeeded()
    }

    /// The Actions rotor reaches the same handlers as the right-click quick controls. A command
    /// the car does not offer is left out rather than listed and refused.
    private func updateAccessibilityActions() {
        var actions = [
            NSAccessibilityCustomAction(name: L10n.text("Refresh Telemetry")) { [weak self] in
                self?.contextRefresh()
                return true
            }
        ]
        if let state = latestState {
            if state.capabilityProfile.permits(.locks) {
                let isLocked = state.exteriorStatus?.isLocked == true
                actions.append(NSAccessibilityCustomAction(
                    name: isLocked ? L10n.text("Unlock Doors") : L10n.text("Lock Doors")
                ) { [weak self] in
                    self?.contextToggleLock()
                    return true
                })
            }
            if state.capabilityProfile.permits(.climateStartStop) {
                let climateTitle = state.isClimateActive
                    ? L10n.text("Stop Climate")
                    : L10n.format("Start Climate (%@)", Format.temperature(celsius: preferences.remoteClimateTemperature, unit: preferences.temperatureUnit, decimals: 0))
                actions.append(NSAccessibilityCustomAction(name: climateTitle) { [weak self] in
                    self?.contextToggleClimate()
                    return true
                })
            }

            // The same rows the menu carries, so a reader who cannot open a pointer-driven
            // context menu still reaches them. Only rows the gate would allow right now are
            // listed; the menu is where the dimmed rows and their reasons stay visible.
            let gate = commandGate(for: state)
            for row in MenuBarQuickControls.timerRows(for: state, gate: gate)
            where row.availability.isAvailable {
                let name = (row.isOn ? L10n.text("Disable Timer") : L10n.text("Enable Timer"))
                    + " · " + row.title
                actions.append(NSAccessibilityCustomAction(name: name) { [weak self] in
                    self?.runQuickControl(row.command)
                    return true
                })
            }
            for row in MenuBarQuickControls.softwareRows(for: state.softwareInfo, gate: gate)
            where row.availability.isAvailable {
                // Three delay rows would crowd the rotor; Install Now and Cancel are the two
                // actions a reader needs without the menu.
                if case .schedule = row.kind { continue }
                actions.append(NSAccessibilityCustomAction(name: row.title) { [weak self] in
                    self?.runQuickControl(row.command)
                    return true
                })
            }
            if MenuBarQuickControls.canSaveCurrentLocation(in: state, gate: gate) {
                actions.append(NSAccessibilityCustomAction(
                    name: L10n.text("Save Current Location…")
                ) { [weak self] in
                    self?.contextSaveCurrentLocation()
                    return true
                })
            }
        }
        statusItem.button?.setAccessibilityCustomActions(actions)
    }

    /// Routes the freshly-built menu-bar image through ``MenuBarIconAnimator``,
    /// resolving the priority state (critical warning → remote op → charging →
    /// climate → connected → normal) and tracking the charging → complete edge so
    /// the glyph can dwell on a quiet acknowledgement before settling back.
    private func applyMenuBarIcon(for data: VehicleState?, stale: Bool) {
        let charging = data?.isCharging == true
        if charging {
            chargingCompletedAt = nil
        } else if chargingWasActive, data?.isComplete == true {
            chargingCompletedAt = Date()
            scheduleCompletionExpiry()
        }
        chargingWasActive = charging

        let recentlyCompleted = chargingCompletedAt.map {
            Date().timeIntervalSince($0) < Motion.menuBarCompletionDwell
        } ?? false

        var inputs = MenuBarIconState.inputs(
            for: data,
            remoteCommandInProgress: remoteCommandInProgress,
            chargingRecentlyCompleted: recentlyCompleted
        )
        let animState = MenuBarIconState.resolve(inputs)
        // The glyph mirrors the resolved state minus the remote-op overlay: a
        // command in flight *shimmers* whatever the car is doing, not replaces it.
        inputs.remoteCommandInProgress = false
        let glyph = MenuBarGlyph.resolve(
            inputs: inputs,
            offline: data == nil || stale,
            connectionGlyphsEnabled: preferences.features.contains(.chargingDetails)
        )

        guard let icon = menuBarImage(for: glyph, data: data, stale: stale) else {
            statusItem.button?.image = nil
            return
        }
        iconAnimator.apply(
            state: animState,
            image: icon,
            reduceMotion: VehicleMotionPreference.prefersReducedMotion
        )
    }

    /// Builds the menu-bar image for the resolved glyph. The bundled Hisingen
    /// artwork covers the EV states; combustion-only vehicles and hybrids with
    /// the engine running keep their SF Symbols (fuel pump / engine), since the
    /// custom set has no combustion glyphs. If the artwork is unavailable
    /// (unbundled `swift run` from outside the repo), the SF-Symbol rendering
    /// stands in so the menu bar is never blank.
    private func menuBarImage(for glyph: MenuBarGlyph, data: VehicleState?, stale: Bool) -> NSImage? {
        let useSFSymbol = data?.powertrain.isCombustionOnly == true
            || (data?.powertrain.isHybrid == true && data?.fuelSystem.isEngineRunning == true)
        if !useSFSymbol, let image = MenuBarGlyphImageProvider.shared.image(
            for: glyph,
            tint: data.flatMap { menuBarTintColor(for: $0, glyph: glyph) }
        ) {
            return dimmed(image, when: stale)
        }

        let iconName = useSFSymbol
            ? Format.icon(for: data, includeConnection: preferences.features.contains(.chargingDetails))
            : Format.symbolFallback(for: glyph)
        var icon = NSImage(systemSymbolName: iconName, accessibilityDescription: L10n.text("Hisingen"))
        if preferences.tintMenuBarIcon, let data {
            let tintColor = HisingenTheme.menuBarBatteryTint(level: data.batteryLevel)
            if let configured = icon?.withSymbolConfiguration(.init(paletteColors: [tintColor])) {
                icon = configured
                icon?.isTemplate = false
            }
        } else {
            icon?.isTemplate = true
        }
        return dimmed(icon, when: stale)
    }

    /// Tint for the custom artwork when "Tint menu bar icon" is on – the same
    /// level the SF-Symbol path reads, plus orange for the warning glyph.
    private func menuBarTintColor(for data: VehicleState, glyph: MenuBarGlyph) -> NSColor? {
        guard preferences.tintMenuBarIcon else { return nil }
        if glyph == .warning { return .systemOrange }
        return HisingenTheme.menuBarBatteryTint(level: data.batteryLevel)
    }

    /// The completion acknowledgement is a fixed dwell rather than a state the
    /// provider reports, so nothing else re-renders the icon when it lapses.
    private func scheduleCompletionExpiry() {
        completionExpiryTask?.cancel()
        completionExpiryTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(Motion.menuBarCompletionDwell + 0.1))
            guard let self, !Task.isCancelled else { return }
            self.chargingCompletedAt = nil
            self.render(data: self.latestState, error: self.latestError,
                        signInRequired: self.signInRequired, diagnostics: self.diagnostics)
        }
    }

    private func updateFleetToolTip(activeState: VehicleState?) {
        let fleet = fleetStore.snapshot(activeState: activeState)
        var lines: [String] = []
        let currentVin = activeState?.identity.vin ?? activeVin ?? preferences.vin
        let vins = fleet.vehicles
        for vin in vins {
            let state = fleet.snapshot(for: vin)
            let name = preferences.formattedVehicleTitle(
                vin: vin,
                modelName: state?.identity.modelName,
                modelYear: state?.identity.modelYear,
                registrationNo: state?.identity.registrationNo,
                fallbackBrand: state?.model.brand
            )
            var parts: [String] = [name]
            if let battery = state?.energy.batteryPercentage {
                var batStr = String(format: "%.0f%%", locale: L10n.displayLocale, battery)
                if state?.isCharging == true {
                    batStr += " ⚡"
                }
                parts.append(batStr)
            } else if let fuel = state?.fuelSystem.levelPercent {
                parts.append(L10n.format("%.0f%% fuel", fuel))
            }
            if let range = state?.primaryRangeKm {
                parts.append(Format.distance(km: range, unit: preferences.distanceUnit))
            }
            if let locked = state?.exteriorStatus?.isLocked {
                // Localized words, no emoji: the tooltip is read in sixteen languages and by
                // VoiceOver, and "Unlocked" already carries the warning.
                parts.append(locked ? L10n.text("Locked") : L10n.text("Unlocked"))
            }
            let isCurrent = (vin == currentVin)
            let prefix = isCurrent ? "● " : "○ "
            lines.append(prefix + parts.joined(separator: " · "))
        }
        // The tooltip is the only menu-bar statement that does not depend on notification
        // permission or on the panel being opened, so the stand-down belongs here too.
        if signInRequired {
            lines.insert(L10n.text("Sign in again: Hisingen cannot refresh"), at: 0)
        }
        statusItem.button?.toolTip = lines.isEmpty ? "Hisingen" : lines.joined(separator: "\n")
    }

    private func setStatusBarTitle(_ title: String, for data: VehicleState?) {
        guard let button = statusItem.button else { return }
        guard preferences.menuBarStyle == .lockAndBattery,
              let symbolName = Format.lockStatusSymbol(for: data),
              let isLocked = data?.exteriorStatus?.isLocked,
              let image = NSImage(systemSymbolName: symbolName, accessibilityDescription: nil)
        else {
            button.title = title.isEmpty ? "" : " " + title
            return
        }

        let color: NSColor = isLocked ? .secondaryLabelColor : .systemOrange
        let pointSize: CGFloat = isLocked ? 12 : 14
        let symbol = image.withSymbolConfiguration(
            NSImage.SymbolConfiguration(pointSize: pointSize, weight: .bold)
                .applying(.init(paletteColors: [color]))
        ) ?? image
        symbol.isTemplate = false

        let attachment = NSTextAttachment()
        attachment.image = symbol
        attachment.bounds = NSRect(x: 0, y: -2, width: pointSize, height: pointSize)

        let renderedTitle = NSMutableAttributedString(string: " ")
        renderedTitle.append(NSAttributedString(attachment: attachment))
        renderedTitle.append(NSAttributedString(
            string: title.isEmpty ? "" : "  \(title)",
            attributes: [.font: NSFont.monospacedDigitSystemFont(ofSize: 11, weight: .regular)]
        ))
        button.attributedTitle = renderedTitle
    }

    private func dimmed(_ image: NSImage?, when isStale: Bool) -> NSImage? {
        guard let image, isStale else { return image }
        let wasTemplate = image.isTemplate
        let faded = NSImage(size: image.size)
        faded.lockFocus()
        image.draw(in: NSRect(origin: .zero, size: image.size),
                    from: .zero, operation: .sourceOver, fraction: 0.4)
        faded.unlockFocus()
        faded.isTemplate = wasTemplate
        return faded
    }

    /// Refreshes whichever of the popover and the detached window is open.
    func refreshPopoverIfNeeded() {
        guard popover.isShown || detachedPanelModel != nil else { return }
        popoverRefreshCoalescer.schedule()
    }

    /// Single home for the popover's display state. `showPopover` and `applyPopoverRefresh`
    /// both publish from here, so what the panel shows and what the model holds cannot drift.
    private func currentPanelDisplay() -> PanelDisplay {
        PanelDisplay(
            state: latestState,
            error: latestError,
            signInRequired: signInRequired,
            activeVin: activeVin,
            fleet: fleet,
            remoteCommandInProgress: remoteCommandInProgress,
            commandBrand: onCommandBrand(),
            inFlightRemoteCommandID: inFlightRemoteCommandID,
            lastRemoteCommandFeedback: lastRemoteCommandFeedback,
            updateVersion: updateVersion,
            checkingForUpdates: checkingForUpdates,
            notificationPermission: notificationPermission,
            diagnostics: diagnostics,
            setupMode: setupMode
        )
    }

    /// The panel's action seam, fixed once per controller. Every action routes back to the
    /// app shell exactly as it did through the old 15-closure init spread.
    private func makePanelActions() -> PanelActions {
        PanelActions(
            onRefresh: { [weak self] in self?.onRefresh() },
            onSettings: { [weak self] in
                guard let self else { return }
                self.popover.performClose(nil)
                self.onSettings()
            },
            onClose: { [weak self] in self?.popover.performClose(nil) },
            onCheckForUpdates: { [weak self] in self?.onCheckForUpdates() },
            onOpenUpdate: { [weak self] in self?.onOpenUpdate() },
            onRemoteCommand: { [weak self] cmd in self?.onRemoteCommand(cmd) },
            onSelectCar: { [weak self] vin in self?.selectCar(vin) },
            onDismissCommandReceipt: { [weak self] id in
                self?.onDismissCommandReceipt(id)
            },
            onSettingsChanged: { [weak self] change in self?.onSettingsChanged(change) },
            onSignOut: { [weak self] selection in self?.onSignOut(selection) },
            onTestConnection: { [weak self] brand in
                await self?.onTestConnection(brand) ?? ConnectionCheck(success: false, message: L10n.text("Connection testing is not available."), failureKind: nil)
            },
            onCompleteSetup: { [weak self] in self?.completeSetupPass() }
        )
    }

    private func makeRootView(panel: PanelModel) -> AnyView {
        AnyView(HisingenContentView(panel: panel, selectedTab: selectedTabBinding)
            .environment(\.preferencesStore, preferences)
            .environment(\.homeCharging, homeCharging))
    }

    private func applyPopoverRefresh() {
        let display = currentPanelDisplay()
        if let detachedPanelModel {
            detachedPanelModel.update(display)
            detachedWindowController.updateAppearance(preferences.appearanceMode.nsAppearance)
        }
        guard popover.isShown, let hosting = popover.contentViewController as? NSHostingController<AnyView> else { return }
        panelModel?.update(display)
         popover.appearance = preferences.appearanceMode.nsAppearance
        // Live-apply the close behavior so switching modes in Settings takes effect on
        // the open panel without closing it first.
        popover.behavior = preferences.panelCloseBehavior.popoverBehavior
        // Re-apply the resolved panel geometry so an open dropdown resizes live when
        // the user switches presets, drags a custom slider, or changes density.
        // (The SwiftUI frames react via @AppStorage on their own; this keeps the
        // NSPopover window itself in sync.) The frame rides the same Motion.large
        // pace as the SwiftUI relayout so window and content settle together
        // instead of the window snapping while content springs.
        let layout = PanelLayout.resolve(from: preferences)
        let newSize = NSSize(width: layout.width, height: layout.height)
        // Every coalesced telemetry refresh lands here; most do not change the geometry, and an
        // animation group over an unchanged size still costs the popover a layout pass.
        guard popover.contentSize != newSize || hosting.preferredContentSize != newSize else { return }
        NSAnimationContext.runAnimationGroup { context in
            context.duration = Motion.large
            context.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
            context.allowsImplicitAnimation = true
            popover.contentSize = newSize
            hosting.preferredContentSize = newSize
        }
    }

    private func barTitle(for data: VehicleState?) -> String {
        Format.barTitle(
            for: data,
            style: preferences.menuBarStyle,
            unit: preferences.distanceUnit,
            includeChargingContext: preferences.features.contains(.chargingDetails)
        )
    }

    private func accessibilitySummary(data: VehicleState?, title: String) -> String {
        guard let data else { return L10n.text("Hisingen, no vehicle data") }
        let security = data.exteriorStatus?.isLocked.map {
            $0 ? L10n.text("Vehicle Locked") : L10n.text("Vehicle Unlocked")
        }
        let summary = [criticalCondition(data), title.nilIfEmpty, security]
            .compactMap { $0 }.joined(separator: ", ")
        if data.isStale() {
            return L10n.format("Hisingen, %@, %@, data may be stale", summary, data.energy.chargingState.displayName)
        }
        return L10n.format("Hisingen, %@, %@", summary, data.energy.chargingState.displayName)
    }

    /// The condition the glyph cannot draw while the snapshot is stale, because offline
    /// outranks it (`MenuBarGlyph.resolve`). This label is therefore the only surface a
    /// critical condition reaches when the data is old, so it is derived from the same
    /// inputs the glyph uses rather than a second reading of the state that could
    /// disagree with it.
    private func criticalCondition(_ data: VehicleState) -> String? {
        let inputs = MenuBarIconState.inputs(
            for: data, remoteCommandInProgress: false, chargingRecentlyCompleted: false)
        guard inputs.isCritical else { return nil }
        return inputs.alarmTriggered ? L10n.text("Alarm triggered") : L10n.text("Charging fault")
    }
}

extension StatusItemController: NSPopoverDelegate {
    func popoverDidClose(_ notification: Notification) {
        lastPopoverCloseDate = Date()
        // The first-launch welcome card belongs to the first panel session only: once that
        // session ends, it has had its moment even if the user never pressed dismiss.
        preferences.markFirstLaunchWelcomeSeen()
        // Tear the SwiftUI tree down with the popover: hidden views kept running geocode
        // tasks and pulse animations, and the copied snapshot dictionaries stayed alive
        // until the next panel session. The tree is rebuilt by `showPopover`.
        popover.contentViewController = nil
        panelModel = nil
    }
}
