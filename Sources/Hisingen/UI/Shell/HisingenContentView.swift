import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Identifies one continuous last-known-data incident. A dismissal survives ordinary view
/// refreshes for that incident, while a different source timestamp or affected category gets
/// a new identity and is surfaced again.
struct RetainedDataNoticeID: Hashable {
    let vin: String
    let sourceAt: Date?
    let categories: [String]

    init?(state: VehicleState) {
        guard !state.freshness.retainedDataCategories.isEmpty else { return nil }
        vin = state.identity.vin
        sourceAt = state.freshness.retainedDataAt
        categories = state.freshness.retainedDataCategories.map(\.rawValue).sorted()
    }
}

/// Identifies the "these readings are from a previous report" banner. Separate from
/// `RetainedDataNoticeID`, which speaks about fields the newest refresh *omitted*: this one is
/// about fields the provider did send, but with a report time from hours or days ago.
struct StaleReadingNoticeID: Hashable {
    let vin: String
    let oldest: Date?
    let readings: [String]

    init?(state: VehicleState) {
        let stale = state.staleReadings()
        guard !stale.isEmpty else { return nil }
        vin = state.identity.vin
        oldest = stale.compactMap { state.reportedDate(for: $0) }.min()
        readings = stale.map(\.rawValue).sorted()
    }
}

@MainActor
struct HisingenContentView: View {
    let state: VehicleState?
    let error: String?
    let signInRequired: Bool
    var cars: [CarSummary] { fleet.cars }
    let activeVin: String?
    let fleet: FleetSnapshot
    let remoteCommandInProgress: Bool
    /// The live session's brand, threaded to the controls gate so UI dimming and command
    /// dispatch answer availability from the same authority.
    let commandBrand: VehicleBrand
    let inFlightRemoteCommandID: String?
    let lastRemoteCommandFeedback: RemoteCommandFeedback?
    let updateVersion: String?
    let notificationPermission: NotificationPermission
    let diagnostics: DiagnosticsSnapshot?
    let onRefresh: () -> Void
    let onSettings: () -> Void
    /// Dismisses the panel. Reached from Escape, which is the one key every panel-shaped surface
    /// on this platform answers and which nothing here answered before.
    let onClose: () -> Void
    /// Drawn in the dashboard window instead of the menu bar panel.
    let isDetached: Bool
    /// The dashboard window's width. Zero in the panel, whose width the layout decides.
    @State var windowWidth: CGFloat = 0
    let onOpenUpdate: () -> Void
    let onRemoteCommand: (RemoteCommand) -> Void
    let onSelectCar: (String) -> Void
    let onDismissCommandReceipt: (UUID) -> Void
    let onSettingsChanged: (SettingsChange) -> Void
    let onSignOut: (SignOutSelection) -> Void
    let onTestConnection: (VehicleBrand) async -> ConnectionCheck
    /// One-time post-sign-in pass. Rendered full-panel like Settings; cleared only through
    /// `onCompleteSetup`, which also persists `hasCompletedSetupPass`.
    let setupMode: Bool
    let onCompleteSetup: () -> Void
    let history: HistoryWorkspace
    let accountConnection: AccountConnectionModel
    let reverseGeocoder: ReverseGeocoder
    let imageCache: CarImageCache
    let fleetStore: FleetStore?

    @State private var selectedTab: TabRef
    @State private var historyJumpTarget: String?
    @State private var showCommandPalette = false
    @State private var historySessionTarget: String?
    @State private var planJumpTarget: TabItemID?
    @State private var chargeLocationTarget: String?
    @State private var carJumpTarget: TabItemID?
    @State private var settingsRequest: SettingsPageRequest?
    @State private var navigationRevision = 0
    let tabSelection: Binding<TabRef>
    @State var refreshRequest = 0
    @State var tabTravel = TabTravel()
    @State private var dismissedRetainedDataNotice: RetainedDataNoticeID?
    @State private var dismissedCommandResultID: UUID?
    @State private var dismissedStaleReadingNotice: StaleReadingNoticeID?
    @State private var dismissedSignInNotice: String?
    @State private var firstLaunchCardDismissed = false
    /// Per-frame gesture physics (scroll offset, pull, swipe). Lives in its own observable so
    /// drags do not re-run this shell body; see ``PanelGestureState``.
    @State var gesture = PanelGestureState()
    // MARK: Instrument layer state

    /// A card reorder owns the pointer. Reported upward by ``TabCardStack`` through
    /// ``ReorderDragActiveKey``; while it lasts, the panel's own drag coordinator must stand
    /// down instead of reading the same movement as a swipe or a pull.
    @State var reorderDragActive = false
    /// The panel's own fade, once per open.
    @State private var hasMaterialized = false
    @State private var panelVisit = UUID()
    /// Drives ``EnvironmentValues/ambientMotionAllowed``. Starts true: the panel is built while the
    /// app is becoming active, and a first frame of frozen motion would be the bug in reverse.
    @State private var isAppActive = true
    /// The tab Settings was opened over, so backing out returns the reader to where they were
    /// rather than to a fixed tab.
    @State private var settingsReturnTab: TabRef?
    /// Scroll anchor for the shared container. See the reset in `body`.
    static let scrollTopAnchor = "hisingen.scrollTop"
    @Namespace private var tabIndicatorNamespace
    @Environment(\.accessibilityReduceMotion) var reduceMotion
    @Environment(\.preferencesStore) var preferences


