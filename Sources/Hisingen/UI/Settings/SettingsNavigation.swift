import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The places in Settings, in the order the sidebar lists them. Declaration order is reading and
/// focus order.
enum SettingsSection: String, CaseIterable, Identifiable {
    case overview
    case accounts, vehicles, features
    case appearance, menuBarPanel, tabsAndCards, general
    case electricity, automations, notifications
    case privacyData, updates

    var id: String { rawValue }

    /// The sidebar separates these with space, not headings: each run answers one question.
    static let groups: [[SettingsSection]] = [
        [.overview],
        [.accounts, .vehicles, .features],
        [.appearance, .menuBarPanel, .tabsAndCards, .general],
        [.electricity, .automations, .notifications],
        [.privacyData, .updates]
    ]

    var title: String {
        switch self {
        case .overview: L10n.text("Overview")
        case .accounts: L10n.text("Connections")
        case .vehicles: L10n.text("Vehicles")
        case .features: L10n.text("Data & Controls")
        case .appearance: L10n.text("Appearance")
        case .menuBarPanel: L10n.text("Menu Bar & Panel")
        case .tabsAndCards: L10n.text("Tabs & Cards")
        case .general: L10n.text("General")
        case .electricity: L10n.text("Electricity")
        case .automations: L10n.text("Automations")
        case .notifications: L10n.text("Notifications")
        case .privacyData: L10n.text("Privacy & Data")
        case .updates: L10n.text("About & Updates")
        }
    }

    @MainActor func matches(_ query: String) -> Bool {
        let terms = SettingsDestination.searchTerms(query)
        if terms.isEmpty { return true }
        if SettingsDestination.words(in: title, satisfy: terms) { return true }
        return SettingsDestination.allCases.contains { $0.section == self && $0.matches(query) }
    }
}

enum SettingsDestination: String, CaseIterable, Identifiable {
    case overview
    case account, remoteAuthorization, homeCharging, electricitySupplier, houseMeter
    case garage, vehicleReferences
    case vehicleData, remoteFeatures, vehicleCapabilities
    case appearance, textSize, vehicleAppearance
    case menuBar, panel
    case tabLayout, nowControls, chargingLayout
    case general, startup, shortcuts
    case electricity, gridTariff, plannerSettings
    case automation
    case notifications, plannerAlerts
    case privacy, localData, backup
    case updates

    var id: String { rawValue }

    /// A page named in a `hisingen://settings/…` link, or the first page of a named section.
    init?(linkName: String) {
        let name = linkName.lowercased()
        if let page = Self.allCases.first(where: { $0.rawValue.lowercased() == name }) {
            self = page
        } else if let page = Self.allCases.first(where: { $0.section.rawValue.lowercased() == name }) {
            self = page
        } else {
            return nil
        }
    }

    var section: SettingsSection {
        switch self {
        case .overview: .overview
        case .account, .remoteAuthorization, .homeCharging, .electricitySupplier, .houseMeter: .accounts
        case .garage, .vehicleReferences: .vehicles
        case .vehicleData, .remoteFeatures, .vehicleCapabilities: .features
        case .appearance, .textSize, .vehicleAppearance: .appearance
        case .menuBar, .panel: .menuBarPanel
        case .tabLayout, .nowControls, .chargingLayout: .tabsAndCards
        case .general, .startup, .shortcuts: .general
        case .electricity, .gridTariff, .plannerSettings: .electricity
        case .automation: .automations
        case .notifications, .plannerAlerts: .notifications
        case .privacy, .localData, .backup: .privacyData
        case .updates: .updates
        }
    }

