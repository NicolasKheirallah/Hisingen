import Foundation
@testable import HisingenSupport

/// The tabs Hisingen ships with. Settings is deliberately not composable — it is the surface
/// where composition is managed, so a reader who hid it would have no way back.
enum BuiltInTab: String, CaseIterable, Codable, Hashable, Sendable, Identifiable {
    // Case order is the default tab order (2026-11-16 redesign): what the car is doing now,
    // what it will do next, what it did, and what it is. Raw values are unchanged, so saved
    // compositions decode exactly as before.
    case vehicle, controls, history, info, settings

    var id: String { rawValue }

    var title: String {
        switch self {
        case .vehicle: return L10n.text("Now")
        case .controls: return L10n.text("Plan")
        case .history: return L10n.text("Log")
        case .info: return L10n.text("Car")
        case .settings: return L10n.text("Settings")
        }
    }

    var symbol: String {
        switch self {
        case .vehicle: return "bolt.car"
        case .controls: return "calendar.day.timeline.left"
        case .history: return "chart.xyaxis.line"
        case .info: return "car.side"
        case .settings: return "gearshape"
        }
    }

    /// Tabs a reader may hide. Settings cannot be hidden, and hiding the last visible tab
    /// would leave an empty panel with no way to navigate.
    static var hideableCases: [BuiltInTab] { [.vehicle, .controls, .history, .info] }

    var isHideable: Bool { Self.hideableCases.contains(self) }
}

/// Which tab the panel is showing: one of the shipped tabs, or a reader's own.
enum TabRef: Hashable, Codable, Sendable, Identifiable {
    case builtIn(BuiltInTab)
    case custom(String)

    static let vehicle = TabRef.builtIn(.vehicle)
    static let info = TabRef.builtIn(.info)
    static let history = TabRef.builtIn(.history)
    static let controls = TabRef.builtIn(.controls)
    static let settings = TabRef.builtIn(.settings)

    var id: String { storageKey }

    /// The key this tab is stored under. Built-in tabs move between builds; custom ids are
    /// generated here once and never regenerated, so a reader's placement of a card survives
    /// every update.
    var storageKey: String {
        switch self {
        case .builtIn(let tab): return "builtin:\(tab.rawValue)"
        case .custom(let id): return "custom:\(id)"
        }
    }

    var builtIn: BuiltInTab? {
        if case .builtIn(let tab) = self { return tab }
        return nil
    }

    var customID: String? {
        if case .custom(let id) = self { return id }
        return nil
    }

    /// The inverse of `storageKey`, for reading a stored layout back into the tab it names.
    /// Returns nil for a key this build does not know rather than guessing a destination.
    init?(storageKey: String) {
        if storageKey.hasPrefix("builtin:") {
            guard let tab = BuiltInTab(rawValue: String(storageKey.dropFirst("builtin:".count))) else {
                return nil
            }
            self = .builtIn(tab)
        } else if storageKey.hasPrefix("custom:") {
            self = .custom(String(storageKey.dropFirst("custom:".count)))
        } else {
            return nil
        }
    }
}

/// A tab the reader built: a name, a glyph, and whichever cards they chose from any tab.
struct CustomTab: Identifiable, Hashable, Codable, Sendable {
    let id: String
    var name: String
    var symbol: String

    init(id: String = UUID().uuidString, name: String, symbol: String = "square.grid.2x2") {
        self.id = id
        self.name = name
        self.symbol = symbol
    }

    var reference: TabRef { .custom(id) }

    private enum CodingKeys: String, CodingKey { case id, name, symbol }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try container.decode(String.self, forKey: .id)
        name = try container.decode(String.self, forKey: .name)
        symbol = try container.decodeIfPresent(String.self, forKey: .symbol) ?? "square.grid.2x2"
    }

    /// Glyphs a reader can pick for their tab. All are symbols the app already draws with, so
    /// a custom tab cannot introduce an icon that is missing on an older macOS.
    static let symbolChoices: [String] = [
        "square.grid.2x2", "bolt.car", "car.side", "bolt.fill", "batteryblock",
        "thermometer.medium", "location.fill", "chart.xyaxis.line", "chart.pie.fill",
        "powerplug.fill", "lock.fill", "fan", "wind", "road.lanes", "gauge.with.needle",
        "wrench.and.screwdriver", "shield.lefthalf.filled", "star.fill",
        "leaf.fill", "speedometer", "calendar", "clock", "mappin.and.ellipse"
    ]
}

/// Which tabs exist, what is on each of them, and in what order.
///
/// Card placement and data requests have independent settings. `AppFeature` controls requests.
struct TabComposition: Equatable, Sendable {
    /// Version 5 gives the home charger its own card. Version 4 shares the planner and receipt
    /// identities across Now and Plan.
    var version: Int = 5