    @AppStorage("app_theme") private var appTheme: AppTheme = .hisingen
    @AppStorage(AppTimeFormat.storageKey) private var timeFormat: AppTimeFormat = .twentyFourHour
    @AppStorage("his_appearanceMode") private var storedAppearanceMode: String = AppearanceMode.system.rawValue

    /// The tab currently drawn.
    ///
    /// The selection is stored, not derived, so a reader can hide or re-order tabs in Settings
    /// without the panel jumping elsewhere. When their selection disappears — a hidden tab, a
    /// deleted custom tab — the first visible one stands in, which is the only behaviour that
    /// leaves them somewhere real. The rule itself lives in `TabRouting`, where it can be tested;
    /// it used to live here, and nothing could reach it.
    var currentTab: TabRef {
        TabRouting.resolve(composition: tabComposition, selected: selectedTab)
    }

    var tabComposition: TabComposition { preferences.displayedTabComposition }

    /// The Settings tab, spelled once. Settings used to be reachable two ways at once — a
    /// controller-owned `settingsMode` flag and a tab — and the two disagreed: with the Settings
    /// tab selected, tapping the footer gear flipped the mode off and the panel fell back to
    /// whichever tab was stored behind it, which read as "pressing Settings jumps to Info".
    ///
    /// The flag is gone. The selection is the one switch — see `select(_:)`.
    static let settingsTab = TabRef.settings

    /// Whether the Settings surface is on screen. One answer, from one place: the selected tab.
    var showsSettings: Bool { currentTab == Self.settingsTab }

    /// Where the gear returns to. Only ever a tab the reader was actually on.
    var returnTab: TabRef? {
        guard let tab = settingsReturnTab, tabComposition.isVisible(tab) else { return nil }
        return tab
    }

    /// Whether Settings is drawn as one tab among the others, with the panel's tab bar above it.
    ///
    /// It is not, before sign-in or before the first snapshot: there is no bar to draw, and the
    /// account form is the only way forward, so Settings fills the panel and carries its own
    /// header. Gating the tab-bar branch on this is what makes the header navigation identical on
    /// every tab — `showsSettings` alone made the first branch swallow Settings, and the
    /// `tabBar` that every other tab draws never rendered.
    var showsSettingsAsTab: Bool {
        TabRouting.settingsDrawsAsTab(
            authenticated: !signInRequired,
            hasSnapshot: state != nil,
            setupMode: setupMode
        )
    }

    /// Settings as a tab and Settings full-panel take the same inputs; only the surface's
    /// transition and the header it draws differ, so it is built in one place.
    var settingsScreen: some View {
        SettingsView(
            notificationPermission: notificationPermission,
            state: state,
            refreshError: error,
            fleet: fleet,
            imageCache: imageCache,
            showsHeaderBar: !showsSettingsAsTab,
            onSettingsChanged: { change in
                if case .closeSettings = change {
                    withAnimation(tabIndicatorAnimation) { select(returnTab ?? .vehicle) }
                }
                onSettingsChanged(change)
            },
            onSignOut: onSignOut,
            liveFleet: { [fleetStore, fleet, state] in
                fleetStore?.snapshot(activeState: state) ?? fleet
            },
            accountConnection: accountConnection,
            onTestConnection: onTestConnection,
            updateVersion: updateVersion,
            request: settingsRequest,
            onNavigateToPlan: automationPlanLink,
            onOpenHistory: tabComposition.isVisible(.history) ? { navigateToHistory("export") } : nil
        )
    }

    /// The panel reads everything from one observed model: display state updated wholesale
    /// by the app layer, the fixed action seam, and the services it reads on demand. The
    /// stored fields below are copies taken at construction, so the body stays untouched;
    /// the popover re-constructs this view whenever the model publishes.
    init(panel: PanelModel, selectedTab: Binding<TabRef>) {
        let display = panel.display
        let actions = panel.actions
        self.state = display.state
        self.error = display.error
        self.signInRequired = display.signInRequired
        self.activeVin = display.activeVin
        self.fleet = display.fleet
        self.remoteCommandInProgress = display.remoteCommandInProgress
        self.commandBrand = display.commandBrand
        self.inFlightRemoteCommandID = display.inFlightRemoteCommandID
        self.lastRemoteCommandFeedback = display.lastRemoteCommandFeedback
        self.updateVersion = display.updateVersion
        self.notificationPermission = display.notificationPermission
        self.diagnostics = display.diagnostics
        self.onRefresh = actions.onRefresh
        self.onSettings = actions.onSettings
        self.onClose = actions.onClose
        self.onOpenUpdate = actions.onOpenUpdate
        self.onRemoteCommand = actions.onRemoteCommand
        self.onSelectCar = actions.onSelectCar
        self.onDismissCommandReceipt = actions.onDismissCommandReceipt
        self.onSettingsChanged = actions.onSettingsChanged
        self.onSignOut = actions.onSignOut
        self.fleetStore = panel.fleetStore
        self.onTestConnection = actions.onTestConnection
        self.setupMode = display.setupMode
        self.onCompleteSetup = actions.onCompleteSetup
        self.history = panel.history
        self.accountConnection = panel.accountConnection
        self.reverseGeocoder = panel.reverseGeocoder
        self.imageCache = panel.imageCache
        self.isDetached = panel.isDetached
        self._selectedTab = State(initialValue: selectedTab.wrappedValue)
        self.tabSelection = selectedTab
    }