    var title: String {
        switch self {
        case .overview: L10n.text("Overview")
        case .account: L10n.text("Account")
        case .remoteAuthorization: L10n.text("Remote Command Permissions")
        case .homeCharging: L10n.text("Home Charging")
        case .electricitySupplier: L10n.text("Electricity Supplier")
        case .houseMeter: L10n.text("House Meter")
        case .garage: L10n.text("Garage")
        case .vehicleReferences: L10n.text("Vehicle References")
        case .vehicleData: L10n.text("Vehicle Data")
        case .remoteFeatures: L10n.text("Remote Controls")
        case .vehicleCapabilities: L10n.text("What Your Car Supports")
        case .appearance: L10n.text("Theme")
        case .textSize: L10n.text("Text & Density")
        case .vehicleAppearance: L10n.text("Car on Now")
        case .menuBar: L10n.text("Menu Bar")
        case .panel: L10n.text("Panel")
        case .tabLayout: L10n.text("Tabs & Cards")
        case .nowControls: L10n.text("Controls on Now")
        case .chargingLayout: L10n.text("Charging Card Rows")
        case .general: L10n.text("Language & Units")
        case .startup: L10n.text("Startup & Dock")
        case .shortcuts: L10n.text("Keyboard Shortcuts")
        case .electricity: L10n.text("Electricity Rate")
        case .gridTariff: L10n.text("Grid Tariff")
        case .plannerSettings: L10n.text("Charging Planner")
        case .automation: L10n.text("Automations")
        case .notifications: L10n.text("Notifications")
        case .plannerAlerts: L10n.text("Charging Planner Alerts")
        case .privacy: L10n.text("Privacy")
        case .localData: L10n.text("History on This Mac")
        case .backup: L10n.text("Backup & Transfer")
        case .updates: L10n.text("Hisingen Updates")
        }
    }

    /// Words a reader may type that the screen does not show. The English set always answers, and
    /// each language adds its own under the matching `search.terms` key.
    private var aliases: String {
        switch self {
        case .overview: "overview home attention problems status recent changes undo setup"
        case .account: "login sign in sign out polestar volvo credentials VIN test connection demo"
        case .remoteAuthorization: "remote command authorize authorization commands polestar volvo restricted scopes approved permissions reauthenticate"
        case .homeCharging: "connected services home assistant nexblue easee zaptec wallbox charger pair import earlier sessions"
        case .electricitySupplier: "connected services tibber supplier token home quarter hour"
        case .houseMeter: "connected services perific enegic house meter hushållsmätare han port load balancing"
        case .garage: "fleet nickname rename vehicle switch active vehicle theme per vehicle reorder mute"
        case .vehicleReferences: "warranty service date delivery usable battery capacity wltp override kilometrage"
        case .vehicleData: "data fetch readings telemetry VIN charging schedules air quality vehicle location maps weather software status diagnostics real time updates features"
        case .remoteFeatures: "remote commands lock climate charge window software remote feature"
        case .vehicleCapabilities: "capability matrix supported available TPMS support export"
        case .appearance: "theme color dark light mode create theme default share import"
        case .textSize: "font larger smaller accessibility zoom density spacing"
        case .vehicleAppearance: "image vehicle perspective battery range model badge license plate display name first reading"
        case .menuBar: "menu bar tint status icon style display"
        case .panel: "floating charging panel window size auto close"
        case .tabLayout: "tab card layout sections order reorder hide show customize custom widgets rows per page pagination history log"
        case .nowControls: "quick control actions limit step lock climate windows honk tailgate now"
        case .chargingLayout: "charging order statistics stat rows rearrange details chart"
        case .general: "general language time format clock am pm 24h 12h distance units temperature pressure fuel consumption"
        case .startup: "launch login start open dock icon badge"
        case .shortcuts: "keyboard shortcuts hotkeys keys record accessibility"
        case .electricity: "rate price zone tariff country market spot elspot elpris contract markup vat tax night fixed cost kwh grid carbon intensity emissions overstay idle fee parking grace"
        case .gridTariff: "network fee fuse capacity charge grid tariff operator vattenfall ellevio demand peaks"
        case .plannerSettings: "smart charging planner charging power cheapest hours estimate"
        case .automation: "autostart auto start routines calendar preconditioning schedule event cheap window sleep awake keep mac awake sleep prevention report"
        case .notifications: "alert warning sound quiet hours snooze low battery unlock rain threshold delay private banners mute badge daily summary phone"
        case .plannerAlerts: "charging planner notifications notify cheap window lead time tomorrow prices price threshold alert level quiet"
        case .privacy: "privacy permissions accessibility calendar dashboard screenshot redaction blur VIN plate coordinates device owner command authentication touch id"
        case .localData: "history location retention database prune samples erase sign out exports diagnostics sqlite vacuum log"
        case .backup: "settings actions transfer export import backup restore reset preferences sync icloud folder"
        case .updates: "app automatic update check download version frequency interval channel release about licence license report problem"
        }
    }