    /// Tabs whose contents differ from the shipped layout, keyed by `TabRef.storageKey`.
    /// A built-in tab is absent until the reader changes something about it, which is what
    /// keeps its default rendering free of composition entirely.
    var tabContents: [String: [TabItemID]] = [:]

    /// Items the reader switched off where they live. Hiding is separate from removal: a
    /// hidden card keeps its position, so switching it back on puts it back where it was.
    var hiddenItems: Set<TabItemID> = []

    /// Items switched off as a placement, keyed by that tab's storage key. A card in its own
    /// tab's shipped layout uses `hiddenItems` because it lives there. A card placed on another
    /// tab, and every placement on a tab of the reader's own, is separate: switching it off
    /// there does not take it off the tab it came from.
    var hiddenPlacements: [String: Set<TabItemID>] = [:]

    /// The cards drawn in their non-default form, keyed by the tab's storage key and the card's
    /// canonical id. Absent means the tab's natural form: a summary on Now, the full card
    /// everywhere else. Keyed per placement so one card can stay compact on Now and complete on
    /// a tab of the reader's own.
    var cardViewTypes: [String: [String: CardViewType]] = [:]

    /// Built-in tabs the reader hid. Settings is excluded — see `BuiltInTab.isHideable`.
    var hiddenTabs: Set<BuiltInTab> = []

    /// Tabs the reader built, in the order they were created.
    var customTabs: [CustomTab] = []

    /// The reader's tab order, as `TabRef.storageKey` values.
    ///
    /// Empty means the shipped order: the built-in tabs as declared, then the reader's own
    /// tabs as they were created. A tab this list has never heard of, whether it shipped in a
    /// later version or was created just now, keeps a place at the end rather than going
    /// missing, so an arrangement made before that tab existed still shows it.
    var tabOrder: [String] = []

    static let `default` = TabComposition()

    // MARK: - Reading

    /// Contents of a tab: the reader's arrangement when they have one, otherwise the shipped
    /// layout.
    func items(for tab: TabRef) -> [TabItemID] {
        if let stored = tabContents[tab.storageKey] { return stored }
        guard let builtIn = tab.builtIn else { return [] }
        return TabItemCatalog.defaultItems(for: builtIn)
    }

    /// Whether an item should be drawn. Unlisted items are visible: a new card shipped in a
    /// later version appears for existing readers instead of being silently absent.
    func shows(_ item: TabItemID) -> Bool { !hiddenItems.contains(item) }

    func isHidden(_ item: TabItemID) -> Bool { hiddenItems.contains(item) }

    /// Whether `item` is switched off on `tab`.
    ///
    /// The card's own switch applies on the tab that owns it; a card placed elsewhere is
    /// governed by that placement only. So hiding a card on Now does not take it off a tab of
    /// the reader's own, and hiding it there does not take it off Now.
    func isHidden(_ item: TabItemID, on tab: TabRef) -> Bool {
        if ownsVisibility(of: item, on: tab) {
            return hiddenItems.contains(item)
        }
        return hiddenPlacements[tab.storageKey]?.contains(item) == true
    }

    private func ownsVisibility(of item: TabItemID, on tab: TabRef) -> Bool {
        TabItemCatalog.item(item)?.sourceTab == tab.builtIn && tab.builtIn != nil
    }

    func shows(_ item: TabItemID, on tab: TabRef) -> Bool {
        !isHidden(item, on: tab)
    }

    /// Every switch that applies to `tab`: the switches on the cards it owns, plus this tab's
    /// placement switches.
    func hiddenItems(for tab: TabRef) -> Set<TabItemID> {
        let owned = Set(hiddenItems.filter { ownsVisibility(of: $0, on: tab) })
        return hiddenItems.intersection(owned).union(hiddenPlacements[tab.storageKey] ?? [])
    }

    /// The form the reader chose for this placement, or nil when it still draws the tab's
    /// natural form.
    func storedViewType(for item: TabItemID, on tab: TabRef) -> CardViewType? {
        cardViewTypes[tab.storageKey]?[TabItemCatalog.canonicalID(item).rawValue]
    }

    /// What this placement draws. A missing choice follows `CardViewSupport.defaultType`, so a
    /// reader who never opens the card-view control keeps the layout they already had.
    func viewType(for item: TabItemID, on tab: TabRef) -> CardViewType {
        storedViewType(for: item, on: tab) ?? CardViewSupport.defaultType(for: item, on: tab)
    }

