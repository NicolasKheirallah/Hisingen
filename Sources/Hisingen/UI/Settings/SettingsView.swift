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

    var destination: SettingsDestination? = nil
    var onNavigateToPlan: ((TabItemID) -> Void)? = nil
    var onOpenHistory: (() -> Void)? = nil

    /// The reader's own choice for the sign-in form; nil follows ``signInNeeded``.
    @State private var signInDetailsOpen: Bool?
    @State private var connectionsOpen: [SettingsDestination: Bool] = [:]
    @State private var pendingDestination: SettingsDestination?
    @State private var focusPlannerAlerts = false
    @State private var selectedSettingsSection = SettingsSection.all
    @State private var settingsSearchText = ""
    @State private var visibleMatch: String?
    @State private var showEnableRemoteConfirmation = false
    @State private var prefsTick = 0
    @Environment(\.preferencesStore) private var preferences
    @Environment(\.homeCharging) private var homeCharging

    /// Native text fields and segmented controls must not join an implicit section transition.
    /// AppKit rounds interpolated fitting widths independently, which can briefly invert
    /// SwiftUI's min/max constraints. The moving section indicator carries the continuity while
    /// the destination content swaps at its final geometry.
    private static let sectionSwapTransition: AnyTransition = .identity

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
            notify: onSettingsChanged,
            bump: {
                preferences.recordSettingsChange(target)
                prefsTick &+= 1
            }
        )
    }

    var body: some View {
        let _ = prefsTick
        VStack(spacing: 10) {
            if showsHeaderBar {
                headerBar
            }
            if HisingenTheme.readingWidth >= (showsHeaderBar ? 800 : 600) {
                HStack(spacing: 0) {
                    SettingsSidebar(
                        selection: $selectedSettingsSection,
                        searchText: $settingsSearchText, shortcuts: shortcuts
                    )
                    .frame(width: HisingenTheme.layoutWidth < 800 ? 186 : 238)
                    // The sidebar is one focus section read top to bottom, in the order the
                    // sections are listed; the content column is the next one.
                    .focusSection()
                    Divider()
                    settingsContent
                }
            } else {
                SettingsNavigationBar(
                    selection: $selectedSettingsSection,
                    searchText: $settingsSearchText, shortcuts: shortcuts
                )
                .padding(.horizontal, HisingenTheme.sectionSpacing)
                .focusSection()
                settingsContent
            }
        }
        .frame(maxWidth: showsHeaderBar ? HisingenTheme.layoutWidth : .infinity, maxHeight: .infinity)
        .background(HisingenTheme.canvas)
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
                preferences.features = updated
                prefsTick &+= 1
                onSettingsChanged(.features)
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Remote features can change charging, climate, locks, windows, and vehicle software. Each command still requires an explicit action."))
        }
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
        guard isSearching else {
            return destinations.filter {
                let matchesSection = selectedSettingsSection == .all || $0.section == selectedSettingsSection
                switch $0 {
                case .plannerAlerts: return matchesSection && focusPlannerAlerts
                case .notifications: return matchesSection && !focusPlannerAlerts
                default: return matchesSection
                }
            }
        }

        let query = SettingsDestination.searchTerms(settingsSearchText)
        return destinations.filter { target in
            let names = SettingsDestination.searchTerms(target.section.title)
            let matchesSection = query.allSatisfy { term in names.contains { $0.hasPrefix(term) } }
            if target == .plannerAlerts && matchesSection { return false }
            return matchesSection || target.matches(settingsSearchText)
        }
    }

    /// A service's sign-in, closed until it needs attention, is asked for, or a search lands on it.
    private func connection<Content: View>(_ target: SettingsDestination, open needsAttention: Bool,
                                           @ViewBuilder content: @escaping () -> Content) -> some View {
        DisclosureGroup(isExpanded: Binding(
            get: { isSearching || (connectionsOpen[target] ?? needsAttention) },
            set: { connectionsOpen[target] = $0 }
        )) {
            content().padding(.top, 8)
        } label: {
            Text(target.title)
                .hisType(.subhead, weight: .medium)
                .foregroundStyle(HisingenTheme.ink)
        }
        .padding(.horizontal, HisingenTheme.cardPadding)
    }

    private func open(_ target: SettingsDestination) {
        connectionsOpen[target] = true
        settingsSearchText = ""
        let available = availableDestinations
        focusPlannerAlerts = target == .plannerAlerts && available.contains(target)
        selectedSettingsSection = target.section
        pendingDestination = available.contains(target) ? target : available.first { $0.section == target.section }
    }

    private var settingsContent: some View {
        ScrollViewReader { proxy in
            ScrollView(.vertical) {
                LazyVStack(spacing: HisingenTheme.sectionSpacing) {
                    ForEach(visibleDestinations) { target in
                        destinationView(target)
                            .environment(\.matchedSettingLabel, target.matchedLabel(settingsSearchText))
                            .id(target)
                            .transition(Self.sectionSwapTransition)
                    }

                    if visibleDestinations.isEmpty {
                        ContentUnavailableView(
                            L10n.text("No Settings Found"),
                            systemImage: "magnifyingglass",
                            description: Text(L10n.text("Try a different search term or choose All."))
                        )
                        .padding(.vertical, 30)
                    }
                }
                .padding(HisingenTheme.sectionSpacing)
                .frame(maxWidth: .infinity)
            }
            .onChange(of: destination, initial: true) { _, target in
                if let target { open(target) }
            }
            .task(id: pendingDestination) {
                guard let pendingDestination else { return }
                await Task.yield()
                guard !Task.isCancelled else { return }
                proxy.scrollTo(pendingDestination, anchor: .top)
                self.pendingDestination = nil
            }
            .onChange(of: settingsSearchText) { _, text in
                guard isSearching, let first = visibleDestinations.first else { return }
                if let label = first.matchedLabel(text), visibleMatch == label {
                    proxy.scrollTo(label, anchor: .center)
                } else {
                    proxy.scrollTo(first, anchor: .top)
                }
            }
            .onPreferenceChange(VisibleSettingLabel.self) { visibleMatch = $0 }
            .onChange(of: visibleMatch) { _, label in
                guard let label, label == visibleDestinations.first?.matchedLabel(settingsSearchText) else { return }
                proxy.scrollTo(label, anchor: .center)
            }
            .onChange(of: selectedSettingsSection) { _, _ in
                if isSearching { settingsSearchText = "" }
                guard pendingDestination == nil else { return }
                focusPlannerAlerts = false
                guard let first = visibleDestinations.first else { return }
                proxy.scrollTo(first, anchor: .top)
            }
        }
        // The destination cards are the last focus section, in `SettingsDestination` order.
        .focusSection()
    }

    @ViewBuilder
    private func destinationView(_ target: SettingsDestination) -> some View {
        let binder = makeBinder(for: target)
        switch target {
        case .account:
            accountCard
        case .remoteAuthorization:
            SettingsRemoteAuthorizationCard(binder: binder)
        case .garage:
            SettingsFleetCard(fleet: fleet, imageCache: imageCache, binder: binder)
        case .vehicleReferences:
            SettingsVehicleReferencesCard(state: state, binder: binder)
        case .appearance:
            SettingsAppearanceCard(
                state: state, imageCache: imageCache, binder: binder,
                group: .themes, onOpenGarage: { open(.garage) }
            )
        case .vehicleAppearance:
            SettingsAppearanceCard(state: state, imageCache: imageCache, binder: binder, group: .vehicle)
        case .menuBar:
            SettingsAppearanceCard(state: state, imageCache: imageCache, binder: binder, group: .menuBar)
        case .panel:
            SettingsAppearanceCard(state: state, imageCache: imageCache, binder: binder, group: .panel)
        case .general:
            SettingsDisplayCard(binder: binder)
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
                }
            }
        case .plannerSettings:
            let action: (() -> Void)? = onNavigateToPlan.map { navigate in { navigate(.controlsRoutines) } }
            SettingsChargingPlannerCard(binder: binder, onOpenAutomation: action)
        case .homeCharging:
            if let homeCharging {
                connection(target, open: SettingsServiceOverview.needsAttention(homeCharging.link)) {
                    SettingsHomeChargingCard(model: homeCharging, state: state, fleet: fleet, binder: binder)
                }
            }
        case .electricitySupplier:
            if let homeCharging {
                connection(target, open: homeCharging.tibberProblem != nil) {
                    SettingsTibberCard(model: homeCharging, preferences: binder.preferences)
                }
            }
        case .gridTariff:
            if let homeCharging {
                SettingsGridTariffCard(
                    model: homeCharging,
                    onOpenSupplier: isSearching ? { open(.electricitySupplier) } : nil
                )
                if binder.preferences.marketCountry == .sweden {
                    SettingsDemandPeaksCard(model: homeCharging, preferences: binder.preferences)
                }
            }
        case .houseMeter:
            connection(target, open: homeCharging.map { SettingsServiceOverview.needsAttention($0.houseMeter.link) } ?? false) {
                VStack(spacing: HisingenTheme.sectionSpacing) {
                    if let homeCharging { SettingsHouseMeterCard(meter: homeCharging.houseMeter) }
                    SettingsEvccCard(preferences: binder.preferences)
                }
            }
        case .tabLayout:
            SettingsTabsAndCardsCard(
                binder: binder, state: state, refreshError: refreshError,
                onOpenFeatureSettings: { open(SettingsDestination.owner(of: $0)) },
                onOpenCardSettings: { open($0) }
            )
        case .nowControls:
            Card { SettingsNowControls(binder: binder, state: state) }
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
                } else {
                    CalendarPreconditioningSettingsCard(binder: binder, fleet: fleet)
                    if preferences.chargingPlannerReadoutAvailable || preferences.plannerAutoStartEnabled {
                        Card { PlannerAutoStartControl(binder: binder) }
                    }
                }
                // Scheduled actions, location triggers and the fleet broadcast have no Plan-tab
                // home; they are configured here whichever surface the reader is in.
                AutomationSettingsCards(binder: binder, fleet: fleet, state: state, database: database)
            }
        case .notifications, .plannerAlerts:
            VStack(alignment: .leading, spacing: 8) {
                if target == .plannerAlerts {
                    NavigationRow(title: L10n.text("All Notifications")) { open(.notifications) }
                }
                SettingsNotificationsCard(
                    notificationPermission: notificationPermission,
                    state: state,
                    binder: binder,
                    plannerAlertsOnly: target == .plannerAlerts
                )
            }
        case .privacy:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                SettingsPermissionsCard(notifications: notificationPermission, open: open)
                    .settingsMatch(L10n.text("System permissions"))
                SettingsPrivacyCard(binder: binder)
            }
        case .localData:
            SettingsDatabaseCard(
                state: state,
                fleet: fleet,
                database: database,
                imageCache: imageCache,
                onExportDiagnosticLogs: { onSettingsChanged(.exportDiagnosticLogs) },
                onPresentationChanged: { onSettingsChanged(.presentation) },
                onOpenHistory: onOpenHistory
            )
        case .backup:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                SettingsActionsCard(binder: binder)
                AutomaticBackupCard(database: database, defaults: preferences.d, keychain: preferences.keychain)
                SettingsSQLiteBackupCard(database: database, defaults: preferences.d, keychain: preferences.keychain, onRestore: { onSettingsChanged(.presentation) })
            }
        case .updates:
            VStack(spacing: HisingenTheme.sectionSpacing) {
                SettingsUpdatesCard(binder: binder)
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
        Card {
            VStack(alignment: .leading, spacing: 12) {
                CardHeader(
                    symbol: "person.crop.circle",
                    title: L10n.text("Account"),
                    color: HisingenTheme.accent
                )
                SettingsAccountList(onSettingsChanged: onSettingsChanged)
                if let homeCharging {
                    SettingsServiceOverview(model: homeCharging, meter: homeCharging.houseMeter,
                                            provider: preferences.electricityProvider.title,
                                            brands: VehicleBrand.allCases.filter(preferences.hasResumableSession),
                                            activeBrand: preferences.activeBrand,
                                            failures: state?.providerReport?.serviceFailures ?? [],
                                            zone: preferences.electricityPriceZone,
                                            testAccount: onTestConnection,
                                            signIn: { onSettingsChanged(.reauthenticate($0)) },
                                            open: open,
                                            phoneAlerts: preferences.phoneAlertsEnabled)
                        .settingsMatch(L10n.text("Connected Services"))
                }
                Divider().opacity(HisingenTheme.dividerOpacity)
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
                    .padding(.top, 10)
                } label: {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(L10n.text("Sign-in details"))
                            .hisType(.body, weight: .medium)
                            .foregroundStyle(HisingenTheme.ink)
                        if !signInNeeded {
                            Text(L10n.text("Signed in. Open to change brand, test the connection or sign in again."))
                                .hisType(.label)
                                .foregroundStyle(HisingenTheme.inkMuted)
                                .multilineTextAlignment(.leading)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                }
                .disclosureGroupStyle(WholeRowDisclosureStyle())
                Divider().opacity(HisingenTheme.dividerOpacity)
                SettingsSignOutButton(
                    binder: makeBinder(for: .account),
                    onSignOut: onSignOut,
                    fleetProvider: liveFleet ?? { fleet }
                )
            }
        }
    }

    /// The form opens by itself for an account that cannot refresh on its own: a new one, or one whose
    /// session ran out. A working account shows its status and keeps the form one press away.
    private var signInNeeded: Bool {
        accountConnection.health(for: preferences.activeBrand, isActiveBrand: true, lastCheck: nil) != .active
    }

    private var featureQuickActions: some View {
        HStack(spacing: 8) {
            // Both bulk actions are additive. Each used to *assign* a whole new selection, so
            // "Recommended" switched off all eight remote-control features for a reader who had
            // them on, and "Enable All Safe Features" — labelled and iconed as purely additive —
            // turned every remote control off by construction, because that is what its set
            // excludes. A convenience action may add; it may not silently take away.
            Button {
                preferences.features = preferences.features
                    .adding(FeatureSelection.default.enabled)
                prefsTick &+= 1
                onSettingsChanged(.features)
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "checkmark.seal.fill")
                    Text(L10n.text("Add Recommended"))
                }
                .hisType(.label, weight: .semibold)
                .frame(maxWidth: .infinity, minHeight: 26)
            }
            .buttonStyle(.hisProminent(HisingenTheme.accent))
            .controlSize(.small)

            Button {
                preferences.features = preferences.features
                    .adding(AppFeature.safeBulkEnableCases)
                prefsTick &+= 1
                onSettingsChanged(.features)
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "checkmark.circle")
                    Text(L10n.text("Add All Safe Features"))
                }
                .hisType(.label, weight: .medium)
                .frame(maxWidth: .infinity, minHeight: 26)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)

            Button {
                showEnableRemoteConfirmation = true
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "key.horizontal")
                    Text(L10n.text("Enable Remote Controls"))
                }
                .hisType(.label, weight: .medium)
                .frame(maxWidth: .infinity, minHeight: 26)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }
}
