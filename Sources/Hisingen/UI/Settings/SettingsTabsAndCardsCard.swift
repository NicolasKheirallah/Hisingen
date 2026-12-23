import CoreTransferable
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings editor for tab order, card placement, and visibility.
@MainActor
struct SettingsTabsAndCardsCard: View {
    let binder: PreferenceBinder
    var state: VehicleState?
    var refreshError: String?
    var onOpenFeatureSettings: ((AppFeature) -> Void)? = nil
    var onOpenCardSettings: ((SettingsDestination) -> Void)? = nil

    @AppStorage("settings.tabs.selectedKey") private var selectedTabKey = TabRef.vehicle.storageKey
    @Environment(\.homeCharging) private var homeCharging
    @State private var searchText = ""
    @State private var showAddItems = false
    @State private var renamingTabID: String?
    @State private var renameText = ""
    @State private var showNewTabSheet = false
    @State private var newTabName = ""
    @State private var newTabSymbol = CustomTab.symbolChoices[0]
    @State private var pendingTabDeletion: TabRef?
    @State private var pendingHide: PendingHide?

    /// A layout change held back until the reader has seen what relies on the hidden readings.
    private struct PendingHide {
        var composition: TabComposition
        var lost: Set<AppFeature>
        var affected: [DataDependency]
    }

    /// The last tab this pane was looking at. The selection is a stored key rather than a
    /// `@State` so reopening Settings returns to the tab the reader was arranging.
    private var selectedTab: TabRef {
        let saved = TabRef(storageKey: selectedTabKey) ?? .vehicle
        return tabList.contains(saved) ? saved : .vehicle
    }

    private var prefs: PreferencesStore { binder.preferences }
    private var composition: TabComposition { prefs.tabComposition }

    private func save(_ updated: TabComposition) {
        let lost = composition.shownFeatures.subtracting(updated.shownFeatures)
            .intersection(prefs.features.enabled)
        let affected = DataDependency.affected(by: lost, inUse: prefs.dataDependenciesInUse)
        guard affected.isEmpty else {
            pendingHide = PendingHide(composition: updated, lost: lost, affected: affected)
            return
        }
        apply(updated)
    }

    private func finishHide(stoppingReads: Bool) {
        guard let pending = pendingHide else { return }
        pendingHide = nil
        apply(pending.composition)
        if stoppingReads,
           prefs.stopFetchingUnusedFeatures(pending.lost, keeping: pending.composition.shownFeatures) {
            binder.bump()
            binder.notify(.features)
        }
    }

    private func apply(_ updated: TabComposition) {
        prefs.tabComposition = updated
        binder.bump()
        binder.notify(.presentation)
    }

    private var simpleModeRow: some View {
        VStack(alignment: .leading, spacing: 6) {
            Picker(L10n.text("Mode"), selection: Binding(
                get: { prefs.simpleMode },
                set: { prefs.simpleMode = $0; binder.bump(); binder.notify(.presentation) })) {
                Text(L10n.text("Full")).tag(false)
                Text(L10n.text("Simple")).tag(true)
            }
            .pickerStyle(.segmented)
            .fixedSize()
            if prefs.simpleMode {
                Text(L10n.text("Simple mode shows a short set of cards with every warning. Your own layout is kept for Full mode."))
                    .hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
        .settingsMatch(L10n.text("Mode"))
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 12) {
                simpleModeRow
                if !prefs.simpleMode {
                    header
                    SavedLayoutsView(binder: binder).settingsMatch(L10n.text("Saved layouts"))
                    wideCardLayoutRow
                    tabStrip
                    Divider().opacity(HisingenTheme.dividerOpacity)

                    if selectedTab == .settings {
                        settingsTabNotice
                    } else {
                        // `tabControls` ends with the card list. Rendering `itemRows` again here drew
                        // every card twice.
                        tabControls
                    }
                }
            }
        }
        .sheet(isPresented: $showAddItems) {
            TabItemPickerSheet(
                tab: selectedTab,
                composition: composition,
                isCustomTab: selectedTab.customID != nil,
                homeChargerSignedIn: homeCharging?.isSignedIn == true,
                onAdd: { item in
                    var updated = composition
                    updated.addItem(item, to: selectedTab)
                    save(updated)
                },
                onDone: { showAddItems = false }
            )
        }
        .sheet(isPresented: $showNewTabSheet) { newTabSheet }
        .confirmationDialog(
            L10n.text("Hide this card?"),
            isPresented: Binding(get: { pendingHide != nil }, set: { if !$0 { pendingHide = nil } }),
            titleVisibility: .visible, presenting: pendingHide
        ) { _ in
            Button(L10n.text("Hide and Keep Reading")) { finishHide(stoppingReads: false) }
            Button(L10n.text("Hide and Stop Reading"), role: .destructive) { finishHide(stoppingReads: true) }
            Button(L10n.text("Cancel"), role: .cancel) { pendingHide = nil }
        } message: { pending in
            Text(L10n.format("No other card shows this data. If Hisingen stops reading it, these may lose input: %@.",
                             pending.affected.map(\.title).joined(separator: ", ")))
        }
        .confirmationDialog(
            L10n.text("Delete this tab?"),
            isPresented: Binding(get: { pendingTabDeletion != nil },
                                 set: { if !$0 { pendingTabDeletion = nil } }),
            presenting: pendingTabDeletion
        ) { tab in
            Button(L10n.text("Delete Tab"), role: .destructive) {
                var updated = composition
                if let id = tab.customID { updated.removeCustomTab(id) }
                save(updated)
                if selectedTab == tab { selectedTabKey = TabRef.vehicle.storageKey }
                pendingTabDeletion = nil
            }
            Button(L10n.text("Cancel"), role: .cancel) { pendingTabDeletion = nil }
        } message: { tab in
            Text(L10n.format("“%@” and its card arrangement will be removed. The cards themselves stay available on the tabs they came from.", composition.title(for: tab)))
        }
    }