    /// Stores one placement's form. Choosing the tab's natural form clears the entry, so the
    /// stored composition stays a record of departures from the shipped layout.
    mutating func setViewType(_ type: CardViewType, for item: TabItemID, on tab: TabRef) {
        let id = TabItemCatalog.canonicalID(item)
        guard TabItemCatalog.canRender(id, on: tab),
              items(for: tab).contains(id),
              CardViewSupport.choices(for: id, on: tab).contains(type) else { return }
        var values = cardViewTypes[tab.storageKey] ?? [:]
        if type == CardViewSupport.defaultType(for: id, on: tab) {
            values.removeValue(forKey: id.rawValue)
        } else {
            values[id.rawValue] = type
        }
        if values.isEmpty {
            cardViewTypes.removeValue(forKey: tab.storageKey)
        } else {
            cardViewTypes[tab.storageKey] = values
        }
    }

    /// Returns every card on `tab` to the tab's natural form. Used by Reset Tab, which restores
    /// the shipped arrangement rather than only its list of cards.
    mutating func clearViewTypes(on tab: TabRef) {
        cardViewTypes.removeValue(forKey: tab.storageKey)
    }

    func customTab(_ id: String) -> CustomTab? { customTabs.first { $0.id == id } }

    func title(for tab: TabRef) -> String {
        if let id = tab.customID { return customTab(id)?.name ?? L10n.text("Custom Tab") }
        return tab.builtIn?.title ?? L10n.text("Tab")
    }

    func symbol(for tab: TabRef) -> String {
        if let id = tab.customID { return customTab(id)?.symbol ?? "square.grid.2x2" }
        return tab.builtIn?.symbol ?? "square.grid.2x2"
    }

    /// Tabs the tab bar draws, in order. Included even when `includeSettings` is false is the
    /// Settings tab itself, which is never composable.
    func visibleTabs(includingSettings includeSettings: Bool = false) -> [TabRef] {
        var out = orderedTabs().filter { isVisible($0) }
        if includeSettings { out.append(.settings) }
        return out
    }

    /// Every tab the reader has, hidden or not, in the reader's order.
    ///
    /// Hiding a tab removes it from the bar without removing it from this list, so showing it
    /// again puts it back where it was. Settings is excluded: it is the surface that manages
    /// this list, and it always draws last.
    func orderedTabs() -> [TabRef] {
        let existing = BuiltInTab.allCases.filter { $0 != .settings }.map { TabRef.builtIn($0) }
            + customTabs.map(\.reference)
        guard !tabOrder.isEmpty else { return existing }
        var remaining = existing
        var ordered: [TabRef] = []
        ordered.reserveCapacity(existing.count)
        for key in tabOrder {
            guard let index = remaining.firstIndex(where: { $0.storageKey == key }) else { continue }
            ordered.append(remaining.remove(at: index))
        }
        ordered.append(contentsOf: remaining)
        return ordered
    }

    /// Writes an explicit tab order.
    ///
    /// Storing the shipped order is the same as storing nothing: it drops the override so the
    /// reader's tabs keep following the shipped order when a later version adds one.
    mutating func setTabOrder(_ tabs: [TabRef]) {
        var seen: Set<String> = []
        let keys = tabs.map(\.storageKey).filter { seen.insert($0).inserted }
        var shipped = self
        shipped.tabOrder = []
        if keys == shipped.orderedTabs().map(\.storageKey) {
            tabOrder = []
        } else {
            tabOrder = keys
        }
    }

    /// Moves a tab one place in the reader's order.
    mutating func moveTab(_ tab: TabRef, by offset: Int) {
        var order = orderedTabs()
        guard let index = order.firstIndex(of: tab) else { return }
        let destination = index + offset
        guard order.indices.contains(destination) else { return }
        order.swapAt(index, destination)
        setTabOrder(order)
    }

    /// Moves a tab to another tab's position, which is what a drag reports.
    ///
    /// Expressed as "put this where that is" rather than as two indexes, because the chips a
    /// drag sees include Settings and this order does not. A target outside the order is a
    /// no-op rather than a move to a guessed position.
    mutating func moveTab(_ tab: TabRef, onto target: TabRef) {
        guard tab != target else { return }
        var order = orderedTabs()
        guard let from = order.firstIndex(of: tab),
              let to = order.firstIndex(of: target) else { return }
        order.remove(at: from)
        order.insert(tab, at: to)
        setTabOrder(order)
    }

    /// Puts a tab at the front of the bar. The case the reader asked for most often: a tab
    /// they just built and want first.
    mutating func moveTabToFirst(_ tab: TabRef) {
        var order = orderedTabs()
        guard let from = order.firstIndex(of: tab), from > 0 else { return }
        order.remove(at: from)
        order.insert(tab, at: 0)
        setTabOrder(order)
    }

    /// Restores the shipped tab order, leaving each tab's cards where the reader put them.
    mutating func resetTabOrder() {
        tabOrder = []
    }

    /// Whether a tab can move any further in the given direction, so a reorder control can be
    /// disabled instead of silently doing nothing at the ends of the list.
    func canMoveTab(_ tab: TabRef, by offset: Int) -> Bool {
        let order = orderedTabs()
        guard let index = order.firstIndex(of: tab) else { return false }
        return order.indices.contains(index + offset)
    }

