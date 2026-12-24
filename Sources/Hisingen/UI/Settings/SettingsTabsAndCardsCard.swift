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
    @State private var showsPreview = false
    @State private var renamingTabID: String?
    @State private var renameText = ""
    @State private var showNewTabSheet = false
    @State private var newTabName = ""
    @State private var newTabSymbol = CustomTab.symbolChoices[0]
    @State private var pendingTabDeletion: TabRef?
    @State private var pendingHide: PendingHide?
    /// The arrangement before a button that changed the whole tab at once.
    @State private var taken: (message: String, before: TabComposition)?
    @Environment(\.settingsStacksRows) private var stacks

    /// A layout change held back until the reader has seen what relies on the hidden readings.
    private struct PendingHide {
        var composition: TabComposition
        var lost: Set<AppFeature>
        var affected: [DataDependency]
        var message: String?
    }

    /// The last tab this pane was looking at. The selection is a stored key rather than a
    /// `@State` so reopening Settings returns to the tab the reader was arranging.
    private var selectedTab: TabRef {
        let saved = TabRef(storageKey: selectedTabKey) ?? .vehicle
        return tabList.contains(saved) ? saved : .vehicle
    }

    private var prefs: PreferencesStore { binder.preferences }
    private var composition: TabComposition { prefs.tabComposition }

    /// `message` names a change the reader can take back in one press.
    private func save(_ updated: TabComposition, undoMessage message: String? = nil) {
        let lost = composition.shownFeatures.subtracting(updated.shownFeatures)
            .intersection(prefs.features.enabled)
        let affected = DataDependency.affected(by: lost, inUse: prefs.dataDependenciesInUse)
        guard affected.isEmpty else {
            pendingHide = PendingHide(composition: updated, lost: lost, affected: affected, message: message)
            return
        }
        apply(updated, message: message)
    }

    private func finishHide(stoppingReads: Bool) {
        guard let pending = pendingHide else { return }
        pendingHide = nil
        apply(pending.composition, message: pending.message)
        if stoppingReads,
           prefs.stopFetchingUnusedFeatures(pending.lost, keeping: pending.composition.shownFeatures) {
            binder.bump()
            binder.notify(.features)
        }
    }

    private func apply(_ updated: TabComposition, message: String?) {
        let before = composition
        prefs.tabComposition = updated
        taken = message.map { ($0, before) }
        binder.bump()
        binder.notify(.presentation)
    }

    private func saveUndoable(_ updated: TabComposition, message: String) {
        guard updated != composition else { return }
        save(updated, undoMessage: message)
    }

    var body: some View {
        SettingsCard(L10n.text("Tabs & Cards"),
                     note: L10n.text("Choose which cards each tab shows and in what order. Which data Hisingen fetches is set under Data & Controls.")) {
            SettingsPickerRow(
                L10n.text("Mode"),
                detail: prefs.simpleMode
                    ? L10n.text("Simple mode shows a short set of cards with every warning. Your own layout is kept for Full mode.") : nil,
                selection: binder(\.simpleMode, .presentation), options: [false, true]
            ) { $0 ? L10n.text("Simple") : L10n.text("Full") }
            if !prefs.simpleMode {
                SavedLayoutsView(binder: binder).settingsMatch(L10n.text("Saved layouts"))
                SettingsPickerRow(L10n.text("Card Layout"), detail: L10n.text("How mid-size cards flow on wide panels"),
                                  selection: binder(\.wideCardLayout, .presentation), options: WideCardLayout.allCases) { $0.title }
                tabStrip.padding(.vertical, 14)
                if let taken {
                    SettingsNotice(symbol: "arrow.uturn.backward", title: taken.message, tint: HisingenTheme.accent,
                                   button: L10n.text("Undo")) {
                        save(taken.before)
                    }
                    .padding(.bottom, 12)
                    .transition(.hisDrop)
                }
                if selectedTab == .settings { settingsTabNotice } else { tabControls }
            }
        }
        .hisAnimation(Motion.layout, value: taken?.message)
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

    // MARK: - Tab strip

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
                        .hisType(.label, weight: .semibold)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 6)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.pressable)
                .help(L10n.text("New tab"))
                .accessibilityLabel(L10n.text("New tab"))

                if !composition.tabOrder.isEmpty {
                    Button {
                        var updated = composition
                        updated.resetTabOrder()
                        save(updated)
                    } label: {
                        Image(systemName: "arrow.uturn.backward")
                            .hisType(.label, weight: .semibold)
                            .padding(.horizontal, 7)
                            .padding(.vertical, 6)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.pressable)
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
                Text(composition.title(for: tab))
                    .hisType(.subhead, weight: selected ? .semibold : .regular)
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
                if hidden {
                    Image(systemName: "eye.slash").hisType(.micro)
                        .accessibilityHidden(true)
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 5)
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .foregroundStyle(selected ? HisingenTheme.ink : HisingenTheme.inkMuted)
        .overlay(alignment: .bottom) {
            Rectangle().fill(selected ? HisingenTheme.ink : Color.clear).frame(height: 2).accessibilityHidden(true)
        }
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
                    Label(composition.title(for: tab), hisSymbol: composition.symbol(for: tab))
                        .hisType(.label)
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
            .hisType(.label)
            .foregroundStyle(HisingenTheme.inkMuted)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.vertical, 8)
    }

    // MARK: - Per-tab controls

    private var tabControls: some View {
        VStack(alignment: .leading, spacing: 8) {
            if selectedTab.customID != nil, let id = selectedTab.customID, let tab = composition.customTab(id) {
                customTabEditor(tab)
                Text(L10n.text("A tab of your own draws the cards that stand on their own: the vehicle cards and the remote controls. Cards that own a tab's own state (history charts, the Info section bars) stay on the tab they came from."))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }

            toolbar
            searchField
            itemRows
        }
    }

    private var toolbar: some View {
        let layout = stacks ? AnyLayout(VStackLayout(alignment: .leading, spacing: 8)) : AnyLayout(HStackLayout(spacing: 8))
        return layout {
            HStack(spacing: 8) {
                Button(L10n.text("Add Cards…")) { showAddItems = true }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                SettingsMenu(L10n.text("Show or Hide All")) {
                    Button(L10n.text("Show All")) { setAllItems(shown: true) }
                    Button(L10n.text("Hide All")) { setAllItems(shown: false) }
                        .disabled(!composition.renderableItems(for: selectedTab).contains {
                            composition.shows($0, on: selectedTab)
                        })
                }
                Button(L10n.text("Preview")) { showsPreview = true }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .popover(isPresented: $showsPreview, arrowEdge: .bottom) {
                        TabArrangementPreview(composition: composition, tab: selectedTab)
                            .padding(16)
                            .background(HisingenTheme.canvas)
                    }
            }
            if !stacks { Spacer(minLength: 8) }
            HStack(spacing: 8) {
                Text(L10n.format("%d of %d cards", enabledCount, totalCount))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                tabOptions(selectedTab)
            }
        }
    }

    private func resetTab(_ builtIn: BuiltInTab) {
        var updated = composition
        let shipped = TabItemCatalog.defaultItems(for: builtIn)
        updated.setItems(shipped, for: selectedTab)
        updated.clearViewTypes(on: selectedTab)
        for entry in shipped { updated.setItem(entry, shown: true, on: selectedTab) }
        saveUndoable(updated, message: L10n.format("%@ is back to its original cards.", builtIn.title))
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
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                Button(tab.name) {
                    renameText = tab.name
                    renamingTabID = tab.id
                }
                .buttonStyle(.pressable)
                .hisType(.label, weight: .medium)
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
                    Label { Text(symbolLabel(symbol)) } icon: { Image(menuSymbol: symbol) }
                }
            }
        } label: {
            HisSymbol(tab.symbol).hisType(.label)
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help(L10n.text("Tab icon"))
        .accessibilityLabel(L10n.text("Tab icon"))
    }

    private var searchField: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass").hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            TextField(L10n.text("Filter cards"), text: $searchText)
                .textFieldStyle(.plain)
                .hisType(.label)
            if !searchText.isEmpty {
                Button { searchText = "" } label: {
                    Image(systemName: "xmark.circle.fill").hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(L10n.text("Clear Search"))
            }
        }
        .frame(minHeight: 34)
        .overlay(alignment: .bottom) { PanelRule() }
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
        VStack(spacing: 0) {
            if tabItems.isEmpty {
                Text(searchText.isEmpty
                     ? L10n.text("This tab has no cards yet. Use Add Cards to place some.")
                     : L10n.text("No cards match this filter."))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.vertical, 8)
            }
            ForEach(tabItems, id: \.self) { item in
                row(item)
            }
        }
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
                .frame(width: 16, height: 28)
                .contentShape(Rectangle())
                .opacity(isHeader || isExtra ? 0 : 1)
                .help(L10n.text("Drag to reorder"))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(TabItemCatalog.title(item))
                        .hisType(.body)
                        .foregroundStyle(shown ? HisingenTheme.ink : HisingenTheme.inkMuted)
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
                                    // The press area is taller than the chip and must not stretch the row.
                                    .padding(.vertical, -5)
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
                    .hisType(.label)
                    .hisCaptionLeading()
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
                if stacks { cardChoices(item) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            if !stacks { cardChoices(item) }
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
                if let onOpenCardSettings, let page = Self.settingsPage(for: item) {
                    Button(page.title) { onOpenCardSettings(page) }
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
            .accessibilityLabel(L10n.format("%@ · %@", TabItemCatalog.title(item), L10n.text("Card options")))

            Toggle("", isOn: Binding(get: { shown }, set: { isOn in
                var updated = composition
                updated.setItem(item, shown: isOn, on: selectedTab)
                save(updated)
            }))
            .toggleStyle(.switch)
            .controlSize(.small)
            .labelsHidden()
            .help(shown ? L10n.text("Hide from this tab") : L10n.text("Show on this tab"))
            .accessibilityLabel(TabItemCatalog.title(item))
        }
        .padding(.vertical, SettingsMetrics.rowPadding)
        .frame(minHeight: 42)
        .overlay(alignment: .bottom) { PanelRule() }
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
                        Label(TabItemCatalog.title(item), hisSymbol: TabItemCatalog.symbol(item))
                            .hisType(.label)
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

    /// The page further down that arranges what one card holds.
    private static func settingsPage(for item: TabItemID) -> SettingsDestination? {
        switch item {
        case .vehicleHero: .nowControls
        case .vehicleCharging: .chargingLayout
        default: nil
        }
    }

    /// The choices one card has: how many rows it lists, and its full or summary form where the tab
    /// can draw both.
    @ViewBuilder
    private func cardChoices(_ item: TabItemID) -> some View {
        let title = TabItemCatalog.title(item)
        if item.defaultHistoryPageSize != nil {
            SettingsMenuPicker(
                L10n.format("%@ · %@", title, L10n.text("Rows per page")),
                selection: Binding(get: { prefs.historyPageSize(for: item) }, set: { size in
                    prefs.setHistoryPageSize(size, for: item)
                    binder.bump()
                    binder.notify(.panelLayout)
                }), options: Array(TabItemID.historyPageSizes)) { L10n.format("%d rows", $0) }
        }
        // Which parts the card shows, the same on every tab it is placed on.
        if !CardSection.sections(of: item).isEmpty, composition.viewType(for: item, on: selectedTab) == .full {
            SettingsMenu(L10n.text("Show in card"), name: L10n.format("%@ · %@", title, L10n.text("Show in card"))) {
                ForEach(CardSection.sections(of: item), id: \.self) { section in
                    Toggle(section.title, isOn: Binding(
                        get: { prefs.showsCardSection(section) },
                        set: { shown in
                            prefs.setCardSection(section, shown: shown)
                            binder.bump()
                            binder.notify(.panelLayout)
                        }))
                }
            }
        }
        if CardViewSupport.choices(for: item, on: selectedTab).count > 1 {
            SettingsMenuPicker(
                L10n.format("%@ · %@", title, L10n.text("Card view")),
                selection: Binding(get: { composition.viewType(for: item, on: selectedTab) }, set: { type in
                    var updated = composition
                    updated.setViewType(type, for: item, on: selectedTab)
                    save(updated)
                }), options: CardViewSupport.choices(for: item, on: selectedTab)) { $0.title }
        }
    }

    private func chip(_ text: String, warning: Bool = false) -> some View {
        Text(text)
            .hisType(.micro, weight: .semibold)
            .padding(.horizontal, 4)
            .padding(.vertical, 1)
            .background(
                (warning ? HisingenTheme.semanticWarning : Color.primary).opacity(warning ? 0.14 : 0.06),
                in: Rectangle()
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
        let title = composition.title(for: selectedTab)
        saveUndoable(updated, message: shown ? L10n.format("Every card on %@ is shown.", title)
                                             : L10n.format("Every card on %@ is hidden.", title))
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
            if let builtIn = tab.builtIn, tab != .settings {
                Divider()
                Button(L10n.text("Reset Tab")) { resetTab(builtIn) }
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
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)

            HisTextField(L10n.text("Tab name"), text: $newTabName)
                .onSubmit(createTab)

            ScrollView {
                LazyVGrid(columns: Array(repeating: GridItem(.fixed(30), spacing: 6), count: 6), spacing: 6) {
                    ForEach(CustomTab.symbolChoices, id: \.self) { symbol in
                        Button {
                            newTabSymbol = symbol
                        } label: {
                            HisSymbol(symbol)
                                .hisType(.body)
                                .frame(width: 26, height: 26)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.pressable)
                        .foregroundStyle(newTabSymbol == symbol ? HisingenTheme.accent : .secondary)
                        .background(
                            newTabSymbol == symbol ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.04),
                            in: Rectangle()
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

/// The panel in outline: the reader's tabs, and the cards the chosen one draws, top to bottom.
@MainActor
private struct TabArrangementPreview: View {
    let composition: TabComposition
    let tab: TabRef

    private var cards: [TabItemID] {
        composition.renderableItems(for: tab).filter { composition.shows($0, on: tab) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Preview")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            VStack(alignment: .leading, spacing: 4) {
                Text(composition.title(for: tab))
                    .hisType(.label, weight: .medium)
                    .foregroundStyle(HisingenTheme.ink)
                    .padding(.bottom, 3)
                    .overlay(alignment: .bottom) { Rectangle().fill(HisingenTheme.ink).frame(height: 2) }
                    .padding(.bottom, 4)
                ForEach(cards.prefix(10), id: \.self) { item in
                    Text(TabItemCatalog.title(item))
                        .hisType(.micro)
                        .foregroundStyle(HisingenTheme.ink)
                        .lineLimit(1)
                        .frame(maxWidth: .infinity, minHeight: composition.viewType(for: item, on: tab) == .full ? 34 : 20, alignment: .leading)
                        .padding(.horizontal, 6)
                        .background(HisingenTheme.palette.studioFill)
                }
                if cards.count > 10 {
                    Text(L10n.format("and %d more", cards.count - 10)).hisType(.micro).foregroundStyle(HisingenTheme.inkMuted)
                }
                if cards.isEmpty {
                    Text(L10n.text("Nothing shown")).hisType(.micro).foregroundStyle(HisingenTheme.inkMuted).frame(minHeight: 60)
                }
            }
            .padding(10)
            .frame(width: 168, alignment: .topLeading)
            .overlay { Rectangle().strokeBorder(HisingenTheme.hairline, lineWidth: 1) }
        }
        .hisAnimation(Motion.layout, value: cards)
        .accessibilityHidden(true)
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