    private var localizedAliases: String {
        let key = "search.terms.\(rawValue)"
        let words = L10n.text(key)
        return words == key ? "" : words
    }

    @MainActor func matches(_ query: String) -> Bool {
        if matchedLabel(query) != nil { return true }
        return Self.words(in: [title, aliases, localizedAliases].joined(separator: " "),
                          satisfy: Self.searchTerms(query))
    }

    static func searchTerms(_ text: String) -> [Substring] {
        text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: L10n.displayLocale)
            .split { !$0.isLetter && !$0.isNumber }
    }

    /// Every term has to start a word or, once it is long enough to mean something, sit inside one,
    /// so "charging" finds "overcharging" and German compounds answer to their parts.
    static func words(in text: String, satisfy terms: [Substring]) -> Bool {
        let words = searchTerms(text)
        return terms.allSatisfy { term in
            words.contains { $0.hasPrefix(term) || (term.count >= 4 && $0.contains(term)) }
        }
    }

    static func owner(of feature: AppFeature) -> Self {
        if feature.isRemoteControl { return .remoteFeatures }
        switch feature {
        case .smartChargingPlanner: return .plannerSettings
        case .notifications: return .notifications
        case .updateChecks: return .updates
        default: return .vehicleData
        }
    }

    static func matches(_ item: TabItem, query: String) -> Bool {
        words(in: item.title + " " + item.detail, satisfy: searchTerms(query))
    }
}

/// The compact form: sections as one underlined row, with search beneath.
struct SettingsNavigationBar: View {
    @Binding var selection: SettingsSection
    @Binding var searchText: String
    let shortcuts: SettingsShortcuts
    var attention: [SettingsSection: Int] = [:]

    var body: some View {
        VStack(spacing: 8) {
            UnderlineSegments(
                options: SettingsSection.allCases.map { (value: $0, title: $0.title) },
                selection: Binding(
                    get: { selection },
                    set: { section in
                        withTransaction(Transaction(animation: nil)) {
                            searchText = ""
                            selection = section
                        }
                    }
                ),
                accessibilityLabel: L10n.text("Settings"),
                counts: attention
            )
            SettingsSearchField(text: $searchText, shortcuts: shortcuts)
        }
    }
}

struct SettingsSidebar: View {
    @Binding var selection: SettingsSection
    @Binding var searchText: String
    let shortcuts: SettingsShortcuts
    /// How many things in each section wait for the reader.
    var attention: [SettingsSection: Int] = [:]

    @FocusState private var listFocused: Bool

    private var isSearching: Bool { !SettingsDestination.searchTerms(searchText).isEmpty }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            SettingsSearchField(text: $searchText, shortcuts: shortcuts)

            ScrollView(.vertical) {
                VStack(alignment: .leading, spacing: 14) {
                    ForEach(SettingsSection.groups, id: \.self) { group in
                        VStack(alignment: .leading, spacing: 0) {
                            ForEach(group) { section in
                                SettingsSidebarRow(
                                    section: section,
                                    isSelected: selection == section && !isSearching,
                                    // The list takes the system ring's place with a frame on the row the
                                    // arrow keys move.
                                    isFocused: listFocused && selection == section,
                                    attention: attention[section] ?? 0
                                ) { choose(section) }
                            }
                        }
                    }
                }
            }
            .focusable()
            .focused($listFocused)
            .focusEffectDisabled()
            .onKeyPress(.upArrow) { step(-1) }
            .onKeyPress(.downArrow) { step(1) }
            .accessibilityElement(children: .contain)
            .accessibilityLabel(L10n.text("Settings"))
        }
        .padding(.vertical, 22)
        .padding(.horizontal, 22)
    }

    private func choose(_ section: SettingsSection) {
        searchText = ""
        selection = section
        listFocused = true
    }

    private func step(_ offset: Int) -> KeyPress.Result {
        let sections = SettingsSection.allCases
        guard let index = sections.firstIndex(of: selection),
              sections.indices.contains(index + offset) else { return .ignored }
        searchText = ""
        selection = sections[index + offset]
        return .handled
    }
}