    /// Whether this tab still renders its shipped layout rather than a stored arrangement.
    func isShipped(for tab: TabRef) -> Bool {
        tabContents[tab.storageKey] == nil && tab.builtIn != nil
    }

    func isVisible(_ tab: TabRef) -> Bool {
        if let builtIn = tab.builtIn { return builtIn == .settings || !hiddenTabs.contains(builtIn) }
        return customTab(tab.customID ?? "") != nil
    }

    /// Cards and headers the reader has placed on a tab, with hidden ones removed.
    ///
    /// A hidden tab reports nothing, which is what the Settings pane counts and what the panel
    /// draws. The arrangement is kept, so showing the tab again restores it untouched.
    func visibleItems(for tab: TabRef) -> [TabItemID] {
        guard isVisible(tab) else { return [] }
        return renderableItems(for: tab).filter { shows($0, on: tab) }
    }

    /// The reader's placement, filtered to what this tab can actually draw.
    ///
    /// The pane, the picker and the tab views all read this, so a card this build cannot render
    /// on a tab is never listed there as if it could. A tab of the reader's own can name any
    /// card; `TabCardStack` draws the standalone ones and names the rest.
    func renderableItems(for tab: TabRef) -> [TabItemID] {
        items(for: tab).filter { TabItemCatalog.canRender($0, on: tab) }
    }

    func visibleCards(for tab: TabRef) -> [TabItemID] {
        visibleItems(for: tab).filter { TabItemCatalog.item($0)?.isCard ?? true }
    }

    // MARK: - Writing

    mutating func setItem(_ item: TabItemID, shown: Bool) {
        if shown { hiddenItems.remove(item) } else { hiddenItems.insert(item) }
    }

    /// Shows or hides an item on one tab.
    ///
    /// A card in its own tab's shipped layout lives there, so this is its own switch. A card
    /// placed on another tab, and every placement on a tab of the reader's own, is a placement:
    /// switching it off there must not take the card off the tab it came from.
    mutating func setItem(_ item: TabItemID, shown: Bool, on tab: TabRef) {
        if ownsVisibility(of: item, on: tab) {
            setItem(item, shown: shown)
            return
        }
        var hidden = hiddenPlacements[tab.storageKey] ?? []
        if shown {
            hidden.remove(item)
        } else {
            hidden.insert(item)
        }
        if hidden.isEmpty {
            hiddenPlacements.removeValue(forKey: tab.storageKey)
        } else {
            hiddenPlacements[tab.storageKey] = hidden
        }
    }

    mutating func setTab(_ tab: BuiltInTab, shown: Bool) {
        guard tab.isHideable else { return }
        if shown { hiddenTabs.remove(tab) } else { hiddenTabs.insert(tab) }
    }

    /// Writes an explicit arrangement for a tab. Built-in tabs are seeded with their shipped
    /// layout first, so the caller's array is a reordering of what the reader already sees
    /// rather than a replacement of it.
    mutating func setItems(_ items: [TabItemID], for tab: TabRef) {
        var seen: Set<TabItemID> = []
        var deduplicated = items.filter { seen.insert($0).inserted }
        if let builtIn = tab.builtIn {
            // A shipped tab draws its own cards first and the cards placed from other tabs
            // below them, so the stored order keeps that shape. A position among the own cards
            // is not a position the tab can draw a borrowed card in.
            let own = builtIn == .vehicle ? TabItemCatalog.nowInlineItems : Set(TabItemCatalog.defaultItems(for: builtIn))
            deduplicated = deduplicated.filter { own.contains($0) }
                + deduplicated.filter { !own.contains($0) }
            if deduplicated == TabItemCatalog.defaultItems(for: builtIn) {
                // Back to the shipped layout: drop the override so the tab tracks future default
                // changes instead of freezing today's list.
                tabContents.removeValue(forKey: tab.storageKey)
                return
            }
        }
        tabContents[tab.storageKey] = deduplicated
    }

    mutating func move(_ item: TabItemID, in tab: TabRef, by offset: Int) {
        var current = items(for: tab)
        guard let index = current.firstIndex(of: item) else { return }
        let destination = index + offset
        guard current.indices.contains(destination),
              canMove(item, in: tab, by: offset) else { return }
        current.swapAt(index, destination)
        setItems(current, for: tab)
    }

    /// Moves a card to another card's position, which is what a drag reports.
    ///
    /// Expressed as "put this where that is" rather than as source/destination row indexes:
    /// rows in Settings are grouped and filtered, so a row index there is not an index into
    /// the tab's own order.
    mutating func move(_ item: TabItemID, onto target: TabItemID, in tab: TabRef) {
        guard item != target else { return }
        var current = items(for: tab)
        guard let from = current.firstIndex(of: item),
              let to = current.firstIndex(of: target) else { return }
        current.remove(at: from)
        current.insert(item, at: to)
        setItems(current, for: tab)
    }