    // MARK: - Header

    private var header: some View {
        VStack(alignment: .leading, spacing: 6) {
            CardHeader(symbol: "rectangle.3.group", title: L10n.text("Tabs & Cards"), color: HisingenTheme.chartInfo)
            Text(L10n.text("Choose which cards each tab shows and in what order. Manage data requests in Features."))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    // MARK: - Tab strip

    private var wideCardLayoutRow: some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Card Layout"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("How mid-size cards flow on wide panels"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker(L10n.text("Card Layout"), selection: binder(\.wideCardLayout, .presentation)) {
                ForEach(WideCardLayout.allCases, id: \.self) { layout in
                    Text(layout.title).tag(layout)
                }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(maxWidth: 160)
        }
    }

    private var tabStrip: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 6) {
                ForEach(tabList, id: \.self) { tab in
                    tabChip(tab)
                }

                Button {
                    newTabName = ""
                    newTabSymbol = CustomTab.symbolChoices[0]
                    showNewTabSheet = true
                } label: {
                    Image(systemName: "plus")
                        .hisType(.micro, weight: .semibold)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 6)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.pressable)
                .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 0, style: .continuous))
                .help(L10n.text("New tab"))
                .accessibilityLabel(L10n.text("New tab"))

                if !composition.tabOrder.isEmpty {
                    Button {
                        var updated = composition
                        updated.resetTabOrder()
                        save(updated)
                    } label: {
                        Image(systemName: "arrow.uturn.backward")
                            .hisType(.micro, weight: .semibold)
                            .padding(.horizontal, 7)
                            .padding(.vertical, 6)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.pressable)
                    .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 0, style: .continuous))
                    .help(L10n.text("Restore Tab Order"))
                    .accessibilityLabel(L10n.text("Restore Tab Order"))
                }
            }
            .padding(.horizontal, 1)
        }
        .hisAnimation(Motion.selection, value: selectedTab)
        .hisAnimation(Motion.cardChange, value: composition.tabOrder)
    }

    /// Every tab, in the reader's order, with Settings last. Hidden tabs stay in this list so
    /// they can be shown again from here.
    private var tabList: [TabRef] {
        composition.orderedTabs() + [.settings]
    }

    /// One chip in the strip. Settings gets no reorder affordances at all: it never takes part
    /// in the order, so offering a drag, a move action or a drop target would be a control that
    /// silently does nothing.
    @ViewBuilder
    private func tabChip(_ tab: TabRef) -> some View {
        let selected = selectedTab == tab
        let hidden = tab.builtIn?.isHideable == true && !composition.isVisible(tab)
        let chip = Button {
            withAnimation(Motion.resolve(Motion.selection)) { selectedTabKey = tab.storageKey }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: composition.symbol(for: tab)).hisType(.micro)
                Text(composition.title(for: tab))
                    .hisType(.caption, weight: selected ? .semibold : .regular)
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
                if hidden {
                    Image(systemName: "eye.slash").hisType(.nano)
                        .accessibilityHidden(true)
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 5)
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .foregroundStyle(selected ? HisingenTheme.accent : .secondary)
        .background(
            selected ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.04),
            in: RoundedRectangle(cornerRadius: 0, style: .continuous)
        )
        .opacity(hidden && !selected ? 0.65 : 1)
        .accessibilityAddTraits(selected ? .isSelected : [])
        .accessibilityValue(hidden ? L10n.text("Hidden") : "")
        .contextMenu { tabContextMenu(tab) }

        if tab == .settings {
            chip
        } else {
            chip
                .accessibilityAction(named: L10n.text("Move Left")) { moveTab(tab, -1) }
                .accessibilityAction(named: L10n.text("Move Right")) { moveTab(tab, 1) }
                .draggable(TabDragPayload(tab: tab)) {
                    Label(composition.title(for: tab), systemImage: composition.symbol(for: tab))
                        .hisType(.caption)
                        .padding(4)
                }
                .dropDestination(for: TabDragPayload.self) { payload, _ in
                    // Settings is never a drag source, so it cannot be a target either: it takes
                    // no part in the order.
                    guard let first = payload.first, first.tab != tab, first.tab != .settings else {
                        return false
                    }
                    var updated = composition
                    updated.moveTab(first.tab, onto: tab)
                    save(updated)
                    return true
                }
        }
    }

    @ViewBuilder
    private func tabContextMenu(_ tab: TabRef) -> some View {
        if tab != .settings {
            Button(L10n.text("Move to First")) { moveTabToFirst(tab) }
                .disabled(!composition.canMoveTab(tab, by: -1))
            Button(L10n.text("Move Left")) { moveTab(tab, -1) }
                .disabled(!composition.canMoveTab(tab, by: -1))
            Button(L10n.text("Move Right")) { moveTab(tab, 1) }
                .disabled(!composition.canMoveTab(tab, by: 1))
            Divider()
        }
        if let builtIn = tab.builtIn, builtIn.isHideable {
            Button(composition.isVisible(tab) ? L10n.text("Hide Tab") : L10n.text("Show Tab")) {
                var updated = composition
                updated.setTab(builtIn, shown: !updated.isVisible(tab))
                save(updated)
                if !updated.isVisible(tab) {
                    selectedTabKey = (updated.visibleTabs().first ?? .vehicle).storageKey
                }
            }
        }
        if let id = tab.customID {
            Button(L10n.text("Rename")) {
                renameText = composition.customTab(id)?.name ?? ""
                renamingTabID = id
            }
            Button(L10n.text("Duplicate")) {
                var updated = composition
                _ = updated.duplicateCustomTab(id)
                save(updated)
            }
            Divider()
            Button(L10n.text("Delete Tab"), role: .destructive) { pendingTabDeletion = tab }
        }
        if tab == .settings {
            Text(L10n.text("Settings always stays available"))
        }
    }

    private var settingsTabNotice: some View {
        Text(L10n.text("Settings is where tabs are managed, so it cannot be hidden or rearranged."))
            .hisType(.caption)
            .foregroundStyle(.secondary)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.vertical, 8)
    }

    // MARK: - Per-tab controls

    private var tabControls: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                Image(systemName: composition.symbol(for: selectedTab))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                Text(composition.title(for: selectedTab))
                    .hisType(.label, weight: .semibold)
                if selectedTab != .settings { tabOptions(selectedTab) }
                Spacer()
                HStack(spacing: 4) {
                    Text(L10n.text("Enabled"))
                    Text(L10n.format("%d of %d cards", enabledCount, totalCount))
                }
                .hisType(.micro)
                .foregroundStyle(.secondary)
                .accessibilityElement(children: .combine)
            }

            if selectedTab.customID != nil, let id = selectedTab.customID, let tab = composition.customTab(id) {
                customTabEditor(tab)
                Text(L10n.text("A tab of your own draws the cards that stand on their own: the vehicle cards and the remote controls. Cards that own a tab's own state (history charts, the Info section bars) stay on the tab they came from."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            HStack(spacing: 6) {
                Button {
                    showAddItems = true
                } label: {
                    Label(L10n.text("Add Cards…"), systemImage: "plus.circle")
                        .hisType(.micro, weight: .medium)
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)

                Menu {
                    Button(L10n.text("Show All")) { setAllItems(shown: true) }
                    Button(L10n.text("Hide All")) { setAllItems(shown: false) }
                        .disabled(!composition.renderableItems(for: selectedTab).contains {
                            composition.shows($0, on: selectedTab)
                        })
                } label: {
                    HStack(spacing: 4) {
                        Text(L10n.text("Show or Hide All")).hisType(.label)
                        Image(systemName: "chevron.down").hisType(.micro)
                    }
                    .frame(minHeight: 28)
                }
                .menuStyle(.button)
                .buttonStyle(.pressable)
                .menuIndicator(.hidden)
                .fixedSize()

                Spacer()

                if let builtIn = selectedTab.builtIn {
                    Button {
                        var updated = composition
                        let shipped = TabItemCatalog.defaultItems(for: builtIn)
                        updated.setItems(shipped, for: selectedTab)
                        updated.clearViewTypes(on: selectedTab)
                        for entry in shipped { updated.setItem(entry, shown: true, on: selectedTab) }
                        save(updated)
                    } label: {
                        Label(L10n.text("Reset Tab"), systemImage: "arrow.uturn.backward")
                            .hisType(.micro, weight: .medium)
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .help(L10n.text("Restores this tab's original cards and order."))
                } else {
                    Button(role: .destructive) {
                        pendingTabDeletion = selectedTab
                    } label: {
                        Label(L10n.text("Delete Tab"), systemImage: "trash")
                            .hisType(.micro, weight: .medium)
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                }
            }

            searchField

            itemRows
        }
    }

    private func customTabEditor(_ tab: CustomTab) -> some View {
        HStack(spacing: 6) {
            if renamingTabID == tab.id {
                HisTextField(L10n.text("Tab name"), text: $renameText)
                    .controlSize(.small)
                    .onSubmit {
                        var updated = composition
                        updated.rename(tab.id, to: renameText)
                        save(updated)
                        renamingTabID = nil
                    }
                Button(L10n.text("Done")) {
                    var updated = composition
                    updated.rename(tab.id, to: renameText)
                    save(updated)
                    renamingTabID = nil
                }
                .controlSize(.small)
            } else {
                Text(L10n.text("Name"))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                Button(tab.name) {
                    renameText = tab.name
                    renamingTabID = tab.id
                }
                .buttonStyle(.pressable)
                .hisType(.micro, weight: .medium)
                .help(L10n.text("Rename this tab"))
            }
            Spacer()
            symbolPicker(for: tab)
        }
    }

    private func symbolLabel(_ symbol: String) -> String {
        switch symbol {
        case "square.grid.2x2": return L10n.text("Tab icon: Grid")
        case "bolt.car": return L10n.text("Tab icon: Electric car")
        case "car.side": return L10n.text("Tab icon: Car")
        case "bolt": return L10n.text("Tab icon: Lightning bolt")
        case "batteryblock": return L10n.text("Tab icon: Battery")
        case "thermometer.medium": return L10n.text("Tab icon: Thermometer")
        case "location": return L10n.text("Tab icon: Location arrow")
        case "chart.xyaxis.line": return L10n.text("Tab icon: Line chart")
        case "chart.pie": return L10n.text("Tab icon: Pie chart")
        case "powerplug": return L10n.text("Tab icon: Power plug")
        case "lock": return L10n.text("Tab icon: Lock")
        case "fan": return L10n.text("Tab icon: Fan")
        case "wind": return L10n.text("Tab icon: Wind")
        case "road.lanes": return L10n.text("Tab icon: Road")
        case "gauge.with.needle": return L10n.text("Tab icon: Gauge")
        case "wrench.and.screwdriver": return L10n.text("Tab icon: Tools")
        // No longer offered in the picker, but a tab saved with it still needs a spoken name.
        case "sparkles": return L10n.text("Tab icon: Sparkles")
        case "shield.lefthalf.filled": return L10n.text("Tab icon: Shield")
        case "star": return L10n.text("Tab icon: Star")
        case "leaf": return L10n.text("Tab icon: Leaf")
        case "speedometer": return L10n.text("Tab icon: Speedometer")
        case "calendar": return L10n.text("Tab icon: Calendar")
        case "clock": return L10n.text("Tab icon: Clock")
        case "mappin.and.ellipse": return L10n.text("Tab icon: Map pin")
        default: return L10n.text("Tab icon")
        }
    }

    private func symbolPicker(for tab: CustomTab) -> some View {
        Menu {
            ForEach(CustomTab.symbolChoices, id: \.self) { symbol in
                Button {
                    var updated = composition
                    updated.setSymbol(symbol, for: tab.id)
                    save(updated)
                } label: {
                    Label(symbolLabel(symbol), systemImage: symbol)
                }
            }
        } label: {
            Image(systemName: tab.symbol).hisType(.micro)
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help(L10n.text("Tab icon"))
        .accessibilityLabel(L10n.text("Tab icon"))
    }

    private var searchField: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass").hisType(.micro).foregroundStyle(.secondary)
            TextField(L10n.text("Filter cards"), text: $searchText)
                .textFieldStyle(.plain)
                .hisType(.micro)
            if !searchText.isEmpty {
                Button { searchText = "" } label: {
                    Image(systemName: "xmark.circle.fill").hisType(.micro).foregroundStyle(.secondary)
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(L10n.text("Clear Search"))
            }
        }
        .padding(.horizontal, 7)
        .padding(.vertical, 5)
        .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 0, style: .continuous))
    }

    // MARK: - Rows

    private var tabItems: [TabItemID] {
        let items = composition.renderableItems(for: selectedTab)
        return items.filter { id in
            guard let item = TabItemCatalog.item(id) else { return searchText.isEmpty }
            return SettingsDestination.matches(item, query: searchText)
        }
    }

    private var itemRows: some View {
        VStack(spacing: 3) {
            if tabItems.isEmpty {
                Text(searchText.isEmpty
                     ? L10n.text("This tab has no cards yet. Use Add Cards to place some.")
                     : L10n.text("No cards match this filter."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.vertical, 8)
            }
            ForEach(tabItems, id: \.self) { item in
                row(item)
            }
        }
    }

    private func cardSettingsButton(
        _ destination: SettingsDestination, action: @escaping (SettingsDestination) -> Void
    ) -> some View {
        NavigationRow(title: destination.title) { action(destination) }
            .padding(.top, 3)
    }

    private func availability(_ item: TabItemID) -> TabItemAvailability {
        if item == .vehicleHero, selectedTab == .vehicle { return .drawable }
        return TabItemAvailability.of(item, state: state,
                                      enabledFeatures: prefs.features.enabled,
                                      plannerAvailable: prefs.chargingPlannerReadoutAvailable,
                                      homeChargerSignedIn: homeCharging?.isSignedIn == true)
    }

    private func hasNoWarnings(_ item: TabItemID) -> Bool {
        guard let state else { return false }
        switch item {
        case .vehicleAttention:
            return refreshError == nil && state.freshness.dataWarnings.isEmpty
        case .vehicleExceptions:
            return ExceptionsCard.attentionRows(
                state: state, features: prefs.features,
                dismissedSoftwareEventIdentifier: prefs.dismissedSoftwareEventIdentifier(for: state.identity.vin)
            ).isEmpty
        default:
            return false
        }
    }

    private func row(_ item: TabItemID) -> some View {
        let entry = TabItemCatalog.item(item)
        let kind = entry?.kind ?? .card
        let isHeader = kind == .header
        let shown = composition.shows(item, on: selectedTab)
        let index = composition.renderableItems(for: selectedTab).firstIndex(of: item)
        let isExtra = isPlacedExtra(item)
        let base = HStack(spacing: 8) {
            Image(systemName: "line.3.horizontal")
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
                .frame(width: 24, height: 28)
                .contentShape(Rectangle())
                .opacity(isHeader || isExtra ? 0 : 1)
                .help(L10n.text("Drag to reorder"))
                .accessibilityHidden(true)
            Image(systemName: TabItemCatalog.symbol(item))
                .hisType(.body)
                .foregroundStyle(shown ? .secondary : .tertiary)
                .frame(width: 16)

            VStack(alignment: .leading, spacing: 1) {
                HStack(spacing: 4) {
                    Text(TabItemCatalog.title(item))
                        .hisType(.label, weight: .medium)
                        .foregroundStyle(shown ? .primary : .secondary)
                    if isHeader {
                        chip(L10n.text("Pinned to top"))
                    } else if let source = entry?.sourceTab, source != (selectedTab.builtIn ?? source) {
                        chip(source.title)
                    }
                    if shown {
                        switch availability(item) {
                        case .switchedOff:
                            if let feature = entry?.feature {
                                if let onOpenFeatureSettings {
                                    Button {
                                        onOpenFeatureSettings(feature)
                                    } label: {
                                        chip(L10n.text("Data off"), warning: true)
                                    }
                                    .buttonStyle(.pressable)
                                    .help(feature.title)
                                } else {
                                    chip(L10n.text("Data off"), warning: true).help(feature.title)
                                }
                            } else {
                                chip(L10n.text("Data off"), warning: true)
                            }
                        case .notReported:
                            chip(L10n.text("Not reported"))
                        case .notSupported:
                            chip(L10n.text("Not supported"))
                        case .notSignedIn:
                            chip(L10n.text("Sign in required"), warning: true)
                        case .drawable:
                            if hasNoWarnings(item) {
                                chip(L10n.text("No warnings reported"))
                            }
                        }
                    }
                }
                Text(entry?.detail ?? "")
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)
                if item.defaultHistoryPageSize != nil {
                    historyPageSizePicker(for: item)
                        .padding(.top, 3)
                }
                if !CardSection.sections(of: item).isEmpty, composition.viewType(for: item, on: selectedTab) == .full {
                    cardSectionsMenu(for: item)
                        .padding(.top, 3)
                }
                if CardViewSupport.choices(for: item, on: selectedTab).count > 1 {
                    cardViewPicker(for: item)
                        .padding(.top, 3)
                }
                if let onOpenCardSettings {
                    if item == .vehicleHero {
                        cardSettingsButton(.nowControls, action: onOpenCardSettings)
                    } else if item == .vehicleCharging {
                        cardSettingsButton(.chargingLayout, action: onOpenCardSettings)
                    }
                }
            }

            Spacer(minLength: 6)

            Button {
                var updated = composition
                updated.setItem(item, shown: !shown, on: selectedTab)
                save(updated)
            } label: {
                Image(systemName: shown ? "eye" : "eye.slash")
                    .hisType(.body)
                    .foregroundStyle(shown ? HisingenTheme.ink : HisingenTheme.inkMuted)
                    .frame(minWidth: 28, minHeight: 28)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.pressable)
            .help(shown ? L10n.text("Hide from this tab") : L10n.text("Show on this tab"))
            .accessibilityLabel(L10n.text("Enabled"))
            .accessibilityValue(shown ? L10n.text("On") : L10n.text("Off"))
            .accessibilityHint(shown ? L10n.text("Hide from this tab") : L10n.text("Show on this tab"))

            Menu {
                if !isHeader, !isExtra {
                    Button(L10n.text("Move to Top")) { moveToTop(item) }
                        .disabled(index == topCardIndex || topCardIndex == nil)
                    Button(L10n.text("Move Up")) { moveBy(item, -1) }
                        .disabled(!composition.canMove(item, in: selectedTab, by: -1))
                    Button(L10n.text("Move Down")) { moveBy(item, 1) }
                        .disabled(!composition.canMove(item, in: selectedTab, by: 1))
                    Divider()
                }
                if let source = entry?.sourceTab, selectedTab.builtIn != source {
                    Button(L10n.format("Move to %@", source.title)) {
                        var updated = composition
                        updated.removeItem(item, from: selectedTab)
                        updated.addItem(item, to: .builtIn(source))
                        save(updated)
                    }
                } else if selectedTab.customID != nil, let source = entry?.sourceTab {
                    Text(L10n.format("Belongs to %@", source.title))
                }
                Button(L10n.text("Remove from This Tab"), role: .destructive) {
                    var updated = composition
                    updated.removeItem(item, from: selectedTab)
                    save(updated)
                }
            } label: {
                Image(systemName: "ellipsis").hisType(.body)
                    .frame(width: 28, height: 28).contentShape(Rectangle())
            }
            .menuStyle(.button)
            .buttonStyle(.pressable)
            .menuIndicator(.hidden)
            .fixedSize()
            .frame(minWidth: 28, minHeight: 28)
            .help(L10n.text("Card options"))
            .accessibilityLabel(L10n.text("Card options"))
        }
        .padding(.vertical, 3)
        .padding(.horizontal, 4)
        .opacity(shown ? 1.0 : 0.55)
        .contentShape(Rectangle())

        // A card placed from another tab draws below this tab's own cards, so it has no
        // position among them to drag into. Hiding, removing and moving it back home still
        // work; reordering it here would describe an order the tab does not draw.
        return Group {
            if isExtra {
                base
            } else {
                base
                    .draggable(TabItemDragPayload(item: item)) {
                        Label(TabItemCatalog.title(item), systemImage: TabItemCatalog.symbol(item))
                            .hisType(.caption)
                            .padding(4)
                    }
                    .dropDestination(for: TabItemDragPayload.self) { payload, _ in
                        guard let first = payload.first, first.item != item else { return false }
                        var updated = composition
                        updated.move(first.item, onto: item, in: selectedTab)
                        save(updated)
                        return true
                    }
            }
        }
    }

    /// A card placed on a shipped tab from another tab. It draws below that tab's own cards,
    /// so it keeps no reorder position among them.
    private func isPlacedExtra(_ item: TabItemID) -> Bool {
        guard let builtIn = selectedTab.builtIn else { return false }
        return !TabItemCatalog.defaultItems(for: builtIn).contains(item)
    }

    private func historyPageSizePicker(for item: TabItemID) -> some View {
        Picker(L10n.text("Rows per page"), selection: Binding(
            get: { prefs.historyPageSize(for: item) },
            set: { size in
                prefs.setHistoryPageSize(size, for: item)
                binder.bump()
                binder.notify(.panelLayout)
            }
        )) {
            ForEach(TabItemID.historyPageSizes, id: \.self) { size in
                Text(Format.count(size)).tag(size)
            }
        }
        .pickerStyle(.menu)
        .controlSize(.small)
        .hisType(.label)
        .accessibilityLabel(L10n.format("%@ · %@", TabItemCatalog.title(item), L10n.text("Rows per page")))
    }

    /// Which parts the card shows, the same on every tab it is placed on.
    private func cardSectionsMenu(for item: TabItemID) -> some View {
        Menu(L10n.text("Show in card")) {
            ForEach(CardSection.sections(of: item), id: \.self) { section in
                Toggle(section.title, isOn: Binding(
                    get: { prefs.showsCardSection(section) },
                    set: { shown in
                        prefs.setCardSection(section, shown: shown)
                        binder.bump()
                        binder.notify(.panelLayout)
                    }
                ))
            }
        }
        .controlSize(.small)
        .hisType(.label)
        .fixedSize()
        .accessibilityLabel(L10n.format("%@ · %@", TabItemCatalog.title(item), L10n.text("Show in card")))
    }

    /// The form this placement draws. Offered only where the tab can draw both forms; a card
    /// whose summary links to the tab it is already on keeps the full form.
    private func cardViewPicker(for item: TabItemID) -> some View {
        HStack(spacing: 6) {
            Text(L10n.text("Card view"))
                .hisType(.micro)
                .foregroundStyle(.secondary)
            Picker(L10n.text("Card view"), selection: Binding(
                get: { composition.viewType(for: item, on: selectedTab) },
                set: { type in
                    var updated = composition
                    updated.setViewType(type, for: item, on: selectedTab)
                    save(updated)
                }
            )) {
                ForEach(CardViewSupport.choices(for: item, on: selectedTab), id: \.self) { type in
                    Text(type.title).tag(type)
                }
            }
            .pickerStyle(.menu)
            .labelsHidden()
            .controlSize(.small)
            .hisType(.label)
            .accessibilityLabel(L10n.format("%@ · %@", TabItemCatalog.title(item), L10n.text("Card view")))
        }
    }

    private func chip(_ text: String, warning: Bool = false) -> some View {
        Text(text)
            .hisType(.nano, weight: .semibold)
            .padding(.horizontal, 4)
            .padding(.vertical, 1)
            .background(
                (warning ? HisingenTheme.semanticWarning : Color.primary).opacity(warning ? 0.14 : 0.06),
                in: RoundedRectangle(cornerRadius: 0)
            )
            .foregroundStyle(warning ? HisingenTheme.semanticWarning : Color.secondary)
    }

    // MARK: - Mutation

    /// Index of the first card, which is where "Move to Top" means. Headers stay above it:
    /// dropping a chart above the period picker would change what the picker appears to control.
    private var topCardIndex: Int? {
        composition.renderableItems(for: selectedTab)
            .firstIndex { TabItemCatalog.item($0)?.isCard == true }
    }

    private func moveToTop(_ item: TabItemID) {
        guard let target = topCardIndex else { return }
        var items = composition.renderableItems(for: selectedTab)
        guard let from = items.firstIndex(of: item) else { return }
        items.remove(at: from)
        items.insert(item, at: min(target, items.count))
        var updated = composition
        updated.setItems(items, for: selectedTab)
        save(updated)
    }

    private func setAllItems(shown: Bool) {
        var updated = composition
        for item in composition.renderableItems(for: selectedTab) { updated.setItem(item, shown: shown, on: selectedTab) }
        save(updated)
    }

    private func moveBy(_ item: TabItemID, _ offset: Int) {
        var updated = composition
        updated.move(item, in: selectedTab, by: offset)
        save(updated)
    }

    /// The selected tab's own actions: moving, hiding, renaming. The same menu a right-click on its
    /// chip opens, here so a keyboard reaches it.
    private func tabOptions(_ tab: TabRef) -> some View {
        Menu {
            tabContextMenu(tab)
        } label: {
            Image(systemName: "ellipsis").hisType(.body)
                    .frame(width: 28, height: 28).contentShape(Rectangle())
        }
        .menuStyle(.button)
        .buttonStyle(.pressable)
        .menuIndicator(.hidden)
        .fixedSize()
        .frame(minWidth: 28, minHeight: 28)
        .help(L10n.text("Tab options"))
        .accessibilityLabel(L10n.text("Tab options"))
    }

    private func moveTab(_ tab: TabRef, _ offset: Int) {
        var updated = composition
        updated.moveTab(tab, by: offset)
        save(updated)
    }

    private func moveTabToFirst(_ tab: TabRef) {
        var updated = composition
        updated.moveTabToFirst(tab)
        save(updated)
    }

    // MARK: - Counts

    /// The card rows only. Headers are strips, not cards, and a count that included them made
    /// a tab with one card and one header read as "2 of 2 cards".
    private var cardItems: [TabItemID] {
        composition.renderableItems(for: selectedTab)
            .filter { TabItemCatalog.item($0)?.isCard == true }
    }

    private var enabledCount: Int { cardItems.filter { composition.shows($0, on: selectedTab) }.count }

    private var totalCount: Int { cardItems.count }

    // MARK: - Sheets

    private var newTabSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("New Tab")).hisType(.heading, weight: .semibold)
            Text(L10n.text("Give it a name and an icon, then choose the cards to put on it."))
                .hisType(.caption)
                .foregroundStyle(.secondary)

            HisTextField(L10n.text("Tab name"), text: $newTabName)
                .onSubmit(createTab)

            ScrollView {
                LazyVGrid(columns: Array(repeating: GridItem(.fixed(30), spacing: 6), count: 6), spacing: 6) {
                    ForEach(CustomTab.symbolChoices, id: \.self) { symbol in
                        Button {
                            newTabSymbol = symbol
                        } label: {
                            Image(systemName: symbol)
                                .hisType(.body)
                                .frame(width: 26, height: 26)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.pressable)
                        .foregroundStyle(newTabSymbol == symbol ? HisingenTheme.accent : .secondary)
                        .background(
                            newTabSymbol == symbol ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.04),
                            in: RoundedRectangle(cornerRadius: 0, style: .continuous)
                        )
                        .accessibilityLabel(symbolLabel(symbol))
                        .accessibilityAddTraits(newTabSymbol == symbol ? .isSelected : [])
                    }
                }
                .padding(.vertical, 2)
            }
            .frame(maxHeight: 120)

            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { showNewTabSheet = false }
                Button(L10n.text("Create")) { createTab() }
                    .buttonStyle(.hisProminent)
                    .disabled(newTabName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(16)
        .frame(width: 300)
    }

    private func createTab() {
        var updated = composition
        let tab = updated.addCustomTab(name: newTabName, symbol: newTabSymbol)
        save(updated)
        selectedTabKey = tab.storageKey
        showNewTabSheet = false
    }
}

/// A dragged tab. Carries the reference rather than a position, for the same reason the dragged
/// card carries its id: the order can change under the drag, and hidden tabs still hold places
/// in it, so a position would point at the wrong tab.
struct TabDragPayload: Codable, Transferable, Hashable {
    let tab: TabRef

    static var transferRepresentation: some TransferRepresentation {
        CodableRepresentation(contentType: .hisingenTab)
    }
}

extension UTType {
    static let hisingenTab = UTType(exportedAs: "io.kheirallah.hisingen.tab", conformingTo: .data)
}

/// A dragged card. Carries the catalog id rather than an index, because the visible order can
/// change under the drag (filtering, another card moved) and an index would then point at the
/// wrong card.
struct TabItemDragPayload: Codable, Transferable, Hashable {
    let item: TabItemID

    static var transferRepresentation: some TransferRepresentation {
        CodableRepresentation(contentType: .hisingenTabItem)
    }
}

extension UTType {
    static let hisingenTabItem = UTType(exportedAs: "io.kheirallah.hisingen.tab-item", conformingTo: .data)
}