private struct SettingsSidebarRow: View {
    let section: SettingsSection
    let isSelected: Bool
    let isFocused: Bool
    let attention: Int
    let action: () -> Void

    @State private var hovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 6) {
                Text(section.title)
                    .multilineTextAlignment(.leading)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                if attention > 0 {
                    Text(Format.number(Double(attention), decimals: 0))
                        .hisType(.label, weight: .semibold)
                        .monospacedDigit()
                        .foregroundStyle(HisingenTheme.semanticWarning)
                }
            }
            .hisType(.subhead)
            .foregroundStyle(isSelected || hovered ? HisingenTheme.ink : HisingenTheme.inkMuted)
            .padding(.horizontal, 12)
            .padding(.vertical, 4)
            .frame(minHeight: 32)
            // The panel's place mark, turned on its side for a vertical list.
            .overlay(alignment: .leading) {
                if isSelected {
                    Rectangle().fill(HisingenTheme.ink).frame(width: 2)
                        .accessibilityHidden(true)
                }
            }
            .overlay {
                if isFocused { Rectangle().strokeBorder(HisingenTheme.ink, lineWidth: 2).accessibilityHidden(true) }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .onHover { hovered = $0 }
        .hisAnimation(Motion.interaction, value: hovered)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
        .accessibilityValue(SettingsAttention.spoken(attention))
    }
}

private struct SettingsSearchField: View {
    @Environment(\.colorSchemeContrast) private var contrast
    @Binding var text: String
    let shortcuts: SettingsShortcuts
    @FocusState private var focused: Bool

    private var ruleColor: Color {
        if focused { return HisingenTheme.ink }
        return contrast == .increased ? HisingenTheme.cardBoundaryIncreased : HisingenTheme.inkMuted
    }

    var body: some View {
        HStack(spacing: 7) {
            Image(systemName: "magnifyingglass")
                .foregroundStyle(HisingenTheme.inkMuted)
                .accessibilityHidden(true)
            TextField(L10n.text("Search settings"), text: $text)
                .textFieldStyle(.plain)
                .focused($focused)
                .onSubmit {
                    if let first = shortcuts.results.first { shortcuts.open(first) }
                }
                .onExitCommand { if text.isEmpty { focused = false } else { text = "" } }
                .accessibilityLabel(L10n.text("Search settings"))
            if !text.isEmpty {
                Button { text = "" } label: {
                    Image(systemName: "xmark.circle.fill").foregroundStyle(HisingenTheme.inkMuted)
                }
                .buttonStyle(.pressable)
                .help(L10n.text("Clear Search"))
                .accessibilityLabel(L10n.text("Clear Search"))
            }
        }
        .hisType(.body)
        .padding(.horizontal, 2)
        .frame(minHeight: 34)
        // polestar.com's input: no box, a 1pt rule underneath, 2pt while it has focus.
        .overlay(alignment: .bottom) {
            Rectangle()
                .fill(ruleColor)
                .frame(height: focused ? 2 : 1)
                .accessibilityHidden(true)
                .allowsHitTesting(false)
        }
        .background {
            Button("") { focused = true }
                .keyboardShortcut("f", modifiers: .command)
                .opacity(0)
                .accessibilityHidden(true)
        }
    }
}

enum CapabilityFilter: String, CaseIterable, Identifiable {
    case all, supported, automatic, unavailable, serviceDependent
    var id: String { rawValue }

    var title: String {
        switch self {
        case .all: return L10n.text("All capabilities")
        case .supported: return L10n.text("Supported")
        case .automatic: return L10n.text("Automatic")
        case .unavailable: return L10n.text("Not available")
        case .serviceDependent: return L10n.text("Service dependent")
        }
    }

    func matches(_ support: VehicleCapabilitySupport) -> Bool {
        switch self {
        case .all: return true
        case .supported: return support == .supported
        case .automatic: return support == .vehicleManaged
        case .unavailable: return support == .unavailable
        case .serviceDependent: return support == .backendDependent
        }
    }
}