    /// Whether a card can move any further in the given direction, so a reorder control can be
    /// disabled instead of silently doing nothing at the ends of the list.
    func canMove(_ item: TabItemID, in tab: TabRef, by offset: Int) -> Bool {
        let current = items(for: tab)
        guard let index = current.firstIndex(of: item) else { return false }
        let destination = index + offset
        guard current.indices.contains(destination) else { return false }
        guard let builtIn = tab.builtIn else { return true }
        // A borrowed card lives below the tab's own cards; it has no place among them.
        let own = builtIn == .vehicle ? TabItemCatalog.nowInlineItems : Set(TabItemCatalog.defaultItems(for: builtIn))
        return own.contains(item) && own.contains(current[destination])
    }

    /// Puts an item on a tab, shown, in the position its kind calls for: headers first, cards
    /// below them, matching every shipped tab's shape.
    mutating func addItem(_ item: TabItemID, to tab: TabRef) {
        // A tab with no renderer for the card would get a row in Settings with nothing behind
        // it on the tab.
        guard TabItemCatalog.canRender(item, on: tab) else { return }
        setItem(item, shown: true, on: tab)
        var current = items(for: tab)
        guard !current.contains(item), let entry = TabItemCatalog.item(item) else { return }
        if entry.isCard {
            // The end of the card section, so cards read in the order they were added rather
            // than newest-first. Headers keep the top, as on every shipped tab.
            current.append(item)
        } else {
            current.insert(item, at: 0)
        }
        setItems(current, for: tab)
    }

    mutating func removeItem(_ item: TabItemID, from tab: TabRef) {
        let ownsCard = ownsVisibility(of: item, on: tab)
        var current = items(for: tab)
        guard current.contains(item) else {
            // A hidden item that is not on the tab is already gone from the reader's point of
            // view; keep it hidden so a later "add" does not quietly re-enable it. Only the
            // tab that owns the card can say that.
            if ownsCard { hiddenItems.insert(item) }
            return
        }
        current.removeAll { $0 == item }
        setItems(current, for: tab)
        cardViewTypes[tab.storageKey]?.removeValue(forKey: TabItemCatalog.canonicalID(item).rawValue)
        if cardViewTypes[tab.storageKey]?.isEmpty == true {
            cardViewTypes.removeValue(forKey: tab.storageKey)
        }
        if ownsCard {
            hiddenItems.insert(item)
        } else {
            // Removing a placement says nothing about the card where it lives.
            hiddenPlacements[tab.storageKey]?.remove(item)
            if hiddenPlacements[tab.storageKey]?.isEmpty == true {
                hiddenPlacements.removeValue(forKey: tab.storageKey)
            }
        }
    }

    // MARK: - Custom tabs

    @discardableResult
    mutating func addCustomTab(name: String, symbol: String = "square.grid.2x2") -> TabRef {
        let tab = CustomTab(name: uniqueName(for: name), symbol: symbol)
        customTabs.append(tab)
        return tab.reference
    }

    mutating func rename(_ id: String, to name: String) {
        guard let index = customTabs.firstIndex(where: { $0.id == id }) else { return }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        customTabs[index].name = trimmed
    }

    mutating func setSymbol(_ symbol: String, for id: String) {
        guard let index = customTabs.firstIndex(where: { $0.id == id }) else { return }
        customTabs[index].symbol = symbol
    }

    mutating func removeCustomTab(_ id: String) {
        let reference = TabRef.custom(id)
        customTabs.removeAll { $0.id == id }
        tabContents.removeValue(forKey: reference.storageKey)
        hiddenPlacements.removeValue(forKey: reference.storageKey)
        cardViewTypes.removeValue(forKey: reference.storageKey)
        tabOrder.removeAll { $0 == reference.storageKey }
        // Removing the tab can leave the stored order equal to the shipped one. Re-canonicalise
        // so that state is stored as "no override": otherwise Restore stays offered with nothing
        // to restore, and a later tab appends at the end instead of following the shipped order.
        setTabOrder(orderedTabs())
    }

    /// Copies a tab's arrangement onto a new tab. "Duplicate" is the shortest path to a second
    /// tab that differs from the first by one card.
    @discardableResult
    mutating func duplicateCustomTab(_ id: String) -> TabRef? {
        guard let source = customTab(id) else { return nil }
        let carried = visibleItems(for: source.reference)
        let copy = addCustomTab(name: L10n.format("%@ copy", source.name), symbol: source.symbol)
        setItems(carried, for: copy)
        for item in carried {
            guard let type = storedViewType(for: item, on: source.reference) else { continue }
            setViewType(type, for: item, on: copy)
        }
        return copy
    }

