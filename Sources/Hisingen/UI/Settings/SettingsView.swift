import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsView: View {
    let notificationPermission: NotificationPermission
    var state: VehicleState? = nil
    var refreshError: String? = nil
    var fleet = FleetSnapshot()
    var database: VehicleDatabase = VehicleDatabase.shared
    var imageCache: CarImageCache = CarImageCache.shared
    /// When Settings is a tab, the panel's tab bar is the navigation and this header is not
    /// drawn. It survives for the full-panel presentation — before sign-in, and for an account
    /// with no snapshot yet — because there is no bar to leave by.
    var showsHeaderBar = true
    let onSettingsChanged: (SettingsChange) -> Void
    let onSignOut: (SignOutSelection) -> Void
    /// A live fleet read for the sign-out confirmation. The `fleet` value is a snapshot taken
    /// when the window was built; a car discovered later must still change the copy.
    var liveFleet: (@MainActor () -> FleetSnapshot)? = nil
    let accountConnection: AccountConnectionModel
    var onTestConnection: (VehicleBrand) async -> ConnectionCheck = { _ in
        ConnectionCheck(success: false, message: L10n.text("Connection testing is not available."), failureKind: nil)
    }

    var updateVersion: String? = nil
    /// Bumped when the account changed outside this view, so the sign-in form reads it again.
    var accountRevision = 0
    var request: SettingsPageRequest? = nil
    var onNavigateToPlan: ((TabItemID) -> Void)? = nil
    var onOpenHistory: (() -> Void)? = nil

    /// The reader's own choice for the sign-in form; nil follows ``signInNeeded``.
    @State private var signInDetailsOpen: Bool?
    @State private var accountProblem: String?
    @State private var pendingDestination: SettingsDestination?
    @State private var chosenSection: SettingsSection?
    /// Where a link or a search result was followed from, newest last.
    @State private var trail: [SettingsSection] = []
    @State private var selectedCar: String?
    @State private var settingsSearchText = ""
    @State private var visibleMatch: String?
    @State private var showEnableRemoteConfirmation = false
    @State private var showsChanged = false
    @State private var prefsTick = 0
    @State private var syncWrite: Task<Void, Never>?
    @State private var syncOffer: SettingsSync.Offer?
    @Environment(\.preferencesStore) private var preferences
    @Environment(\.homeCharging) private var homeCharging

    /// Native text fields and segmented controls must not join an implicit section transition.
    /// AppKit rounds interpolated fitting widths independently, which can briefly invert
    /// SwiftUI's min/max constraints. The moving section indicator carries the continuity while
    /// the destination content swaps at its final geometry.
    private static let sectionSwapTransition: AnyTransition = .identity
    private static let lastSectionKey = "last_settings_section"

    private var history: SettingsChangeHistory { preferences.settingsHistory }

    private var selectedSection: SettingsSection {
        chosenSection ?? preferences.d.string(forKey: Self.lastSectionKey).flatMap(SettingsSection.init(rawValue:)) ?? .overview
    }

    /// The sidebar's choice. Going somewhere by hand ends the trail a link started.
    private var sectionSelection: Binding<SettingsSection> {
        Binding(get: { selectedSection }, set: { section in
            trail = []
            show(section)
        })
    }

    private func show(_ section: SettingsSection) {
        chosenSection = section
        preferences.d.set(section.rawValue, forKey: Self.lastSectionKey)
    }

    private var shortcuts: SettingsShortcuts {
        let available = availableDestinations
        return SettingsShortcuts(
            recent: preferences.recentSettings.filter { available.contains($0) },
            results: isSearching ? visibleDestinations : [],
            open: open,
            clear: {
                preferences.clearRecentSettings()
                prefsTick &+= 1
            }
        )
    }

    private func makeBinder(for target: SettingsDestination) -> PreferenceBinder {
        PreferenceBinder(
            preferences: preferences,
            notify: { change in
                history.record(on: target)
                onSettingsChanged(change)
                settingsDidChange(on: target)
            },
            bump: { settingsDidChange(on: target) }
        )
    }

    private func settingsDidChange(on target: SettingsDestination) {
        preferences.recordSettingsChange(target)
        history.record(on: target)
        prefsTick &+= 1
        scheduleSync()
    }

    /// One file for a run of changes, not one per keystroke.
    private func scheduleSync() {
        guard SettingsSync.folder(in: preferences.d) != nil else { return }
        syncWrite?.cancel()
        syncWrite = Task { [preferences] in
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled else { return }
            // A failure is kept in the preferences and shown on the Overview.
            try? await SettingsSync.write(preferences)
            prefsTick &+= 1
        }
    }

    private func lookForOffer() async { syncOffer = await SettingsSync.offer(for: preferences) }

    private func undo(_ change: SettingsChangeHistory.Change) {
        guard history.undo(change.id, preferences: preferences) else { return }
        settingsWereReplaced()
    }

    private func resetSection() {
        let section = selectedSection
        guard let page = SettingsDestination.allCases.first(where: { $0.section == section }) else { return }
        showsChanged = false
        history.replace(on: page) { SettingsCatalog.reset(section, preferences: preferences) }
        settingsWereReplaced()
    }

    private func settingsWereReplaced() {
        prefsTick &+= 1
        SettingsNotifier.subsystems.forEach(onSettingsChanged)
        scheduleSync()
    }

    private var attention: [SettingsAttention] {
        SettingsAttention.list(.init(
            needsSignIn: signInNeeded,
            brand: preferences.activeBrand.displayName,
            refreshError: refreshError,
            wantsNotifications: preferences.features.contains(.notifications),
            notificationsDenied: notificationPermission == .denied,
            wantsCalendar: preferences.calendarPreconditioningEnabled,
            calendarDenied: !CalendarPreconditioningController.hasCalendarAccess,
            charger: homeCharging?.link ?? .notConfigured,
            chargerIsDirect: homeCharging?.pairing?.source.isDirect == true,
            meter: homeCharging?.houseMeter.link ?? .notConfigured,
            supplierProblem: homeCharging?.tibberProblem,
            sharingFailed: SettingsSync.hasProblem(in: preferences.d),
            otherMac: syncOffer?.name,
            newVersion: updateVersion))
    }

    var body: some View {
        let _ = prefsTick
        let waiting = attention
        GeometryReader { proxy in
            let scale = preferences.textSize.scale
            let showsSidebar = SettingsMetrics.showsSidebar(width: proxy.size.width, textScale: scale)
            let sidebarWidth = min(238, proxy.size.width * 0.28) * min(scale, 1.2)
            VStack(spacing: 10) {
                if showsHeaderBar {
                    headerBar
                }
                if showsSidebar {
                    HStack(spacing: 0) {
                        SettingsSidebar(
                            selection: sectionSelection, searchText: $settingsSearchText,
                            shortcuts: shortcuts, attention: SettingsAttention.counts(waiting)
                        )
                        .frame(width: sidebarWidth)
                        // The sidebar is one focus section read top to bottom, in the order the
                        // sections are listed; the content column is the next one.
                        .focusSection()
                        Divider()
                        settingsContent(waiting, width: proxy.size.width - sidebarWidth, scale: scale)
                    }
                } else {
                    SettingsNavigationBar(
                        selection: sectionSelection, searchText: $settingsSearchText, shortcuts: shortcuts,
                        attention: SettingsAttention.counts(waiting)
                    )
                    .padding(.horizontal, HisingenTheme.sectionSpacing)
                    .focusSection()
                    settingsContent(waiting, width: proxy.size.width, scale: scale)
                }
            }
            .frame(width: proxy.size.width, height: proxy.size.height, alignment: .top)
        }
        .background(HisingenTheme.canvas)
        // What the panel, a menu or a shortcut changed before this opened is not a change made here.
        .onAppear { history.synchronize() }
        .task { await lookForOffer() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            Task { await lookForOffer() }
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisTextSize(preferences.textSize)
        .confirmationDialog(
            L10n.text("Enable every remote-control feature?"),
            isPresented: $showEnableRemoteConfirmation,
            titleVisibility: .visible
        ) {
            Button(L10n.text("Enable Remote Controls")) {
                var updated = preferences.features
                for feature in AppFeature.remoteFeatures {
                    updated.set(feature, enabled: true)
                }
                addFeatures(updated, on: .remoteFeatures)
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Remote features can change charging, climate, locks, windows, and vehicle software. Each command still requires an explicit action."))
        }
    }

    private func addFeatures(_ updated: FeatureSelection, on page: SettingsDestination) {
        preferences.features = updated
        onSettingsChanged(.features)
        settingsDidChange(on: page)
    }

    private var availableDestinations: [SettingsDestination] {
        SettingsDestination.allCases.filter {
            switch $0 {
            case .plannerSettings: preferences.canConfigureChargingPlanner
            case .plannerAlerts: preferences.hasPriceSource
            case .homeCharging, .electricitySupplier, .gridTariff, .houseMeter: homeCharging != nil
            default: true
            }
        }
    }

    private var isSearching: Bool {
        !SettingsDestination.searchTerms(settingsSearchText).isEmpty
    }

    private var visibleDestinations: [SettingsDestination] {
        let destinations = availableDestinations
        guard isSearching else { return destinations.filter { $0.section == selectedSection } }
        let query = SettingsDestination.searchTerms(settingsSearchText)
        return destinations.filter { target in
            SettingsDestination.words(in: target.section.title, satisfy: query) || target.matches(settingsSearchText)
        }
    }

    private static let pageTop = "page-top"

    /// The first card of a page is reached from the top, so the page's name stays in view.
    private func scroll(_ proxy: ScrollViewProxy, to target: SettingsDestination) {
        if target == visibleDestinations.first {
            proxy.scrollTo(Self.pageTop, anchor: .top)
        } else {
            proxy.scrollTo(target, anchor: .top)
        }
    }

    private func open(_ target: SettingsDestination) {
        settingsSearchText = ""
        let available = availableDestinations
        if selectedSection != target.section { trail.append(selectedSection) }
        show(target.section)
        pendingDestination = available.contains(target) ? target : available.first { $0.section == target.section }
    }

    private func goBack() {
        guard let previous = trail.popLast() else { return }
        show(previous)
    }

    /// The section's name, the way back after following a link, and what differs from a new install.
    private var pageHeader: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let previous = trail.last, !isSearching {
                Button(action: goBack) {
                    Label(previous.title, systemImage: "chevron.left").hisType(.label)
                }
                .buttonStyle(.pressable)
                .foregroundStyle(HisingenTheme.inkMuted)
                .keyboardShortcut("[", modifiers: .command)
                .accessibilityLabel(L10n.format("Back to %@", previous.title))
            }
            HStack(alignment: .firstTextBaseline, spacing: 12) {
                Text(isSearching ? L10n.format("Results for “%@”", settingsSearchText) : selectedSection.title)
                    .hisType(.display)
                    .foregroundStyle(HisingenTheme.ink)
                    .lineLimit(2)
                    .accessibilityAddTraits(.isHeader)
                Spacer(minLength: 8)
                if !isSearching { pageActions }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private var pageActions: some View {
        if let last = history.changes.first, last.page.section == selectedSection, history.canUndo(last) {
            Button(L10n.text("Undo")) { undo(last) }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(L10n.format("Undo %@", last.title))
                .accessibilityLabel(L10n.format("Undo %@", last.title))
        }
        let changed = SettingsCatalog.changedNames(in: selectedSection, preferences: preferences)
        if !changed.isEmpty {
            Button(changed.count == 1 ? L10n.text("1 changed") : L10n.format("%d changed", changed.count)) { showsChanged = true }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(L10n.text("Settings on this page that differ from a new installation"))
                .popover(isPresented: $showsChanged, arrowEdge: .bottom) { changedList(changed) }
        }
    }

    private func changedList(_ names: [String]) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("Changed from the default")).hisType(.subhead).foregroundStyle(HisingenTheme.ink)
            ScrollView {
                VStack(alignment: .leading, spacing: 5) {
                    ForEach(names, id: \.self) { Text($0).hisType(.body).foregroundStyle(HisingenTheme.ink) }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 220)
            .fixedSize(horizontal: false, vertical: true)
            Button(L10n.format("Reset %@", selectedSection.title), action: resetSection)
                .buttonStyle(.hisSecondary(HisingenTheme.semanticCritical))
                .controlSize(.small)
            SettingsNote(L10n.text("You can undo this."))
        }
        .padding(16)
        .frame(width: 280)
        .background(HisingenTheme.canvas)
    }

    private func settingsContent(_ waiting: [SettingsAttention], width: CGFloat, scale: CGFloat) -> some View {
        let targets = visibleDestinations
        let column = SettingsMetrics.columnWidth * scale
        let margin = width / scale > 560 ? 28.0 : HisingenTheme.sectionSpacing
        return ScrollViewReader { proxy in
            ScrollView(.vertical) {
                LazyVStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                    pageHeader
                    ForEach(targets) { target in
                        VStack(alignment: .leading, spacing: 10) {
                            if isSearching, targets.first(where: { $0.section == target.section }) == target {
                                Text(target.section.title)
                                    .hisType(.title)
                                    .foregroundStyle(HisingenTheme.ink)
                                    .padding(.top, 8)
                                    .accessibilityAddTraits(.isHeader)
                            }
                            destinationView(target, waiting: waiting)
                                // Pages keep drafts of what they show. After an undo or an import they
                                // start over from the store, except the page that reports the import.
                                .id(target == .backup ? 0 : history.replacements)
                        }
                        .environment(\.matchedSettingLabel, isSearching ? target.matchedLabel(settingsSearchText) : nil)
                        .id(target)
                        .transition(Self.sectionSwapTransition)
                    }

                    if targets.isEmpty {
                        VStack(alignment: .leading, spacing: 10) {
                            SettingsNote(L10n.text("Nothing in Settings matches. Try another word, or look under a section."))
                            Button(L10n.text("Clear Search")) { settingsSearchText = "" }
                                .buttonStyle(.hisSecondary)
                                .controlSize(.small)
                        }
                    }
                }
                .frame(maxWidth: column, alignment: .leading)
                .padding(.horizontal, margin)
                .padding(.vertical, width / scale > 560 ? 24 : HisingenTheme.sectionSpacing)
                .frame(maxWidth: .infinity, alignment: .leading)
                .environment(\.settingsPageTitle, isSearching ? nil : selectedSection.title)
                .environment(\.settingsStacksRows, SettingsMetrics.stacksRows(
                    contentWidth: min(width - margin * 2, column), textScale: scale))
                .id(Self.pageTop)
            }
            .onChange(of: request, initial: true) { _, request in
                if let request { open(request.page) }
            }
            .task(id: pendingDestination) {
                guard let pendingDestination else { return }
                await Task.yield()
                guard !Task.isCancelled else { return }
                scroll(proxy, to: pendingDestination)
                self.pendingDestination = nil
            }
            .onChange(of: settingsSearchText) { _, text in
                guard isSearching, let first = visibleDestinations.first else { return }
                if let label = first.matchedLabel(text), visibleMatch == label {
                    proxy.scrollTo(label, anchor: .center)
                } else {
                    scroll(proxy, to: first)
                }
            }
            .onPreferenceChange(VisibleSettingLabel.self) { visibleMatch = $0 }
            .onChange(of: visibleMatch) { _, label in
                guard isSearching, let label,
                      label == visibleDestinations.first?.matchedLabel(settingsSearchText) else { return }
                proxy.scrollTo(label, anchor: .center)
            }
            .onChange(of: selectedSection) { _, _ in
                if isSearching { settingsSearchText = "" }
                guard pendingDestination == nil, let first = visibleDestinations.first else { return }
                scroll(proxy, to: first)
            }
        }
        // The destination cards are the last focus section, in `SettingsDestination` order.
        .focusSection()
    }

    @ViewBuilder
    private func destinationView(_ target: SettingsDestination, waiting: [SettingsAttention]) -> some View {
        let binder = makeBinder(for: target)
        switch target {
        case .overview:
            VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                SettingsOverviewCard(attention: waiting, fleet: fleet, preferences: preferences, open: open, onUndo: undo)
                if let homeCharging {
                    SettingsServiceOverview(
                        model: homeCharging, meter: homeCharging.houseMeter,
                        brands: VehicleBrand.allCases.filter(preferences.hasResumableSession),
                        activeBrand: preferences.activeBrand, failures: state?.providerReport?.serviceFailures ?? [],
                        zone: preferences.electricityPriceZone, testAccount: onTestConnection,
                        signIn: { onSettingsChanged(.reauthenticate($0)) }, open: open,
                        phoneAlerts: preferences.phoneAlertsEnabled)
                }
            }
        case .account:
            accountCard
        case .remoteAuthorization:
            SettingsRemoteAuthorizationCard(binder: binder)
        case .garage:
            SettingsFleetCard(fleet: fleet, imageCache: imageCache, binder: binder, selection: $selectedCar)
        case .vehicleReferences:
            if let vin = SettingsFleetCard.resolved(selectedCar, vins: fleet.vehicles(orderedBy: preferences.garageVehicleOrder),
                                                    active: preferences.vin) {
                SettingsVehicleReferencesCard(
                    state: vin == state?.identity.vin ? state : fleet.snapshot(for: vin), vin: vin, binder: binder)
                    .id(vin)
            }
        case .appearance:
            SettingsAppearanceCard(
                state: state, imageCache: imageCache, binder: binder,
                group: .themes, onOpenGarage: { open(.garage) }
            )
        case .vehicleAppearance:
            SettingsAppearanceCard(state: state, imageCache: imageCache, binder: binder, group: .vehicle)
        case .textSize:
            SettingsAppearanceCard(state: state, imageCache: imageCache, binder: binder, group: .text)
        case .menuBar:
            SettingsMenuBarCard(state: state, binder: binder)
        case .panel:
            SettingsAppearanceCard(state: state, imageCache: imageCache, binder: binder, group: .panel)
        case .general:
            SettingsDisplayCard(binder: binder)
        case .startup:
            SettingsStartupCard(binder: binder)
        case .shortcuts:
            SettingsHotkeysSection(binder: binder)
        case .electricity:
            VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                if let homeCharging {
                    SettingsElectricityWithSupplier(model: homeCharging, binder: binder, state: state)
                } else {
                    SettingsElectricityCard(binder: binder, state: state)
                }
                SettingsChargingFeesCard(binder: binder, pairings: homeCharging?.pairings ?? [])
                if homeCharging != nil, !isSearching {
                    NavigationRow(title: L10n.text("Manage Connections")) { open(.account) }
                        .settingsNavigationRow()
                }
            }
        case .plannerSettings:
            let action: (() -> Void)? = onNavigateToPlan.map { navigate in { navigate(.controlsRoutines) } }
            SettingsChargingPlannerCard(binder: binder, onOpenAutomation: action)
        case .homeCharging:
            if let homeCharging {
                SettingsHomeChargingCard(model: homeCharging, state: state, fleet: fleet, binder: binder)
            }
        case .electricitySupplier:
            if let homeCharging {
                SettingsTibberCard(model: homeCharging, preferences: binder.preferences)
            }
        case .gridTariff:
            if let homeCharging {
                VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                    SettingsGridTariffCard(model: homeCharging, onOpenSupplier: { open(.electricitySupplier) })
                    if preferences.marketCountry == .sweden, SettingsDemandPeaksCard.isUseful(homeCharging) {
                        SettingsDemandPeaksCard(model: homeCharging, binder: binder)
                    }
                }
            }
        case .houseMeter:
            VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                if let homeCharging { SettingsHouseMeterCard(meter: homeCharging.houseMeter) }
                SettingsEvccCard(preferences: binder.preferences)
            }
        case .tabLayout:
            SettingsTabsAndCardsCard(
                binder: binder, state: state, refreshError: refreshError,
                onOpenFeatureSettings: { open(SettingsDestination.owner(of: $0)) },
                onOpenCardSettings: { open($0) }
            )
        case .nowControls:
            SettingsNowControls(binder: binder, state: state)
        case .chargingLayout:
            SettingsChargingStatOrderCard(binder: binder)
        case .vehicleData:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                if !isSearching { featureQuickActions }
                SettingsVehicleDataCard(state: state, binder: binder)
            }
        case .remoteFeatures:
            SettingsRemoteControlsCard(
                state: state, binder: binder, onOpenAuthorization: { open(.remoteAuthorization) }
            )
        case .vehicleCapabilities:
            SettingsCapabilityMatrixCard(state: state)
        case .automation:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                if let onNavigateToPlan {
                    NavigationRow(title: L10n.text("Open Plan Automations")) { onNavigateToPlan(.controlsRoutines) }
                        .settingsNavigationRow()
                } else {
                    CalendarPreconditioningSettingsCard(binder: binder, fleet: fleet)
                    if preferences.chargingPlannerReadoutAvailable || preferences.plannerAutoStartEnabled {
                        SettingsCard(L10n.text("Charging Planner")) { PlannerAutoStartControl(binder: binder) }
                    }
                }
                // Scheduled actions, location triggers and the fleet broadcast have no Plan-tab
                // home; they are configured here whichever surface the reader is in.
                AutomationSettingsCards(binder: binder, fleet: fleet, state: state, database: database)
            }
        case .notifications:
            SettingsNotificationsCard(notificationPermission: notificationPermission, state: state, binder: binder, onOpen: open)
        case .plannerAlerts:
            SettingsPlannerAlertsCard(binder: binder)
        case .privacy:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                SettingsPermissionsCard(notifications: notificationPermission, open: open)
                SettingsPrivacyCard(binder: binder)
            }
        case .localData:
            SettingsDatabaseCard(
                state: state,
                fleet: fleet,
                database: database,
                imageCache: imageCache,
                onExportDiagnosticLogs: { onSettingsChanged(.exportDiagnosticLogs) },
                onPresentationChanged: {
                    binder.bump()
                    binder.notify(.presentation)
                },
                onOpenHistory: onOpenHistory
            )
        case .backup:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                SettingsActionsCard(binder: binder, offer: syncOffer) { Task { await lookForOffer() } }
                AutomaticBackupCard(database: database, defaults: preferences.d, keychain: preferences.keychain)
                SettingsSQLiteBackupCard(database: database, defaults: preferences.d, keychain: preferences.keychain, onRestore: { onSettingsChanged(.presentation) })
            }
        case .updates:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                SettingsUpdatesCard(binder: binder, availableVersion: updateVersion)
                SettingsVersionFooter()
            }
        }
    }

    private var headerBar: some View {
        HStack {
            Button {
                onSettingsChanged(.closeSettings)
            } label: {
                Label(L10n.text("Back"), systemImage: "chevron.left")
                    .hisType(.label, weight: .semibold)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)

            Text(L10n.text("Settings"))
                .hisType(.heading, weight: .bold)
                .foregroundStyle(HisingenTheme.ink)
                .accessibilityAddTraits(.isHeader)

            Spacer()
        }
        .padding(.horizontal, HisingenTheme.sectionSpacing)
        .padding(.top, 2)
        // Back and the title are the first focus section; the sidebar comes next.
        .focusSection()
    }

    private var accountCard: some View {
        SettingsCard(L10n.text("Account"), accessory: {
            Button(L10n.text("Add Account"), action: addAccount)
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        }, content: {
            SettingsAccountList(onSettingsChanged: onSettingsChanged).id(accountRevision)
            if let accountProblem { InlineValidationLabel(message: accountProblem).padding(.vertical, 6) }
            DisclosureGroup(isExpanded: Binding(
                get: { signInDetailsOpen ?? signInNeeded },
                set: { signInDetailsOpen = $0 }
            )) {
                AccountCredentialsForm(
                    style: .compact,
                    onSettingsChanged: onSettingsChanged,
                    onTestConnection: onTestConnection,
                    model: accountConnection
                )
                .id(accountRevision)
                .padding(.vertical, 10)
            } label: {
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.text("Sign-in details"))
                        .hisType(.body)
                        .foregroundStyle(HisingenTheme.ink)
                    if !signInNeeded {
                        SettingsNote(L10n.text("Signed in. Open to change brand, test the connection or sign in again."))
                            .multilineTextAlignment(.leading)
                    }
                }
                .padding(.vertical, SettingsMetrics.rowPadding)
            }
            .overlay(alignment: .bottom) { PanelRule() }
            if canSignOut {
                SettingsSignOutButton(
                    binder: makeBinder(for: .account),
                    onSignOut: onSignOut,
                    fleetProvider: liveFleet ?? { fleet }
                )
                .padding(.top, 14)
            }
        })
    }

    private var canSignOut: Bool {
        let brand = preferences.activeBrand
        return accountConnection.isConnected(brand) || preferences.hasSessionToken(for: brand)
    }

    private func addAccount() {
        do {
            try preferences.accountStore.addAccount(brand: preferences.activeBrand, label: "")
            accountProblem = nil
            signInDetailsOpen = true
            onSettingsChanged(.accountAdded)
        } catch {
            accountProblem = L10n.text("The account could not be added.")
        }
    }

    /// The form opens by itself for an account that cannot refresh on its own: a new one, or one whose
    /// session ran out. A working account shows its status and keeps the form one press away.
    private var signInNeeded: Bool {
        accountConnection.health(for: preferences.activeBrand, isActiveBrand: true, lastCheck: nil) != .active
    }

    /// Each of these only adds. A shortcut that also switched things off would take away remote
    /// controls the reader had chosen.
    private var featureQuickActions: some View {
        let chosen = preferences.features
        let recommended = chosen.adding(FeatureSelection.default.enabled)
        let readings = chosen.adding(AppFeature.safeBulkEnableCases)
        let hasRemotes = AppFeature.remoteFeatures.allSatisfy { chosen.contains($0) }
        return SettingsCard(L10n.text("Quick Setup"), note: L10n.text("These turn things on and leave the rest as it is.")) {
            quickSetup(L10n.text("Recommended data"), L10n.text("What Hisingen starts with on a new Mac"),
                       isOn: recommended == chosen) { addFeatures(recommended, on: .vehicleData) }
            quickSetup(L10n.text("Everything that only reads"), L10n.text("All vehicle data, no remote controls"),
                       isOn: readings == chosen) { addFeatures(readings, on: .vehicleData) }
            quickSetup(L10n.text("Remote Controls"), L10n.text("Lock, climate, charging and the rest"),
                       button: L10n.text("Turn On…"), isOn: hasRemotes) { showEnableRemoteConfirmation = true }
        }
    }

    @ViewBuilder
    private func quickSetup(_ title: String, _ detail: String, button: String = L10n.text("Turn On"), isOn: Bool,
                            action: @escaping () -> Void) -> some View {
        if isOn {
            SettingsRow(title, detail: detail) {
                Text(L10n.text("On")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            }
        } else {
            SettingsActionRow(title: title, detail: detail, button: button, action: action)
        }
    }
}