    // Panel geometry mirrors. Reading the raw defaults through @AppStorage means a
    // preset / density / custom-slider change invalidates this view natively – the
    // frames below animate without needing the rootView replacement dance, which
    // also keeps scroll positions and disclosure state intact across resizes.
    @AppStorage("panel_size") private var storedPanelSizeRaw: String = PanelSize.standard.rawValue
    @AppStorage("content_density") private var storedDensityRaw: String = ContentDensity.standard.rawValue
    @AppStorage(PreferencesStore.textSizeKey) private var storedTextSize = TextSize.standard.rawValue
    @AppStorage("custom_panel_size_enabled") private var storedCustomSizeEnabled = false
    @AppStorage("custom_panel_width") private var storedCustomWidth = 0.0
    @AppStorage("custom_panel_height") private var storedCustomHeight = 0.0

    var panelLayout: PanelLayout {
        PanelLayout.resolve(
            panelSizeRaw: storedPanelSizeRaw,
            densityRaw: storedDensityRaw,
            customEnabled: storedCustomSizeEnabled,
            customWidth: storedCustomWidth,
            customHeight: storedCustomHeight
        )
    }

    /// The dashboard window can be any size, and only the Log is drawn for more than a panel's
    /// width. Everything else stands in the middle at the width it was designed for.
    private func contentWidth(for tab: TabRef) -> CGFloat {
        guard isDetached else { return .infinity }
        return tab == .history ? LogColumns.maximumWidth : panelLayout.width
    }