    private func uniqueName(for proposed: String) -> String {
        let trimmed = proposed.trimmingCharacters(in: .whitespacesAndNewlines)
        let base = trimmed.isEmpty ? L10n.text("My Tab") : trimmed
        guard customTabs.contains(where: { $0.name == base }) else { return base }
        var index = 2
        while customTabs.contains(where: { $0.name == "\(base) \(index)" }) { index += 1 }
        return "\(base) \(index)"
    }

    // MARK: - Repair

    /// Drops everything that can no longer be drawn. Called after decoding, so a catalog
    /// change or a hand-edited defaults file cannot leave a tab referring to a card that no
    /// longer exists — which would render as an empty slot with no way to remove it.
    func normalized() -> TabComposition {
        var result = self
        if result.version < 2 {
            // These two Log cards used to appear even in layouts that didn't list them.
            let key = TabRef.history.storageKey
            if let items = result.tabContents[key] {
                result.tabContents[key] = items + [.historyWarnings, .historyTyrePressure].filter { !items.contains($0) }
            }
            result.version = 2
        }
        if result.version < 3 {
            // 3.0 moved the lock, windows/locate and software controls from Plan to Car. A
            // layout arranged before that move does not name them on Car, and Plan no longer
            // draws what Car owns, so put them where they now live. A card the reader had
            // switched off stays off.
            let moved: [TabItemID] = [.controlsAccess, .controlsWindowsLocate, .controlsOTA]
            let carKey = TabRef.info.storageKey
            if var items = result.tabContents[carKey] {
                for id in moved where !items.contains(id) && !result.hiddenItems.contains(id) {
                    items.append(id)
                }
                result.tabContents[carKey] = items
            }
            let planKey = TabRef.controls.storageKey
            if let items = result.tabContents[planKey] {
                result.tabContents[planKey] = items.filter { !moved.contains($0) }
            }
            result.version = 3
        }
        if result.version < 4 {
            if result.hiddenItems.remove(.vehicleChargingPlanner) != nil {
                result.hiddenPlacements[TabRef.vehicle.storageKey, default: []].insert(.controlsChargingPlanner)
            }
            if result.hiddenItems.remove(.controlsReceipts) != nil {
                result.hiddenPlacements[TabRef.controls.storageKey, default: []].insert(.vehicleReceipts)
            }
            result.version = 4
        }
        if result.version < 5 {
            // The home charger section used to draw inside the Charging cards. It is a card of its
            // own now, so a tab that placed Charging keeps the section beside it, and a tab that
            // had switched Charging off keeps the section off.
            let keys = Set(result.tabContents.keys).union([TabRef.vehicle.storageKey, TabRef.controls.storageKey])
            for key in keys {
                guard let tab = TabRef(storageKey: key), tab.builtIn != .settings else { continue }
                let anchor: TabItemID = tab.builtIn == .controls ? .controlsCharging : .vehicleCharging
                if var items = result.tabContents[key],
                   let index = items.firstIndex(of: anchor), !items.contains(.vehicleHomeCharger) {
                    items.insert(.vehicleHomeCharger, at: index + 1)
                    result.tabContents[key] = items
                }
                guard result.isHidden(anchor, on: tab) else { continue }
                if result.ownsVisibility(of: .vehicleHomeCharger, on: tab) {
                    result.hiddenItems.insert(.vehicleHomeCharger)
                } else {
                    result.hiddenPlacements[key, default: []].insert(.vehicleHomeCharger)
                }
            }
            result.version = 5
        }
        // Settings is never hideable, whatever a stored file claims.
        result.hiddenTabs.subtract([.settings])

        let customIDs = Set(result.customTabs.map(\.id))
        let known = Set(TabItemCatalog.all.map(\.id))
        result.tabContents = result.tabContents.reduce(into: [String: [TabItemID]]()) { kept, entry in
            let (key, items) = entry
            guard let tab = TabRef(storageKey: key) else { return }
            if key.hasPrefix("custom:"), !customIDs.contains(String(key.dropFirst("custom:".count))) {
                return
            }
            // Deduplicated as well as filtered: a card listed twice would draw twice, and a
            // hand-edited defaults file is not a reason to render a tab that way. A card this
            // build cannot render on this tab is dropped for the same reason: Settings would
            // list it, and the tab would have nothing to draw.
            var seen: Set<TabItemID> = []
            let filtered = items.map(TabItemCatalog.canonicalID).filter {
                known.contains($0)
                    && !TabItemCatalog.retiredVehicleDetailItems.contains($0)
                    && TabItemCatalog.canRender($0, on: tab)
                    && seen.insert($0).inserted
            }
            guard !filtered.isEmpty || (items.isEmpty && tab.builtIn != nil) else { return }
            // A built-in tab whose stored order is the shipped one keeps following the shipped
            // layout instead of freezing today's list.
            if let builtIn = tab.builtIn, filtered == TabItemCatalog.defaultItems(for: builtIn) {
                return
            }
            kept[key] = filtered
        }
        // A placement switch is only meaningful while the card is still placed on that tab of
        // the reader's own. Pruning here keeps a removed placement from resurfacing when the
        // same card is added back.
        result.hiddenPlacements = result.hiddenPlacements.reduce(into: [String: Set<TabItemID>]()) { kept, entry in
            let (key, hidden) = entry
            guard let tab = TabRef(storageKey: key),
                  tab.customID.map(customIDs.contains) ?? true else { return }
            let filtered = Set(hidden.map(TabItemCatalog.canonicalID)).intersection(Set(result.items(for: tab)))
            if !filtered.isEmpty { kept[key] = filtered }
        }
        // A view choice needs a tab that exists and still places the card, and a form that tab
        // offers. A choice equal to the tab's natural form carries no information, so drop it
        // and let `viewType(for:on:)` answer.
        result.cardViewTypes = result.cardViewTypes.reduce(into: [String: [String: CardViewType]]()) { kept, entry in
            let (key, values) = entry
            guard let tab = TabRef(storageKey: key), tab.builtIn != .settings,
                  tab.customID.map(customIDs.contains) ?? true else { return }
            let placed = Set(result.items(for: tab).map(TabItemCatalog.canonicalID))
            var filtered: [String: CardViewType] = [:]
            for (raw, type) in values {
                guard let item = TabItemID(rawValue: raw) else { continue }
                let id = TabItemCatalog.canonicalID(item)
                guard placed.contains(id),
                      CardViewSupport.choices(for: id, on: tab).contains(type),
                      type != CardViewSupport.defaultType(for: id, on: tab) else { continue }
                filtered[id.rawValue] = type
            }
            if !filtered.isEmpty { kept[key] = filtered }
        }
        // The stored order is a preference, not a roster: a key that no longer names a tab and
        // a key named twice would both make `orderedTabs` skip or repeat a place. Dropping them
        // here leaves the unlisted tabs to the appended tail, which is the shipped order.
        var seenKeys: Set<String> = []
        result.tabOrder = result.tabOrder.filter { key in
            guard seenKeys.insert(key).inserted else { return false }
            if key.hasPrefix("custom:") {
                return customIDs.contains(String(key.dropFirst("custom:".count)))
            }
            return BuiltInTab.allCases
                .filter { $0 != .settings }
                .contains { TabRef.builtIn($0).storageKey == key }
        }
        return result
    }
}

/// Decoded by hand rather than synthesized.
///
/// The synthesized decoder rejects a key that is missing even when the property has a default
/// value, so a layout written before tab ordering existed would fail to decode and the reader
/// would silently lose every tab and card arrangement they had made. Reading each key with
/// `decodeIfPresent` keeps that upgrade a no-op.
extension TabComposition: Codable {
    private enum CodingKeys: String, CodingKey {
        case version
        case tabContents
        case hiddenItems
        case hiddenPlacements
        case cardViewTypes
        case hiddenTabs
        case customTabs
        case tabOrder
    }

    /// Card ids and tab names are read as plain strings and matched afterwards. A synthesized
    /// enum decode throws on a value it does not know, and one unknown card (a build that
    /// retired it, or a layout written by a newer build and read by an older one) would then
    /// discard the whole arrangement. Here an unknown entry drops out alone.
    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        version = try container.decodeIfPresent(Int.self, forKey: .version) ?? 1
        let contents = try container.decodeIfPresent([String: [String]].self, forKey: .tabContents) ?? [:]
        tabContents = contents.mapValues { $0.compactMap(TabItemID.init(rawValue:)) }
        let hidden = try container.decodeIfPresent([String].self, forKey: .hiddenItems) ?? []
        hiddenItems = Set(hidden.compactMap(TabItemID.init(rawValue:)))
        let placements = try container.decodeIfPresent([String: [String]].self, forKey: .hiddenPlacements) ?? [:]
        hiddenPlacements = placements.mapValues { Set($0.compactMap(TabItemID.init(rawValue:))) }
        let views = try container.decodeIfPresent([String: [String: String]].self, forKey: .cardViewTypes) ?? [:]
        cardViewTypes = views.reduce(into: [String: [String: CardViewType]]()) { kept, entry in
            var values: [String: CardViewType] = [:]
            for (raw, type) in entry.value {
                guard let type = CardViewType(rawValue: type) else { continue }
                values[raw] = type
            }
            if !values.isEmpty { kept[entry.key] = values }
        }
        let tabs = try container.decodeIfPresent([String].self, forKey: .hiddenTabs) ?? []
        hiddenTabs = Set(tabs.compactMap(BuiltInTab.init(rawValue:)))
        customTabs = try container.decodeIfPresent([CustomTab].self, forKey: .customTabs) ?? []
        tabOrder = try container.decodeIfPresent([String].self, forKey: .tabOrder) ?? []
    }
}