    var body: some View {
        let layout = panelLayout
        let tab = currentTab
        return VStack(spacing: 0) {
            if preferences.isDemoMode {
                DemoModeBanner { onSettingsChanged(.demoMode(false)) }
            }
            if showsFirstLaunchWelcome {
                firstLaunchWelcomeCard
            }
            // Settings is a tab like any other once the panel has a bar to navigate by, so it
            // rides the same branch as every other tab (below). Only the full-panel presentation
            // — sign-in ends here, and an account with no snapshot yet — is drawn without one.
            if showsSettings, !showsSettingsAsTab {
                settingsScreen
                    .frame(maxWidth: contentWidth(for: .settings))
                    .id(preferences.vin.isEmpty ? activeVin : preferences.vin)
                    .transition(modeTransition)
            } else if TabRouting.surfaceRoute(signInRequired: signInRequired, hasSnapshot: state != nil) == .welcomeSignIn {
                WelcomeSignInView(error: error, onSettingsChanged: onSettingsChanged,
                                  accountConnection: accountConnection, onTestConnection: onTestConnection)
                    .transition(modeTransition)
            } else if setupMode {
                // Deliberately not gated on `state`. SetupPassView only needs the brand, and
                // requiring vehicle data meant an account with no VIN, or a first fetch that
                // failed, could never reach the pass that explains what to do next.
                SetupPassView(brand: commandBrand, modelName: state?.identity.modelName,
                              onSettingsChanged: onSettingsChanged,
                              onComplete: { destination in
                                  onCompleteSetup()
                                  if let destination { navigateToSettings(destination) }
                              })
                    .frame(maxWidth: contentWidth(for: .settings))
                    .id(state?.identity.vin ?? commandBrand.rawValue)
                    .transition(modeTransition)
            } else if let state {
                tabBar
                if tab == .settings {
                    settingsScreen
                        .frame(maxWidth: contentWidth(for: .settings))
                        .id(preferences.vin.isEmpty ? activeVin : preferences.vin)
                        .transition(tabTravel.transition)
                } else {
                    CommandResultNotice(
                        state: state, feedback: lastRemoteCommandFeedback,
                        dismissedID: $dismissedCommandResultID,
                        onAuthorizeRemoteCommands: { onSettingsChanged(.polestarCommandAuthorization) },
                        onFollowUp: cardContext(state).gate.send
                    )
                    ScrollView(.vertical) {
                        ScrollViewReader { proxy in
                            PanelSwipeOffset(gesture: gesture) {
                                // Zero-height anchor: one scroll container serves every tab, so a
                                // new tab used to open at the previous tab's offset — its heading,
                                // primary value and any banner already scrolled off. Resetting to an
                                // anchor avoids giving each tab its own identity, which would discard
                                // its internal state (expanded sections, disclosure rows). It sits
                                // outside the spaced stack so it adds no section gap above the tab.
                                VStack(spacing: 0) {
                                Color.clear.frame(height: 0).id(Self.scrollTopAnchor)
                                VStack(spacing: HisingenTheme.sectionSpacing) {
                                    if let noticeID = RetainedDataNoticeID(state: state),
                                       noticeID != dismissedRetainedDataNotice {
                                        retainedDataNotice(state, id: noticeID)
                                            .transition(retainedDataTransition)
                                    }
                                    if let noticeID = StaleReadingNoticeID(state: state),
                                       noticeID != dismissedStaleReadingNotice {
                                        staleReadingNotice(state, id: noticeID)
                                            .transition(retainedDataTransition)
                                    }
                                    // An expired or refused session used to be invisible once a
                                    // snapshot existed: the panel drew last-known values and the
                                    // error only appeared in the empty-state placeholder. That is
                                    // how a Volvo account can stay dark for weeks while the panel
                                    // still looks populated.
                                    if signInRequired, let error, dismissedSignInNotice != error {
                                        signInNotice(error)
                                            .transition(retainedDataTransition)
                                    }
                                    selectedTabContent(state: state, tab: tab)
                                }
                                }
                                .padding(HisingenTheme.sectionSpacing)
                                .frame(maxWidth: contentWidth(for: tab))
                                .frame(maxWidth: .infinity)
                                .overlaysScrollBar()
                                // The tab's cards form their own focus section, between the
                                // bar above and the footer below, so Tab never jumps from the
                                // tab strip into the footer while cards are still unvisited.
                                .focusSection()
                                .hisAnimation(tabTravel.animation, value: tab)
                                .hisAnimation(Motion.cardChange, value: activeVin)
                                .hisAnimation(Motion.stateChange, value: noticeIdentity)
                                .environment(\.scrollRevealAction) { target in
                                    withAnimation(Motion.resolve(Motion.layout)) {
                                        proxy.scrollTo(target, anchor: .bottom)
                                    }
                                }
                                .onChange(of: tab) { _, destination in
                                    clearNavigation(except: destination)
                                    proxy.scrollTo(Self.scrollTopAnchor, anchor: .top)
                                }
                            }
                        }
                    }
                    // Scroll geometry is what lets a downward drag mean two things: a pull
                    // that can refresh at the top, and a plain scroll everywhere else.
                    .onScrollGeometryChange(for: CGFloat.self) { geometry in
                        geometry.contentOffset.y + geometry.contentInsets.top
                    } action: { _, offset in
                        gesture.scrollOffsetFromTop = offset
                    }
                    .background {
                        TrackpadSwipeReader(
                            isEnabled: !reorderDragActive && !showCommandPalette,
                            canPull: { gesture.scrollOffsetFromTop <= 0.5 },
                            onSwipe: trackSwipe, onSwipeEnd: finishSwipe,
                            onPull: trackPull, onPullEnd: finishPull
                        )
                    }
                    .simultaneousGesture(panelDragGesture)
                    .overlay(alignment: .top) {
                        PanelPullReadout(gesture: gesture, threshold: Self.pullThreshold)
                    }
                    .transition(tabTravel.transition)
                }
            } else {
                placeholderView
                    .transition(.opacity)
            }
            footerBar
        }
        // Height comes pre-clamped by PanelLayout to what fits below the menu bar.
        .frame(width: isDetached ? nil : layout.width, height: isDetached ? nil : layout.height, alignment: .topLeading)
        .frame(minWidth: isDetached ? layout.width : nil, maxWidth: isDetached ? .infinity : nil,
               minHeight: isDetached ? PanelLayout.minimumHeight : nil, maxHeight: isDetached ? .infinity : nil,
               alignment: .top)
        .onGeometryChange(for: CGFloat.self) { [isDetached] in isDetached ? $0.size.width : 0 } action: { windowWidth = $0 }
        .clipped()
        .accessibilityHidden(showCommandPalette)
        .overlay {
            ZStack {
                if showCommandPalette {
                    Color.black.opacity(0.24)
                        .ignoresSafeArea()
                        .onTapGesture { showCommandPalette = false }
                        .transition(.opacity)
                    CommandPaletteView(
                        items: buildCommandPaletteItems(),
                        onSelect: { item in
                            showCommandPalette = false
                            handleCommandPaletteItem(item)
                        },
                        onDismiss: { showCommandPalette = false }
                    )
                    .padding(.horizontal, 14)
                    .padding(.top, 24)
                    .accessibilityAddTraits(.isModal)
                    .transition(.hisDrop)
                }
            }
            // Summoned from the keyboard and typed into at once, so it is quick in and gone at once.
            .hisAnimation(showCommandPalette ? Motion.press : nil, value: showCommandPalette)
        }
        .onReceive(NotificationCenter.default.publisher(for: .hisingenToggleCommandPalette)) { note in
            // The panel and the dashboard window can both be open; only the one in use answers.
            guard note.object as? Bool ?? false == isDetached else { return }
            showCommandPalette.toggle()
        }
        // Hierarchical styles resolve to the palette, not to the system's vibrant labels:
        // `.secondary` over the panel material blends with whatever window sits behind the
        // panel and measured 3.2 to 3.5:1 over a dark one. `inkMuted` is the token the contrast
        // gate checks, so every `.secondary` and `.tertiary` in the panel inherits its 4.5:1.
        .foregroundStyle(HisingenTheme.ink, HisingenTheme.inkMuted, HisingenTheme.inkMuted)
        .background { HisingenTheme.popoverSurface }
        .opacity(hasMaterialized ? 1 : 0)
        .hisAnimation(Motion.panelArrival, value: hasMaterialized)
        .environment(\.panelVisitID, panelVisit)
        .environment(\.panelRefresh, panelRefresh)
        .environment(\.lastCommandFeedback, lastRemoteCommandFeedback)
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisTextSize(TextSize(rawValue: storedTextSize) ?? .standard)
        .onAppear { hasMaterialized = true }
        .onDisappear { PanelVisitHistory.shared.close(panelVisit) }
        .animation(reduceMotion ? nil : Motion.resize, value: panelLayout)
        .hisAnimation(Motion.entrance, value: setupMode)
        .hisAnimation(Motion.entrance, value: signInRequired)
        .tint(HisingenTheme.accent)
        // Native controls and any text outside the ramp take the house face and scale with Dynamic Type.
        .font(.custom("HelveticaNeue", size: 13, relativeTo: .body))
        // SwiftUI's own date renderings (`Text(date, style: .date)`, FormatStyle in Text) read
        // the environment locale, which is the system region by default; an English UI on a
        // Swedish-region Mac got "19 september 2026". Pin the environment to the same display
        // locale the string formatters use, so every date answers to one policy.
        .environment(\.locale, timeFormat.locale(basedOn: L10n.displayLocale))
        .preferredColorScheme(AppearanceMode(rawValue: storedAppearanceMode)?.colorScheme)
        // A theme or appearance change is a palette swap: nothing moves, only colour interpolates.
        // That makes it the case Reduce Motion should *keep* — a cross-fade is the non-vestibular
        // equivalent of the transition, and hard-cutting nine palettes is exactly the abrupt
        // brightness jump the setting exists to avoid. `hisAnimation` resolves to a short
        // cross-fade under Reduce Motion instead of dropping the animation entirely.
        .hisAnimation(Motion.theme, value: appTheme)
        .hisAnimation(Motion.theme, value: storedAppearanceMode)
        .id(preferences.interfaceLanguage.rawValue)
        // Ambient motion stops when the app is not frontmost. The panel can be kept open behind
        // another window for hours, and the charge line's light, the breathing symbols and the fan
        // all ran whether or not anyone could see them.
        .environment(\.ambientMotionAllowed, isAppActive)
        .environment(\.historyWorkspace, history)
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            isAppActive = true
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didResignActiveNotification)) { _ in
            isAppActive = false
        }
        .onPreferenceChange(ReorderDragActiveKey.self) { reorderDragActive = $0 }
        // Escape closes the panel. The tabs carry their own shortcuts, the footer buttons are
        // reachable, and a panel that traps you in it is the thing a keyboard user notices first.
        .onExitCommand {
            if showCommandPalette { showCommandPalette = false } else { onClose() }
        }
    }

    var retainedDataTransition: AnyTransition {
        .hisPop
    }

    var planLink: ((TabItemID) -> Void)? {
        tabComposition.isVisible(.controls) ? { navigateToPlan($0) } : nil
    }

    var automationPlanLink: ((TabItemID) -> Void)? {
        guard state != nil, tabComposition.visibleItems(for: .controls).contains(.controlsRoutines) else { return nil }
        let hasAutomation = preferences.chargingPlannerReadoutAvailable || preferences.plannerAutoStartEnabled
            || preferences.calendarPreconditioningEnabled
            || !preferences.features.enabled.isDisjoint(with: AppFeature.remoteFeatures)
        return hasAutomation ? planLink : nil
    }

    var carLink: ((TabItemID) -> Void)? {
        tabComposition.isVisible(.info) ? { section in
            carJumpTarget = section
            open(.info)
        } : nil
    }

    var sessionLink: ((String) -> Void)? {
        guard tabComposition.isVisible(.history),
              tabComposition.visibleItems(for: .history).contains(.historyChargingSessions) else { return nil }
        return { navigateToHistory("charging-sessions", session: $0) }
    }

    func navigateToPlan(_ section: TabItemID, location: String? = nil) {
        planJumpTarget = section
        chargeLocationTarget = location
        open(.controls)
    }

    func navigateToHistory(_ section: String, session: String? = nil) {
        historyJumpTarget = section
        historySessionTarget = session
        open(.history)
    }

    func navigateToSettings(_ destination: SettingsDestination) {
        settingsRequest = SettingsPageRequest(page: destination)
        open(.settings)
    }

    func open(_ destination: TabRef) {
        guard tabComposition.isVisible(destination) else { return }
        navigationRevision &+= 1
        withAnimation(tabIndicatorAnimation) { select(destination) }
    }

    func clearNavigation(except tab: TabRef) {
        if tab != .history {
            historyJumpTarget = nil
            historySessionTarget = nil
        }
        if tab != .controls {
            planJumpTarget = nil
            chargeLocationTarget = nil
        }
        if tab != .info { carJumpTarget = nil }
        if tab != .settings { settingsRequest = nil }
    }

    /// One place that writes the selection, so the local mirror and the controller's stored tab
    /// can never disagree.
    ///
    /// The selection is also what puts Settings on screen, for the menu-bar item, the `⌘,`
    /// shortcut and a sign-in that ends inside Settings. There is deliberately no second switch:
    /// a mode and a tab that can each be toggled are two switches for one light, and this UI has
    /// now broken twice from exactly that — once as "pressing Settings jumps to Info", and once
    /// as a gear that did nothing because the resolver refused `.settings`.
    func select(_ tab: TabRef, prepared: Bool = false) {
        if !prepared, tab != currentTab {
            // A click still says which way the row was travelled, over a shorter distance.
            let order = tabComposition.visibleTabs(includingSettings: true)
            let from = order.firstIndex(of: currentTab) ?? 0, to = order.firstIndex(of: tab) ?? 0
            tabTravel.prepare(distance: reduceMotion || from == to ? 0 : (to > from ? 18 : -18),
                              animation: Motion.tabChange)
        }
        if tab == .settings, currentTab != .settings { settingsReturnTab = currentTab }
        clearNavigation(except: tab)
        selectedTab = tab
        tabSelection.wrappedValue = tab
    }

    /// One tab's content.
    ///
    /// A shipped tab renders through its own view, which knows how to lay its cards out and
    /// keeps its own scroll state. A tab the reader built renders through `TabCardStack`, which
    /// draws the cards they placed there from anywhere in the app. Both read the same
    /// composition, so hiding a card takes it out of either.
    @ViewBuilder
    func selectedTabContent(state: VehicleState, tab: TabRef) -> some View {
        switch tab {
        case .builtIn(.vehicle):
            VStack(spacing: HisingenTheme.sectionSpacing) {
                VehicleTabView(layout: TabLayout.resolve(tabComposition, for: tab), context: cardContext(state))
                placedExtras(for: tab, state: state)
            }
            .id(state.identity.vin)
            .transition(tabTravel.transition)

        case .builtIn(.info):
            VStack(spacing: HisingenTheme.sectionSpacing) {
                InfoTabView(state: state, history: history, imageCache: imageCache,
                            reverseGeocoder: reverseGeocoder,
                            onNavigateToHistory: tabComposition.isVisible(.history) ? {
                                navigateToHistory("activity")
                            } : nil,
                            onRemoteCommand: onRemoteCommand,
                            brand: commandBrand,
                            remoteCommandInProgress: remoteCommandInProgress,
                            inFlightCommandID: inFlightRemoteCommandID,
                            onRefresh: onRefresh,
                            diagnostics: diagnostics,
                            layout: TabLayout.resolve(tabComposition, for: tab),
                            initialSection: carJumpTarget,
                            onNavigateToSettings: navigateToSettings,
                            onNavigateToPlan: planLink,
                            onNavigateToChargeLocation: tabComposition.visibleItems(for: .controls).contains(.controlsCharging)
                                ? planLink.map { _ in { navigateToPlan(.controlsCharging, location: $0) } } : nil,
                            onNavigateToLogSection: tabComposition.isVisible(.history) ? { item in
                                switch item {
                                case .historyBatteryHealth: navigateToHistory("battery-health")
                                case .historyAirQuality: navigateToHistory("air-quality")
                                default: navigateToHistory("activity")
                                }
                            } : nil)
                    .id(navigationRevision)
                placedExtras(for: tab, state: state)
            }
            .id(state.identity.vin)
            .transition(tabTravel.transition)

        case .builtIn(.history):
            VStack(spacing: HisingenTheme.sectionSpacing) {
                HistoryDashboardView(state: state, history: history,
                                     initialSection: historyJumpTarget,
                                     layout: TabLayout.resolve(tabComposition, for: tab),
                                     initialChargingSessionID: historySessionTarget, fleet: fleet)
                    .id(navigationRevision)
                placedExtras(for: tab, state: state)
            }
            .id(state.identity.vin)
            .transition(tabTravel.transition)

        case .builtIn(.controls):
            VStack(spacing: HisingenTheme.sectionSpacing) {
                ControlsTabView(state: state,
                                brand: commandBrand,
                                remoteCommandInProgress: remoteCommandInProgress,
                                inFlightCommandID: inFlightRemoteCommandID,
                                imageCache: imageCache,
                                onRemoteCommand: onRemoteCommand,
                                onRefresh: onRefresh,
                                refreshStatus: PanelRefreshStatus(signInRequired: signInRequired, diagnostics: diagnostics),
                                onDismissCommandReceipt: onDismissCommandReceipt,
                                layout: TabLayout.resolve(tabComposition, for: tab),
                                initialSection: planJumpTarget,
                                initialChargeLocationID: chargeLocationTarget,
                                onNavigateToSettings: navigateToSettings,
                                onNavigateToHistory: tabComposition.isVisible(.history) ? {
                                    navigateToHistory("automations")
                                } : nil,
                                onSettingsChanged: onSettingsChanged,
                                fleet: fleet)
                    .id(navigationRevision)
                placedExtras(for: tab, state: state)
            }
            .transition(tabTravel.transition)

        case .builtIn(.settings):
            EmptyView()

        case .custom:
            TabCardStack(tab: tab, context: cardContext(state))
            .id(state.identity.vin)
            .transition(tabTravel.transition)
        }
    }

    func cardContext(_ state: VehicleState) -> CardContext {
        CardContext(
            state: state, preferences: preferences, history: history, reverseGeocoder: reverseGeocoder,
            imageCache: imageCache, brand: commandBrand, cars: cars, activeVin: activeVin, error: error,
            remoteCommandInProgress: remoteCommandInProgress, inFlightCommandID: inFlightRemoteCommandID,
            onRefresh: onRefresh, onRemoteCommand: onRemoteCommand,
            onSelectCar: onSelectCar, onDismissCommandReceipt: onDismissCommandReceipt,
            onVerifyReceipt: { _ in onRefresh() },
            onOpenPlan: planLink, onOpenCar: carLink, onOpenSession: sessionLink
        )
    }

    /// Standalone cards the reader placed on a shipped tab from another tab. They draw with
    /// the same views a tab of their own would use, after that tab's own cards and in the
    /// order the reader arranged them.
    @ViewBuilder
    func placedExtras(for tab: TabRef, state: VehicleState) -> some View {
        let own = tab == .vehicle
            ? TabItemCatalog.nowInlineItems
            : Set(tab.builtIn.map { TabItemCatalog.defaultItems(for: $0) } ?? [])
        let extras = tabComposition.visibleItems(for: tab).filter {
            TabItemCatalog.isStandalone($0) && !own.contains($0)
        }
        if !extras.isEmpty {
            ForEach(extras, id: \.self) { item in
                ComposableCard(item: item, context: cardContext(state), presentation: CardPresentation(
                    viewType: tabComposition.viewType(for: item, on: tab),
                    showsHomePlan: !tabComposition.visibleItems(for: tab).contains(.vehicleHomeCharger)
                ))
            }
        }
    }

    /// The card marks the very first panel session ever. It hides inside Settings and the
    /// setup pass (both already orient the user) and goes away for good on dismissal – or
    /// when the panel closes, which `StatusItemController.popoverDidClose` records.
    var showsFirstLaunchWelcome: Bool {
        !firstLaunchCardDismissed
            && !preferences.hasSeenFirstLaunchWelcome
            && !setupMode
            && !showsSettings
    }

    func dismissFirstLaunchWelcome() {
        firstLaunchCardDismissed = true
        preferences.markFirstLaunchWelcomeSeen()
    }

    var firstLaunchWelcomeCard: some View {
        var details = [L10n.text("Click the car icon in the menu bar any time to open this panel.")]
        if signInRequired {
            details.append(L10n.text("Connect your vehicle account below to get started."))
        }
        return DismissibleNoticeBanner(
            icon: "hand.wave",
            title: L10n.text("Hisingen lives in your menu bar"),
            details: details,
            tint: HisingenTheme.accent,
            onDismiss: dismissFirstLaunchWelcome
        )
        .padding(.horizontal, HisingenTheme.sectionSpacing)
        .padding(.top, HisingenTheme.sectionSpacing)
        .padding(.bottom, 6)
    }

    func retainedDataNotice(_ state: VehicleState, id: RetainedDataNoticeID) -> some View {
        DismissibleNoticeBanner(
            icon: "clock.badge.exclamationmark",
            title: L10n.text("Showing last-known values"),
            details: [state.freshness.retainedDataCategories.map(\.title).joined(separator: ", ")],
            footnote: state.freshness.retainedDataAt.map {
                L10n.format("Source data from %@", Format.relativeAge(since: $0))
            },
            tint: HisingenTheme.semanticWarning,
            containerHelp: L10n.text("The newest provider refresh did not include these fields. Hisingen retained the previous successful readings and labels them here instead of presenting them as live."),
            onDismiss: { dismissedRetainedDataNotice = id }
        )
    }

    /// Names the domains the provider itself reported hours ago. The retained-data banner cannot
    /// say this: nothing was omitted there, the newest refresh carried these values, they are just
    /// not recent.
    func staleReadingNotice(_ state: VehicleState, id: StaleReadingNoticeID) -> some View {
        let titles = id.readings.compactMap { VehicleReading(rawValue: $0)?.title }
        return DismissibleNoticeBanner(
            icon: "clock.arrow.circlepath",
            title: L10n.text("Some readings are from an earlier report"),
            details: [titles.joined(separator: ", ")],
            footnote: id.oldest.map {
                L10n.format("Oldest reading %@", Format.relativeAge(since: $0))
            },
            tint: HisingenTheme.semanticWarning,
            containerHelp: L10n.text("The vehicle reported these values at the time shown, not with this refresh. Hisingen labels them instead of presenting them as current."),
            onDismiss: { dismissedStaleReadingNotice = id }
        )
    }

    /// The reason the session stopped polling, kept on screen while values are still drawn from
    /// the last successful refresh. Dismissal is keyed by the message, so a new failure reopens it
    /// and a relaunch shows it again.
    func signInNotice(_ message: String) -> some View {
        DismissibleNoticeBanner(
            icon: "person.crop.circle.badge.exclamationmark",
            title: L10n.text("Sign in again to keep this up to date"),
            details: [message],
            footnote: nil,
            tint: HisingenTheme.semanticWarning,
            containerHelp: L10n.text("Hisingen cannot refresh until the account is reconnected, so everything below is the last successful reading."),
            action: (L10n.text("Sign In"), { navigateToSettings(.account) }),
            onDismiss: { dismissedSignInNotice = message }
        )
    }


    var tabIndicatorAnimation: Animation? {
        reduceMotion ? nil : Motion.selection
    }

    /// Full-panel mode swaps (dashboard ↔ settings ↔ welcome ↔ setup pass). The
    /// slight scale grounds the entering surface; Reduce Motion keeps the
    /// crossfade and drops the movement.
    var modeTransition: AnyTransition {
        .hisPop
    }

    /// Identity of the active retained-data notice, so its appearance and
    /// replacement animate instead of popping in mid-scroll.
    var noticeIdentity: RetainedDataNoticeID? {
        state.flatMap { RetainedDataNoticeID(state: $0) }
    }

    var tabBar: some View {
        // The bar is the reader's tab list, in their order, including the tabs they built and
        // excluding the ones they hid, with Settings last. Settings is a tab like the others
        // here because it is where the list is managed: a reader who hid every other tab still
        // needs one place that answers "where did everything go?".
        let tabs = tabComposition.visibleTabs()
        let current = currentTab
        return panelHeader(tabs: tabs, current: current)
    }

    func panelHeader(tabs: [TabRef], current: TabRef) -> some View {
        let compact = HisingenTheme.readingWidth < 540
        return HStack(alignment: .center, spacing: compact ? 16 : 28) {
            Text(L10n.text("Hisingen"))
                .hisType(.displaySmall)
                .foregroundStyle(HisingenTheme.ink)
                .lineLimit(1)
                .fixedSize()
                .accessibilityAddTraits(.isHeader)

            ViewThatFits(in: .horizontal) {
                tabButtons(tabs, selected: current, iconsOnly: false, spacing: compact ? 14 : 22)
                    .fixedSize(horizontal: true, vertical: false)
                ScrollViewReader { proxy in
                    ScrollView(.horizontal) {
                        tabButtons(tabs, selected: current, iconsOnly: true, spacing: 10)
                    }
                    .onAppear { proxy.scrollTo(current, anchor: .center) }
                    .onChange(of: current) { _, selected in proxy.scrollTo(selected, anchor: .center) }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            Button {
                onSettings()
            } label: {
                HisSymbol("gearshape")
                    .hisSymbolSize(15)
                    .foregroundStyle(HisingenTheme.ink)
                    .frame(minWidth: 34, minHeight: 44)
                    .overlay(alignment: .bottom) {
                        if current == .settings { tabIndicator }
                    }
                    .contentShape(Rectangle())
            }
            .buttonStyle(.pressable)
            .accessibilityAddTraits(current == .settings ? .isSelected : [])
            .keyboardShortcut(",", modifiers: .command)
            .help(L10n.text("Settings…"))
            .accessibilityLabel(L10n.text("Settings…"))
        }
        .padding(.horizontal, HisingenTheme.sectionSpacing + HisingenTheme.cardPadding)
        .padding(.top, 4)
        .background(alignment: .bottom) { PanelRule() }
        // One focus section for the bar: Tab moves through the tabs and the Settings gear in
        // their visual order, and leaving the last one steps into the tab content below.
        .focusSection()
    }

    func tabButtons(_ tabs: [TabRef], selected: TabRef, iconsOnly: Bool, spacing: CGFloat) -> some View {
        HStack(spacing: spacing) {
            ForEach(Array(tabs.enumerated()), id: \.element) { index, tab in
                let title = tabComposition.title(for: tab)
                Button {
                    NSHapticFeedbackManager.defaultPerformer.perform(.alignment, performanceTime: .now)
                    withAnimation(tabIndicatorAnimation) { select(tab) }
                } label: {
                    Group {
                        if iconsOnly {
                            HisSymbol(tabComposition.symbol(for: tab))
                                .hisSymbolSize(14)
                        } else {
                            Text(title)
                                .hisType(.subhead)
                                .lineLimit(1)
                        }
                    }
                    .foregroundStyle(selected == tab ? HisingenTheme.ink : HisingenTheme.inkMuted)
                    .frame(minWidth: iconsOnly ? 30 : nil, minHeight: 44)
                    .overlay(alignment: .bottom) {
                        if selected == tab { tabIndicator }
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.pressableOutlined)
                .focusEffectDisabled()
                .help(title)
                .accessibilityLabel(title)
                .applyTabShortcut(index: index)
                .accessibilityAddTraits(selected == tab ? .isSelected : [])
                .id(tab)
            }
        }
    }

    /// polestar.com's sub-navigation mark: a 2pt ink underline the width of the label, resting
    /// on the header's rule.
    var tabIndicator: some View {
        Rectangle()
            .fill(HisingenTheme.ink)
            .frame(height: 2)
            .matchedGeometryEffect(id: "tabIndicator", in: tabIndicatorNamespace)
            .accessibilityHidden(true)
    }

    /// Shown while connecting, or when the app has no snapshot to display yet.
    ///
    /// A failure is not a loading state. Printing the error under a spinner that keeps
    /// spinning made "still connecting" and "this failed for good" look identical, and left
    /// the user watching an indicator that would never resolve.
    var placeholderView: some View {
        let status = PanelRefreshStatus(signInRequired: signInRequired, diagnostics: diagnostics)
        return TimelineView(.explicit(status.updates)) { context in
            let reason = status.reason(at: context.date)
            let loading = error == nil && (diagnostics == nil || diagnostics?.refreshInProgress == true)
            VStack(spacing: 12) {
                if loading {
                    ProgressView().controlSize(.regular).accessibilityHidden(true)
                    Text(L10n.format("Connecting to %@…", preferences.activeBrand.displayName))
                        .hisType(.heading)
                } else {
                    Image(systemName: "exclamationmark.triangle.fill")
                        .hisSymbolSize(22)
                        .foregroundStyle(HisingenTheme.semanticWarning)
                        .accessibilityHidden(true)
                    Text(error ?? L10n.text("No vehicle data yet"))
                        .hisType(.body)
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                    if reason == nil {
                        Button(L10n.text("Refresh Now"), action: onRefresh)
                            .buttonStyle(.hisProminent)
                    }
                }
                if let reason, !loading || diagnostics?.networkAvailable == false {
                    Text(reason)
                        .hisType(.body)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
                Button(L10n.text("Open Settings")) { navigateToSettings(.account) }
                    .buttonStyle(.hisSecondary)
            }
            .foregroundStyle(HisingenTheme.ink)
        }
        .padding(.horizontal, HisingenTheme.sectionSpacing)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }


}

private extension View {
    /// ⌘1–⌘9 for the first nine tabs, and nothing for the rest.
    ///
    /// A tab bar that grows with the reader's tabs cannot promise a key for every tab, and
    /// binding an eleventh button to "1" would silently take the shortcut away from the first.
    @ViewBuilder
    func applyTabShortcut(index: Int) -> some View {
        if index < 9 {
            keyboardShortcut(KeyEquivalent(Character("\(index + 1)")), modifiers: .command)
        } else {
            self
        }
    }
}