/// One tab's layout as its view needs it: what to draw, and in what order.
///
/// Every tab view takes one of these instead of reading the composition itself, so the rules
/// that matter live in one place rather than in four copies that drift apart.
///
/// The empty case is deliberately not "the default": a tab of the reader's own starts with
/// nothing on it, and a hidden tab draws nothing, and both of those are genuinely empty lists.
/// Conflating them with "no layout yet" is how a hidden tab ends up drawing everything.
struct TabLayout: Equatable, Sendable {
    /// The items to draw, in order.
    let items: [TabItemID]
    /// Items the reader switched off on this tab, including the global switches.
    let hidden: Set<TabItemID>
    /// Whether an item the layout has never heard of should still be drawn. True only for a tab
    /// the reader has never rearranged, where "not in the layout" means "added since".
    let includesNewItems: Bool
    /// Everything this tab has a renderer for. An item outside it is never drawn, however the
    /// layout reads; nil keeps the older "draw anything" behaviour for a layout built by hand.
    let roster: Set<TabItemID>?

    /// The tab this layout describes. Needed for a card's natural form, which follows the tab;
    /// nil for a layout assembled by hand, where every card keeps its full form.
    let tab: TabRef?

    /// The form each multi-view card draws here, keyed by canonical card id. A card absent here
    /// has one form, or falls back to its natural form for `tab`.
    let viewTypes: [TabItemID: CardViewType]

    private let rank: [TabItemID: Int]

    /// A tab the reader has not customised: everything, exactly as designed.
    static let everything = TabLayout(items: [], hidden: [], includesNewItems: true)

    init(items: [TabItemID], hidden: Set<TabItemID> = [], includesNewItems: Bool = false,
         roster: Set<TabItemID>? = nil, tab: TabRef? = nil,
         viewTypes: [TabItemID: CardViewType] = [:]) {
        self.items = items
        self.hidden = hidden
        self.includesNewItems = includesNewItems
        self.roster = roster
        self.tab = tab
        self.viewTypes = viewTypes
        self.rank = Dictionary(uniqueKeysWithValues: items.enumerated().map { ($1, $0) })
    }

    /// Builds the layout a tab renders from.
    static func resolve(_ composition: TabComposition, for tab: TabRef) -> TabLayout {
        let items = composition.visibleItems(for: tab)
        var viewTypes: [TabItemID: CardViewType] = [:]
        for item in items where CardViewSupport.hasMultipleViews(item) {
            viewTypes[TabItemCatalog.canonicalID(item)] = composition.viewType(for: item, on: tab)
        }
        return TabLayout(
            items: items,
            hidden: composition.hiddenItems(for: tab),
            // A hidden tab draws nothing, so it must not accept an item it never hears of
            // either. `isShipped` alone is true for a hidden, never-arranged tab.
            includesNewItems: composition.isShipped(for: tab) && composition.isVisible(tab),
            roster: TabItemCatalog.roster(for: tab),
            tab: tab,
            viewTypes: viewTypes
        )
    }

    /// The form this card draws in this tab's layout.
    func viewType(for item: TabItemID) -> CardViewType {
        let id = TabItemCatalog.canonicalID(item)
        if let stored = viewTypes[id] { return stored }
        guard let tab else { return .full }
        return CardViewSupport.defaultType(for: id, on: tab)
    }

    var isDefault: Bool { includesNewItems && items.isEmpty }

    /// Whether the layout names this item itself, as opposed to drawing it only because the tab
    /// accepts new items.
    func places(_ item: TabItemID) -> Bool { rank[item] != nil }

    /// Whether this tab draws the item.
    ///
    /// The tab's roster answers first: a card with no view there is not drawn, whether the
    /// layout names it or not. After that, a placed item is drawn, a switched-off item is not,
    /// and a tab the reader never rearranged draws a card shipped after their layout.
    func draws(_ item: TabItemID) -> Bool {
        if let roster, !roster.contains(item) { return false }
        if rank[item] != nil { return true }
        guard !hidden.contains(item) else { return false }
        return includesNewItems
    }

    /// The reader's order. Entries the layout does not place — only possible on a tab that
    /// accepts new items — keep the position they were given, after everything the reader did
    /// place.
    func ordered<T>(_ entries: [T], by item: (T) -> TabItemID) -> [T] {
        guard !items.isEmpty else { return entries }
        return entries.enumerated().sorted { lhs, rhs in
            let left = rank[item(lhs.element)] ?? (items.count + lhs.offset)
            let right = rank[item(rhs.element)] ?? (items.count + rhs.offset)
            return left < right
        }.map(\.element)
    }
}
