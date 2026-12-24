import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct HistoryDashboardView: View {
    @Environment(\.colorSchemeContrast) private var contrast
    @Environment(\.locale) var locale
    let state: VehicleState

    let history: HistoryWorkspace

    /// A deep link from Info can target the observed activity after the initial database load.
    let initialSection: String?

    /// The reader's layout for this tab: what to draw, and in what order. The default draws
    /// everything exactly as designed.
    var layout: TabLayout = .everything
    var initialChargingSessionID: String? = nil
    var fleet = FleetSnapshot()
    /// Opens on this page instead of the one the reader left.
    var startPage: LogPage? = nil

    func draws(_ item: TabItemID) -> Bool { layout.draws(item) }

    func ordered<T>(_ entries: [T], by item: (T) -> TabItemID) -> [T] {
        let resolved = layout.isDefault ? TabLayout(items: TabItemCatalog.defaultItems(for: .history)) : layout
        return resolved.ordered(entries, by: item)
    }

    @Environment(\.preferencesStore) var preferences

    @Environment(\.accessibilityReduceMotion) var reduceMotion

    /// The system setting for readers who cannot separate the chart series by hue. The two series
    /// that share axes carry a dash pattern on the second one when this is on.
    @Environment(\.accessibilityDifferentiateWithoutColor) var differentiateWithoutColor

    @State var period: HistoryPeriod = .month
    /// Which group of sections the tab shows. All by default, so a jump from another tab always
    /// lands on its section.
    @State var sectionGroup: HistorySectionGroup = .all
    /// Which page the Log shows. A layout the reader arranged is one page and ignores it.
    @State var page: LogPage = .timeline
    @State var timelineFilter: TimelineFilter = .all
    @State var logDerived = LogDerived()
    /// Counts the loads that landed, so work built from the snapshot is redone when a row changed
    /// without changing how many there are.
    @State var snapshotRevision = 0
    @State var reviewYear: Int?
    @State var showsPlacesMap = false
    @State var showExportSheet = false
    @State var showYearText = false
    @State var showLease = false
    @State var showContracts = false
    @State var limits = Limits()
    /// The one day the timeline shows, for the period it was chosen in.
    @State var dayFocus: (day: Date, scope: String)?
    /// What the reader set up for this car's Log: trip rules and pinned charts.
    @State var logSettings = LogSettings()
    @State var showLogSetup = false
    @State var bulkClassified: (ids: [String], purpose: TripPurpose)?
    /// A session the reader deleted that can still be brought back.
    @State var sessionPendingDeletion: HistoricalChargingSession?

    @State var selectedSessionID: String?

    @State var sessionSearchText: String = ""
    @State var sessionFilter: ChargingSessionFilter?
    @State private var activityFilter: ActivityFilter = .all
    @State private var requestedSection: String?

    @State var tripSearchText: String = ""

    @State var tripSort: TripSort = .newest

    @State var expandedTripIDs: Set<String> = []

    @State var showHiddenTrips = false
    /// Restores applied this session; keeps the hidden list in sync without waiting for
    /// the next refresh to observe the preference change.
    @State var restoredTripIDs: Set<String> = []

    @State var mileageReportMonthStart: Date?

    /// Bumped by the manual Refresh button and fuel edits – reloads everything.
    @State var refreshToken = 0

    /// Bumped when the vehicle reports fresh data – reloads only the period-scoped queries
    /// (new trips/sessions/telemetry rows); the lifetime series barely move minute to minute.
    @State var dataToken = 0
    /// The reading the last period load started from, and when it started.
    @State var lastDataLoad: (reading: Date, startedAt: Date)?
    @State var reportMemory = PeriodReportMemory()

    @State var didInitialLoad = false

    // Starts true so the first paint shows the skeleton instead of a flash of empty cards;
    // the first successful load clears it.
    @State var isLoading = true

    @State var overlayPreviousSession = false

    /// Drives the selected-session curve card's live dot (same treatment as the live
    /// curve in ChargingCurveView).

    /// One base value the whole dashboard scales from, so the OS "larger text" setting grows
    /// the charts and captions instead of being ignored by hard-coded point sizes.
    @State private var expandedCollections: Set<String> = []
    /// Two columns in a dashboard window wide enough for them.
    @State private var isWide = false
    @ScaledMetric(relativeTo: .body) var chartHeight: CGFloat = 112

    enum HistoryPeriod: String, CaseIterable, Identifiable {
        case week = "7 Days"
        case month = "30 Days"
        case quarter = "90 Days"
        case year = "1 Year"
        case all = "All"
        case custom = "Custom…"
        var id: String { rawValue }
        var days: Int? {
            switch self {
            case .week: return 7
            case .month: return 30
            case .quarter: return 90
            case .year: return 365
            case .all, .custom: return nil
            }
        }
    }

    typealias TripSort = HistoryTripSort

    @State var fuelLitersText: String = ""

    @State var fuelPriceText: String = ""

    @State var fuelOdometerText: String = ""

    @State var showFuelSheet = false

    @State var fuelEntryPendingDeletion: HistoryWorkspace.FuelEntry?

    // The charging-session entry sheet. One set of fields covers both logging a session by hand
    // and editing a stored one; `editingChargingSession` says which.
    @State var showChargingSessionSheet = false
    @State var editingChargingSession: HistoricalChargingSession?
    @State var sessionStartedAt = Date().addingTimeInterval(-1_800)
    @State var sessionEndedAt = Date()
    @State var sessionLocationText = ""
    @State var sessionEnergyText = ""
    @State var sessionTotalPriceText = ""
    @State var sessionPricePerKwhText = ""
    @State var sessionPlace: ChargingSessionPlace = .publicCharging

    @State var tripEntry: TripEntrySheet.Request?
    @State var showMileageLog = false
    @State var tripDetails: [String: TripDetails] = [:]
    @State var journeySheet: JourneySheet?
    @State var correctingTrip: TripHistoryEntry?
    @State var placesRequest: PlacesSheet.Request?
    @State var journeyImportMessage: String?
    @State var costImport: CostImportSheet.Mode?
    @State var showChargingStatement = false
    @State var showTariffReplay = false
    @State var showChargingBudget = false
    @State var failedTripEdit: (vin: String, id: String, purpose: TripPurpose?)?
    @State var exportError: String?

    @State var exportNotice: String?

    @State var customRangeStart: Date = Calendar.current.date(byAdding: .day, value: -14, to: Date()) ?? Date()

    @State var customRangeEnd: Date = Date()

    @State var showCustomRangeEditor = false

    typealias HistoryDataSnapshot = VehicleHistoryLedger.DashboardSnapshot
    typealias LifetimeSnapshot = VehicleHistoryLedger.LifetimeSnapshot

    @State var snapshot = HistoryDataSnapshot()

    @State var lifetime = LifetimeSnapshot()

    /// Hidden-trip rows, loaded off the main actor when the hidden set changes so
    /// `hiddenTripsSection` only filters this cache instead of re-running `derivedTrips`
    /// on every render.
    @State var hiddenTripRows: [TripHistoryEntry] = []

    @State var tripDateStrings: [String: String] = [:]
    @State var sessionLabelStrings: [String: String] = [:]

    @State var selectedSessionSamples: [HistoricalChargingSample] = []
    @State var selectedSessionChargerPower: [VehicleMetricRecord] = []
    /// The price per kWh through the selected session, loaded apart from the curve because it
    /// may wait on Tibber. `loadedSessionPricesID` says which session it belongs to.
    @State var selectedSessionPrices: SessionPriceSeries?
    @State var loadedSessionPricesID: String?
    @State var noteDrafts: [String: String] = [:]
    @State var failedNoteIDs: Set<String> = []
    @FocusState var focusedNoteID: String?
    /// Notes the reader wrote on sessions, keyed by session id; loaded with the dashboard and
    /// updated in place when one is saved.
    @State var sessionNotes: [String: String] = [:]
    @State var loadedSessionCurveID: String?

    @State var presentation = HistoryPresentationSnapshot()

    @State var tripPresentation = HistoryTripPresentation()

    @State var filteredSessionRows: [HistoricalChargingSession] = []

    @State var selectedSessionCurvePoints: [HistoryInsights.ChargingCurvePoint] = []

    @State var loadedLifetimeKey: String?

    @State var previousSessionCurve: [HistoryInsights.ChargingCurvePoint] = []

    @Environment(\.homeCharging) var homeCharging
    /// The car's part of the house's metered electricity for the period, when a house meter (Tibber or
    /// Perific) is connected and a home charger measured sessions in it.
    @State var houseLoad: HouseLoadShare?

    /// Inclusive date window for the selected period. `nil` means "no filter" (the All case).
    var activeRange: ClosedRange<Date>? {
        let calendar = Calendar.current
        switch period {
        case .all:
            return nil
        case .custom:
            let low = calendar.startOfDay(for: min(customRangeStart, customRangeEnd))
            let highDay = calendar.startOfDay(for: max(customRangeStart, customRangeEnd))
            let high = calendar.date(byAdding: .day, value: 1, to: highDay) ?? max(customRangeStart, customRangeEnd)
            return low...high
        default:
            guard let days = period.days,
                  let low = calendar.date(byAdding: .day, value: -days, to: Date()) else { return nil }
            return low...Date().addingTimeInterval(60)
        }
    }

    var trips: [TripHistoryEntry] { tripPresentation.trips }
    /// Period-scoped, hidden-filtered, search-ignored: what the summary cards describe.
    var aggregateTrips: [TripHistoryEntry] { tripPresentation.aggregateTrips }

    var tripFilterText: String { tripSearchText.trimmingCharacters(in: .whitespacesAndNewlines) }

    var chargingSessions: [HistoricalChargingSession] {
        guard let sessionPendingDeletion else { return snapshot.chargingSessions }
        return snapshot.chargingSessions.filter { $0.id != sessionPendingDeletion.id }
    }

    var commands: [RemoteCommandAuditRecord] { snapshot.commands }

    var batteryHealthRecords: [BatteryHealthRecord] { lifetime.batteryHealthRecords }

    var airQualityRecords: [AirQualityRecord] { snapshot.airQualityRecords }

    var telemetryRecords: [HistoricalTelemetryRecord] { snapshot.telemetryRecords }

    var allTimeTelemetryRecords: [HistoricalTelemetryRecord] { lifetime.allTimeTelemetryRecords }

    var fuelEntries: [HistoryWorkspace.FuelEntry] { lifetime.fuelEntries }

    var cabinClimateRecords: [HistoryWorkspace.CabinClimateRecord] { lifetime.cabinClimateRecords }

    var efficiencyPoints: [HistoryInsights.EfficiencyPoint] {
        presentation.efficiencyPoints
    }

    var combustionConsumptionPoints: [HistoryInsights.EfficiencyPoint] {
        presentation.combustionConsumptionPoints
    }

    var odometerPoints: [HistoryInsights.OdometerPoint] {
        presentation.odometerPoints
    }

    var allTimeOdometerPoints: [HistoryInsights.OdometerPoint] {
        presentation.allTimeOdometerPoints
    }

    var selectedSession: HistoricalChargingSession? {
        guard let selectedSessionID else { return nil }
        return chargingSessions.first { $0.id.caseInsensitiveCompare(selectedSessionID) == .orderedSame }
    }

    var selectedSessionCurve: [HistoryInsights.ChargingCurvePoint] {
        selectedSessionCurvePoints
    }

    var filteredSessionsForPicker: [HistoricalChargingSession] {
        filteredSessionRows
    }

    var commandStatistics: HistoryInsights.CommandStatistics {
        presentation.commandStatistics
    }

    var hasAnyDataInRange: Bool {
        !trips.isEmpty || !chargingSessions.isEmpty || !commands.isEmpty || !snapshot.activities.isEmpty
            || airQualityRecords.count >= 2 || odometerPoints.count >= 3
            || !tyreRecords.isEmpty || !warningEvents.isEmpty
            || efficiencyPoints.count >= 3 || combustionConsumptionPoints.count >= 3
    }

    /// The store could not be read, so nothing below is evidence about the user's history.
    var storeUnreadable: Bool { snapshot.storeUnreadable }

    var hasAnyDataAtAll: Bool {
        hasAnyDataInRange || snapshot.hasHistoryOutsideRange
            || !batteryHealthRecords.isEmpty || !fuelEntries.isEmpty
            || cabinClimateRecords.count >= 2 || !allTimeTelemetryRecords.isEmpty
    }

    struct SmoothedPoint: Identifiable {
        let id: Int64
        let timestamp: Date
        let value: Double
    }

    var observedChangesCard: some View {
        HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "clock.arrow.circlepath", title: L10n.text("Observed Changes"), color: HisingenTheme.chartInfo)
                PaginatedSection(items: snapshot.activities, pageSize: preferences.historyPageSize(for: .historyActivity),
                                 resetKeys: [periodScopeKey],
                                 emptyMessage: L10n.text("No activity was recorded in this period.")) { visible, footer in
                    VehicleActivityList(events: Array(visible))
                    footer
                }
            }
        }
    }

    enum HistorySectionGroup: String, CaseIterable, Hashable {
        case all, charging, driving, energy, climate, activity, status

        var title: String {
            switch self {
            case .all: return L10n.text("All")
            case .charging: return L10n.text("Charging")
            case .driving: return L10n.text("Driving")
            case .energy: return L10n.text("Energy & Fuel")
            case .climate: return L10n.text("Cabin")
            case .activity: return L10n.text("Activity")
            case .status: return L10n.text("Status")
            }
        }

        func contains(_ sectionID: String) -> Bool {
            if self == .all || sectionID == "overview" { return true }
            if ["month", "limits", "year-review"].contains(sectionID) { return self == .charging || self == .driving }
            if sectionID == "timeline" { return self == .activity }
            return HistoryCollection.forSection(sectionID)?.group == self
        }
    }

    private enum ActivityFilter: String, CaseIterable {
        case all, observations, warnings, commands

        var title: String {
            switch self {
            case .all: return L10n.text("All")
            case .observations: return L10n.text("Observed Changes")
            case .warnings: return L10n.text("Warnings")
            case .commands: return L10n.text("Commands")
            }
        }

        func shows(_ id: String) -> Bool {
            switch self {
            case .all: return true
            case .observations: return id == "activity"
            case .warnings: return id == "warnings"
            case .commands: return id == "automations"
            }
        }
    }

    private enum HistoryCollection: String {
        case sessions, chargingSummary, driving, energy, cabin, activity, status

        static func forSection(_ id: String) -> Self? {
            switch id {
            case "charging-sessions", "charging-curve": return .sessions
            case "charging-history", "monthly-charging", "charge-locations": return .chargingSummary
            case "trips", "driving-patterns", "distance", "routes", "monthly-mileage", "odometer": return .driving
            case "efficiency", "consumption", "fuel-economy", "recent-fills", "emissions", "reports": return .energy
            case "air-cleaning", "air-quality", "cabin-climate": return .cabin
            case "activity", "warnings", "automations": return .activity
            case "battery-health", "tyre-pressure": return .status
            default: return nil
            }
        }

        var group: HistorySectionGroup {
            switch self {
            case .sessions, .chargingSummary: return .charging
            case .driving: return .driving
            case .energy: return .energy
            case .cabin: return .climate
            case .activity: return .activity
            case .status: return .status
            }
        }

        /// Looked up now and then rather than read on each visit, so All folds it to a row.
        var isReference: Bool { [.energy, .cabin, .status].contains(self) }

        var title: String {
            self == .chargingSummary ? L10n.text("Charging Summary") : group.title
        }
    }

    private struct HistoryRun: Identifiable {
        let collection: HistoryCollection?
        var sections: [HistorySection]
        var id: String { "group-\(sections[0].id)" }
    }

    /// A named view rather than a `some View` helper: Swift 6.4.2 (Xcode 27.2) aborts while
    /// lowering the dashboard when the column's opaque result sits inside the animated
    /// `dashboardContent` getter.
    private struct HistoryColumn: View {
        let dashboard: HistoryDashboardView
        let runs: [HistoryRun]

        var body: some View {
            LazyVStack(spacing: HisingenTheme.sectionSpacing) {
                ForEach(runs) { run in
                    dashboard.historyRun(run)
                        .id(run.id)
                }
            }
            .frame(maxWidth: .infinity)
        }
    }

    struct HistorySection: Identifiable {
        let id: String
        let title: String
        let isVisible: Bool

        var item: TabItemID? { TabItemID(rawValue: "history-\(id)") }
    }

    var historySections: [HistorySection] {
        [
            HistorySection(id: "overview", title: L10n.text("Overview"), isVisible: true),
            HistorySection(id: "timeline", title: L10n.text("Timeline"), isVisible: hasAnyDataInRange),
            HistorySection(id: "activity", title: L10n.text("Observed Changes"), isVisible: !snapshot.activities.isEmpty),
            HistorySection(id: "warnings", title: L10n.text("Warning Timeline"), isVisible: !warningEvents.isEmpty),
            HistorySection(id: "month", title: L10n.text("Month Comparison"), isVisible: hasMonthComparison),
            HistorySection(id: "limits", title: L10n.text("Budget and Lease"), isVisible: hasAnyDataAtAll),
            HistorySection(id: "routes", title: L10n.text("Places and Routes"), isVisible: showsRoutes),
            HistorySection(id: "year-review", title: L10n.text("Year in Review"), isVisible: !logDerived.years.isEmpty),
            HistorySection(id: "air-cleaning", title: L10n.text("Air Cleaning"),
                           isVisible: snapshot.activities.contains(where: { $0.kind == .airCleaning })),
            HistorySection(id: "emissions", title: L10n.text("Emissions"), isVisible: emissionsComparison != nil),
            HistorySection(id: "driving-patterns", title: L10n.text("Driving Patterns"), isVisible: !aggregateTrips.isEmpty),
            HistorySection(id: "distance", title: L10n.text("Distance"), isVisible: !aggregateTrips.isEmpty),
            HistorySection(id: "monthly-mileage", title: L10n.text("Monthly Mileage"), isVisible: !mileageReports.isEmpty),
            HistorySection(id: "trips", title: L10n.text("Trips"),
                           isVisible: !aggregateTrips.isEmpty || !hiddenTrips.isEmpty),
            HistorySection(id: "charging-sessions", title: L10n.text("Charging Sessions"),
                           isVisible: !chargingSessions.isEmpty),
            HistorySection(id: "charging-curve", title: L10n.text("Charging Curve"),
                           isVisible: selectedSession != nil),
            HistorySection(id: "monthly-charging", title: L10n.text("Charging by Month"),
                           isVisible: !chargingSessions.isEmpty),
            HistorySection(id: "charge-locations", title: L10n.text("Charge Locations"),
                           isVisible: !preferences.privacyRedactionEnabled && !chargingSessions.isEmpty),
            HistorySection(id: "reports", title: L10n.text("Period Report"), isVisible: true),
            HistorySection(id: "charging-history", title: L10n.text("Charging Trends"),
                           isVisible: !chargingSessions.isEmpty),
            HistorySection(id: "fuel-economy", title: L10n.text("Fuel Economy"), isVisible: !fuelEntries.isEmpty),
            HistorySection(id: "recent-fills", title: L10n.text("Recent Fill-ups"), isVisible: state.powertrain.hasCombustionEngine || !fuelEntries.isEmpty),
            HistorySection(id: "efficiency", title: L10n.text("Efficiency"),
                           isVisible: efficiencyPoints.count >= 3),
            HistorySection(id: "consumption", title: L10n.text("Consumption"),
                           isVisible: combustionConsumptionPoints.count >= 3),
            HistorySection(id: "odometer", title: L10n.text("Odometer"),
                           isVisible: odometerPoints.count >= 3),
            HistorySection(id: "battery-health", title: L10n.text("Battery Health"),
                           isVisible: !batteryHealthRecords.isEmpty || snapshot.batteryLevels.count >= 3),
            HistorySection(id: "tyre-pressure", title: L10n.text("Tyre Pressure"),
                           isVisible: tyreRecords.count >= 2),
            HistorySection(id: "air-quality", title: L10n.text("Air Quality"),
                           isVisible: airQualityRecords.count >= 2),
            HistorySection(id: "cabin-climate", title: L10n.text("Cabin Climate"),
                           isVisible: cabinClimateRecords.count >= 2),
            HistorySection(id: "automations", title: L10n.text("Automations"), isVisible: !commands.isEmpty),
            // The terminal states, first because every other state is a claim about the data and
            // this one says the data could not be reached at all.
            HistorySection(id: "store-unreadable", title: L10n.text("History could not be read"),
                           isVisible: storeUnreadable),
            HistorySection(id: "empty", title: L10n.text("No history yet"),
                           isVisible: !storeUnreadable && hasAnyDataAtAll == false),
            HistorySection(id: "nothing-in-range", title: L10n.text("Nothing in this period"),
                           isVisible: !storeUnreadable && hasAnyDataAtAll && !hasAnyDataInRange)
        ]
    }

    var visibleHistorySections: [HistorySection] {
        let drawn = historySections.filter { section in
            guard section.isVisible else { return false }
            // The terminal states are never composable: a reader who emptied the tab still
            // needs to be told the store could not be read, or that nothing was recorded.
            guard let item = section.item else { return true }
            return draws(item)
        }
        // The reader's order, with the terminal states left where they are: they describe the
        // data, not the layout, and belong at the end whichever way the cards are arranged.
        let grouped = drawn.filter { $0.item == nil || showsOnPage($0.id) }
        let cards = grouped.compactMap { section in section.item.map { (section: section, item: $0) } }
        return ordered(cards, by: \.item).map(\.section) + grouped.filter { $0.item == nil }
    }

    var showsChargingSummary: Bool {
        draws(.historyChargingHistory) && !chargingSessions.isEmpty && showsOnPage("charging-history")
    }

    /// The shipped layout is three pages. An arranged one is a single page in the reader's order.
    var usesPages: Bool { layout.includesNewItems && draws(.historyPeriodPicker) }

    private func showsOnPage(_ sectionID: String) -> Bool {
        guard usesPages else { return !draws(.historyPeriodPicker) || sectionGroup.contains(sectionID) }
        guard LogPage.holding(sectionID) == page else { return false }
        switch page {
        case .timeline: return timelineFilter.shows(sectionID)
        case .trends: return sectionGroup.contains(sectionID)
        case .reports: return true
        }
    }

    /// The groups Trends can be narrowed to: activity has its place on the timeline.
    var trendGroups: [HistorySectionGroup] { HistorySectionGroup.allCases.filter { !usesPages || $0 != .activity } }

    /// Every section with something in it, whichever page it is on.
    private var jumpDestinations: [HistorySection] {
        guard usesPages else { return visibleHistorySections }
        let cards = historySections.compactMap { section -> (section: HistorySection, item: TabItemID)? in
            guard section.isVisible, section.id != "charging-curve", let item = section.item, draws(item) else { return nil }
            return (section, item)
        }
        return ordered(cards, by: \.item).map(\.section)
    }

    var embedsChargingCurve: Bool {
        layout.includesNewItems && draws(.historyChargingSessions) && draws(.historyChargingCurve)
    }

    private var historyRuns: [HistoryRun] {
        let pinned = pinnedOnThisPage
        let sections = visibleHistorySections
        return (sections.filter { pinned.contains($0.id) } + sections.filter { !pinned.contains($0.id) }).reduce(into: []) { runs, section in
            if embedsChargingCurve && section.id == "charging-curve" { return }
            let collection = layout.includesNewItems && !pinned.contains(section.id) ? HistoryCollection.forSection(section.id) : nil
            // One heading per group: a card joins its group wherever the first of them stands.
            if let collection, let run = runs.firstIndex(where: { $0.collection == collection }) {
                runs[run].sections.append(section)
            } else {
                runs.append(HistoryRun(collection: collection, sections: [section]))
            }
        }
    }

    var dashboardContent: some View {
        let runs = historyRuns
        return Group {
            if isWide, runs.count > 1 {
                let columns = wideColumns(runs)
                HStack(alignment: .top, spacing: HisingenTheme.sectionSpacing) {
                    HistoryColumn(dashboard: self, runs: columns.leading)
                    HistoryColumn(dashboard: self, runs: columns.trailing)
                }
            } else {
                HistoryColumn(dashboard: self, runs: runs)
                    .frame(maxWidth: isWide ? LogColumns.singleWidth : .infinity)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .hisAnimation(Motion.cardChange, value: periodDataKey)
        .hisAnimation(Motion.layout, value: sessionCurveKey)
    }

    /// Timeline keeps its lists in one column and the period's summary beside them. The other pages
    /// are independent cards, dealt out by size: a folded group counts as its one row even when
    /// open, so opening it never moves another card across.
    private func wideColumns(_ runs: [HistoryRun]) -> (leading: [HistoryRun], trailing: [HistoryRun]) {
        if usesPages, page == .timeline {
            let summary = runs.filter { $0.sections.first?.id == "overview" }
            let lists = runs.filter { $0.sections.first?.id != "overview" }
            if !summary.isEmpty, !lists.isEmpty { return (lists, summary) }
        }
        let columns = LogColumns.balanced(runs.map { run in
            foldsToRow(run) ? 1 : run.sections.reduce(0) { $0 + LogColumns.weight(of: $1.id) }
        })
        return (columns.leading.map { runs[$0] }, columns.trailing.map { runs[$0] })
    }

    private func foldsToRow(_ run: HistoryRun) -> Bool {
        run.collection?.isReference == true && sectionGroup == .all && draws(.historyPeriodPicker) && page != .reports
    }

    @ViewBuilder
    private func historyRun(_ run: HistoryRun) -> some View {
        if let collection = run.collection, foldsToRow(run) {
            ReferenceSection(
                title: collection.title, contents: run.sections.map(\.title),
                isExpanded: Binding(
                    get: { expandedCollections.contains(collection.rawValue) },
                    set: { open in
                        if open { expandedCollections.insert(collection.rawValue) }
                        else { expandedCollections.remove(collection.rawValue) }
                    }
                )
            ) {
                ForEach(run.sections) { section in
                    historySectionContent(section.id).id(section.id)
                }
            }
        } else if let collection = run.collection, collection != .sessions,
           run.sections.count > 1 || collection == .activity {
            Card {
                VStack(alignment: .leading, spacing: 12) {
                    CardHeader(symbol: "", title: collection.title, color: HisingenTheme.ink)
                    if collection == .activity, run.sections.count > 1 {
                        activityFilterPicker(for: run.sections)
                    }
                    let sections = collection == .activity && run.sections.contains(where: { activityFilter.shows($0.id) })
                        ? run.sections.filter { activityFilter.shows($0.id) }
                        : run.sections
                    ForEach(sections) { section in
                        if section.id != sections.first?.id { PanelRule() }
                        historySectionContent(section.id).id(section.id)
                    }
                }
                .environment(\.historyCardEmbedded, true)
            }
        } else {
            ForEach(run.sections) { section in
                historySectionContent(section.id).id(section.id)
            }
        }
    }

    private func activityFilterPicker(for sections: [HistorySection]) -> some View {
        let options = ActivityFilter.allCases.filter { filter in sections.contains { filter.shows($0.id) } }
        return UnderlineSegments(
            options: options.map { ($0, $0.title) },
            selection: Binding(
                get: { options.contains(activityFilter) ? activityFilter : .all },
                set: { activityFilter = $0 }
            ),
            accessibilityLabel: L10n.text("Activity type")
        )
    }

    @ViewBuilder
    private func historySectionContent(_ id: String) -> some View {
        switch id {
        case "overview":
            logOverview
        case "timeline": timelineCard
        case "activity": observedChangesCard
        case "month": monthComparisonCard
        case "limits": limitsCard
        case "routes": routesCard
        case "year-review": yearReviewCard
        case "air-cleaning": airCleaningCyclesCard
        case "emissions": emissionsCard
        case "driving-patterns": drivingPatternsCard
        case "distance": distanceChartCard
        case "monthly-mileage": monthlyMileageReportCard
        case "reports":
            PeriodReportCard(history: history, state: state, fleet: fleet,
                             revision: "\(refreshToken)_\(dataToken)", memory: reportMemory,
                             onPeriodChange: { mileageReportMonthStart = Calendar.current.dateInterval(of: .month, for: $0.start)?.start })
                .defaultAppStorage(preferences.d)
        case "trips": tripListCard
        case "charging-sessions": chargingSessionsCard
        case "charging-curve":
            sessionDetail.transition(.opacity)
        case "monthly-charging": monthlyChargingCard
        case "charge-locations": locationBreakdownCard
        case "charging-history": chargingHistoryCard
        case "fuel-economy": fuelEconomyCard
        case "recent-fills": recentFillsCard
        case "efficiency": efficiencyChartCard
        case "consumption": combustionConsumptionCard
        case "odometer": odometerChartCard
        case "battery-health": batteryHealthCard
        case "tyre-pressure": tyrePressureCard
        case "warnings": warningTimelineCard
        case "air-quality": airQualityCard
        case "cabin-climate": cabinClimateCard
        case "automations": automationHistoryCard
        case "store-unreadable": storeUnreadableCard.transition(.opacity)
        case "empty": emptyCard.transition(.opacity)
        case "nothing-in-range": nothingInRangeCard.transition(.opacity)
        default: EmptyView()
        }
    }

    /// Where to go and what to take away: the jump list and the exports, behind one button.
    var logMenu: some View {
        Menu {
            Menu(L10n.text("Jump to section")) {
                ForEach(jumpDestinations) { section in
                    Button(section.title) { requestHistoryJump(section.id) }
                }
            }
            if usesPages { pinnedChartsMenu }
            Divider()
            Button(L10n.text("Export…")) { showExportSheet = true }
                .disabled(storeUnreadable || isLoading)
            Button(L10n.text("Copy Summary")) { copySummary() }
                .disabled(storeUnreadable || isLoading)
            Divider()
            tripEntryMenuItems
            Divider()
            Button(L10n.text("Import Charging Receipts…")) { costImport = .receipts }
            Button(L10n.text("Reconcile a Bill…")) { costImport = .bill }
            Button(L10n.text("Employer Charging Statement…")) { showChargingStatement = true }
            Button(L10n.text("Compare Two Contracts…")) { showTariffReplay = true }
            Button(L10n.text("Charging Budget…")) { showChargingBudget = true }
            Divider()
            Button(L10n.text("Log Setup…")) { showLogSetup = true }
        } label: {
            HeaderIcon(symbol: "ellipsis.circle")
        }
        .menuStyle(.button)
        .buttonStyle(.pressable)
        .menuIndicator(.hidden)
        .fixedSize()
        .frame(minWidth: 28, minHeight: 32)
        .help(L10n.text("Jump to section or export"))
        .accessibilityLabel(L10n.text("Jump to section or export"))
    }

    var showsHistoryExportHeader: Bool {
        draws(.historyPeriodPicker) || initialSection == "export"
    }

    // In parts, because the compiler gives up on one chain this long.
    var body: some View {
        lifecycle(logDialogs(loading(entryDialogs(scrollingLog))))
    }

    private var scrollingLog: some View {
        ScrollViewReader { proxy in
            VStack(spacing: HisingenTheme.sectionSpacing) {
                if draws(.historyPeriodPicker) {
                    periodPicker.id("history-export")
                } else if showsHistoryExportHeader {
                    HStack {
                        Spacer()
                        exportButton
                    }
                    .padding(.horizontal, HisingenTheme.cardPadding)
                    .id("history-export")
                }

                if isLoading && !didInitialLoad {
                    loadingSkeleton
                        .transition(.opacity)
                } else {
                    dashboardContent
                        .transition(.opacity)
                }
            }
            .frame(maxWidth: .infinity)
            .onGeometryChange(for: Bool.self) { [textScale = preferences.textSize.scale] geometry in
                LogColumns.fits(geometry.size.width, textScale: textScale)
            } action: { isWide = $0 }
            .hisAnimation(Motion.entrance, value: didInitialLoad)
            .task(id: didInitialLoad) {
                guard didInitialLoad else { return }
                if let initialChargingSessionID, let session = chargingSessions.first(where: {
                    $0.id.caseInsensitiveCompare(initialChargingSessionID) == .orderedSame
                }) {
                    selectedSessionID = session.id
                    if draws(.historyChargingCurve) {
                        requestHistoryJump("charging-curve")
                        return
                    }
                }
                if let initialSection { openInitialSection(initialSection) }
            }
            .task(id: requestedSection) {
                guard let requestedSection else { return }
                await scrollHistory(to: requestedSection, with: proxy)
                if !Task.isCancelled, self.requestedSection == requestedSection { self.requestedSection = nil }
            }
        }
    }

    private func entryDialogs(_ content: some View) -> some View {
        content
        .background(logSheets)
        .sheet(isPresented: $showFuelSheet) { fuelEntrySheet }
        .sheet(isPresented: $showChargingSessionSheet) { chargingSessionEntrySheet }
        .sheet(item: $tripEntry) { tripEntrySheet($0) }
        .sheet(isPresented: $showMileageLog) { mileageLogSheet }
        .sheet(item: $costImport) { mode in
            CostImportSheet(mode: mode, history: history, preferences: preferences,
                            vin: state.identity.vin, onChange: bumpRefresh)
        }
        .sheet(isPresented: $showChargingBudget) {
            ChargingBudgetSheet(history: history, preferences: preferences)
        }
        .sheet(isPresented: $showTariffReplay) {
            TariffReplaySheet(history: history, preferences: preferences)
        }
        .sheet(isPresented: $showChargingStatement) {
            ChargingStatementSheet(history: history, preferences: preferences, vin: state.identity.vin)
        }
        .sheet(item: $journeySheet) { journeySheetView($0) }
        .sheet(item: $correctingTrip) { tripCorrectionSheet($0) }
        .sheet(item: $placesRequest) { PlacesSheet(request: $0, history: history, onChange: bumpRefresh) }
        .alert(L10n.text("Journey Log"), isPresented: Binding(
            get: { journeyImportMessage != nil },
            set: { if !$0 { journeyImportMessage = nil } }
        )) {
            Button(L10n.text("OK"), role: .cancel) { journeyImportMessage = nil }
        } message: {
            Text(journeyImportMessage ?? "")
        }
        .alert(L10n.text("Export failed"), isPresented: Binding(
            get: { exportError != nil },
            set: { if !$0 { exportError = nil } }
        )) {
            Button(L10n.text("OK"), role: .cancel) { exportError = nil }
        } message: {
            Text(exportError ?? "")
        }
        .overlay(alignment: .bottom) {
            VStack(spacing: 6) {
                RemovalUndoBar(history: history, onRestore: bumpRefresh)
                sessionDeletionNotice
                exportNoticeView
            }
        }
        .hisAnimation(Motion.stateChange, value: exportNotice)
        .hisAnimation(Motion.stateChange, value: sessionPendingDeletion?.id)
        .confirmationDialog(
            L10n.text("Delete this fill-up?"),
            isPresented: Binding(get: { fuelEntryPendingDeletion != nil },
                                 set: { if !$0 { fuelEntryPendingDeletion = nil } }),
            presenting: fuelEntryPendingDeletion
        ) { entry in
            Button(L10n.text("Delete"), role: .destructive) {
                history.deleteFuelEntry(id: entry.id)
                fuelEntryPendingDeletion = nil
                bumpRefresh()
            }
            Button(L10n.text("Cancel"), role: .cancel) { fuelEntryPendingDeletion = nil }
        } message: { entry in
            Text(L10n.format("%@ · %@",
                             Format.dateFormatter.string(from: entry.date),
                             Format.fuelVolume(liters: entry.liters, unit: preferences.fuelVolumeUnit)))
        }
    }

    private func loading(_ content: some View) -> some View {
        content
        .task(id: periodLoadKey) { await loadDashboardData() }
        .task(id: spotCostKey) { await backfillSpotCosts() }
        .task(id: tripPresentationKey) { await loadTripPresentation() }
        .task(id: derivedKey) { await loadDerived() }
        .task(id: limitsKey) { await loadLimits() }
        .task(id: sessionPresentationKey) { await loadSessionPresentation() }
        .task(id: sessionCurveLoadKey) { await loadSessionCurves() }
        .task(id: selectedSession?.id) { await loadSessionPrices() }
        .onChange(of: locale.identifier) { _, _ in refreshSearchLabels() }
        .onChange(of: preferences.privacyRedactionEnabled) { _, privateMode in
            if privateMode {
                sessionSearchText = ""
                if case .place? = sessionFilter { sessionFilter = nil }
            }
            refreshSearchLabels()
        }
        .task(id: state.dataTimestamp) { await reloadForNewReading() }
        .onChange(of: selectedSessionID) { _, newValue in
            preferences.setSelectedHistorySession(newValue, for: state.identity.vin)
        }
    }

    private func logDialogs(_ content: some View) -> some View {
        content
        .task(id: sessionPendingDeletion?.id) { await expireSessionDeletion() }
        .onDisappear { commitSessionDeletion() }
        .sheet(isPresented: $showLogSetup) {
            LogSetupSheet(settings: logSettings, places: knownPlaces, history: history, onPlacesChange: bumpRefresh) { rules in
                updateLogSettings { $0.rules = rules }
                applyTripRules()
                refreshSearchLabels()
            }
        }
    }

    private func lifecycle(_ content: some View) -> some View {
        content
        .onChange(of: LogDayRequest.shared.target) { _, _ in openRequestedDay() }
        .onChange(of: page) { _, page in preferences.logPage = page.rawValue }
        .onChange(of: period) { _, period in
            if period != .custom { preferences.logPeriod = period.rawValue }
        }
        .onAppear {
            logSettings = preferences.logSettings(for: state.identity.vin)
            page = startPage ?? preferences.logPage.flatMap(LogPage.init) ?? .timeline
            if !didInitialLoad, let stored = preferences.logPeriod.flatMap(HistoryPeriod.init) { period = stored }
            if selectedSessionID == nil && initialChargingSessionID == nil {
                selectedSessionID = preferences.selectedHistorySession(for: state.identity.vin)
            }
            openRequestedDay()
        }
        .onChange(of: state.identity.vin) { _, _ in openRequestedDay() }
    }

    private func openInitialSection(_ id: String) {
        if id == "export" {
            requestHistoryJump(id)
            showExportSheet = !storeUnreadable
            return
        }
        showPage(holding: id)
        let sections = visibleHistorySections
        let activityDestination = id == "activity" ? sections.first(where: { HistoryCollection.forSection($0.id) == .activity }) : nil
        if let destination = sections.first(where: { $0.id == id }) ?? activityDestination ?? sections.first {
            requestHistoryJump(destination.id)
        }
    }

    // MARK: - Pinned charts

    /// Charts the reader keeps on top of Trends, each on its own instead of inside its group.
    private var pinnedOnThisPage: Set<String> {
        usesPages && page == .trends && sectionGroup == .all ? Set(logSettings.pinnedSections) : []
    }

    private var pinnedChartsMenu: some View {
        Menu(L10n.text("Keep on Top of Trends")) {
            ForEach(jumpDestinations.filter { LogPage.holding($0.id) == .trends }) { section in
                Toggle(section.title, isOn: Binding(
                    get: { logSettings.pinnedSections.contains(section.id) },
                    set: { pinned in
                        updateLogSettings { settings in
                            settings.pinnedSections.removeAll { $0 == section.id }
                            if pinned { settings.pinnedSections.append(section.id) }
                        }
                    }
                ))
            }
        }
    }

    func requestHistoryJump(_ id: String) {
        showPage(holding: id)
        let collection = HistoryCollection.forSection(id)
        if collection == .activity { activityFilter = .all }
        if let collection, collection.isReference { expandedCollections.insert(collection.rawValue) }
        requestedSection = id
    }

    /// Puts the page and filter where a section is, so a jump to it never lands on nothing.
    private func showPage(holding id: String) {
        guard usesPages, id != "export" else { return }
        page = LogPage.holding(id)
        if page == .timeline, !timelineFilter.shows(id) { timelineFilter = .holding(id) }
        if page == .trends, !sectionGroup.contains(id) { sectionGroup = .all }
    }

    private func scrollHistory(to id: String, with proxy: ScrollViewProxy) async {
        if id == "export" {
            proxy.scrollTo("history-export", anchor: .top)
            return
        }
        guard let run = historyRuns.first(where: { $0.sections.contains { $0.id == id } })
                ?? (id == "charging-curve" && embedsChargingCurve
                    ? historyRuns.first(where: { $0.sections.first?.id == "charging-sessions" })
                    : nil) else { return }
        if run.sections.count > 1 || id == "charging-curve" {
            proxy.scrollTo(run.id, anchor: .top)
            await Task.yield()
            guard !Task.isCancelled else { return }
            withAnimation(Motion.resolve(Motion.layout)) {
                proxy.scrollTo(id, anchor: .top)
            }
        } else {
            withAnimation(Motion.resolve(Motion.layout)) {
                proxy.scrollTo(run.id, anchor: .top)
            }
        }
    }

    @ViewBuilder
    private var exportNoticeView: some View {
        if let exportNotice {
            Label(exportNotice, systemImage: "checkmark.circle.fill")
                .hisType(.caption, weight: .semibold)
                .padding(.horizontal, 10)
                .padding(.vertical, 7)
                .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0))
                .transition(.opacity)
                .padding(.bottom, 12)
                .accessibilityElement(children: .combine)
        }
    }

    var loadingSkeleton: some View {
        VStack(spacing: HisingenTheme.sectionSpacing) {
            // The first skeleton card carries the label; the two below it are shapes. Three cards
            // each announcing "Loading history…" told a VoiceOver reader the same thing three times
            // and read as three separate loads.
            ForEach(0..<3, id: \.self) { index in
                Card {
                    VStack(alignment: .leading, spacing: 10) {
                        if index == 0 {
                            CardHeader(symbol: "chart.xyaxis.line", title: L10n.text("Loading history…"), color: HisingenTheme.chartInfo)
                        } else {
                            CardHeader(symbol: "chart.xyaxis.line", title: " ", color: HisingenTheme.chartInfo)
                                .accessibilityHidden(true)
                        }
                        RoundedRectangle(cornerRadius: 0).frame(height: chartHeight)
                        HStack { ForEach(0..<3, id: \.self) { _ in RoundedRectangle(cornerRadius: 0).frame(height: 34) } }
                    }
                }
                .redacted(reason: .placeholder)
            }
        }
        .accessibilityLabel(L10n.text("Loading history"))
    }

    /// A card that has nothing to draw yet: its name and the one thing that would fill it.
    func emptyLine(symbol: String, title: String, text: String) -> some View {
        HistoryCardSurface {
            VStack(alignment: .leading, spacing: 4) {
                HistorySectionHeading(symbol: symbol, title: title, color: HisingenTheme.ink)
                Text(text).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    func footnote(_ symbol: String, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 4) {
            HisSymbol(symbol).hisType(.caption)
            .hisCaptionLeading()
            Text(text).hisType(.label).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .foregroundStyle(.secondary)
    }

    func sessionLabel(_ session: HistoricalChargingSession) -> String {
        var label = Format.dateTimeFormatter.string(from: session.startedAt)
        if !preferences.privacyRedactionEnabled, let name = session.locationName, !name.isEmpty { label += " · " + name }
        if session.energyDeliveredKwh > 0 { label += " · " + Format.energyKwh(session.energyDeliveredKwh) }
        if session.endedAt == nil { label += " · " + L10n.text("Active") }
        return label
    }

    func curveStat(_ title: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            // 27 call sites share this readout, and it was the one numeric display in the app
            // without a content transition: a value that changes in place snapped while every
            // sibling rolled. The tabular figures were already here.
            Text(value).hisType(.body, weight: .bold, design: .rounded).lineLimit(1)
            .minimumScaleFactor(0.8)
            .monospacedDigit()
            .hisTelemetryValue(value, reduceMotion: reduceMotion)
            Text(title).hisType(.caption).foregroundStyle(.secondary).lineLimit(1)
            .minimumScaleFactor(0.8)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(title): \(value)")
    }

    // MARK: - Charging summary

    /// The total, plus how many sessions had neither a saved cost nor a saved tariff.
    ///
    /// That count is the difference between what the tooltip claimed and what the arithmetic
    /// did: it said saved tariffs were used instead of recalculating with today's settings, while
    /// silently falling back to the current price for every session without one.
    func aggregateChargingCost() -> (amount: Double, currency: String, fallbackSessions: Int)? {
        guard let split = chargingCostSplit() else { return nil }
        return (split.totalAmount, split.currency, split.fallbackSessions)
    }

    var hasChargingCostWithUnknownCurrency: Bool {
        chargingSessions.contains { session in
            session.manualCost == nil && session.wallbox?.cost != nil && chargingCurrency(session.wallbox?.currency) == nil
        }
    }

    /// The same calculation, kept as buckets so the trends card can show home and public
    /// charging as separate lines that add up to the total.
    func chargingCostSplit() -> ChargingCostSplit? {
        ChargingCostSplit.resolve(
            sessions: chargingSessions,
            policy: preferences.electricityRatePolicy,
            fallbackPricePerKwh: preferences.electricityPricePerKwh,
            defaultCurrency: preferences.currencySymbol
        )
    }

    /// The per-kWh price behind lifetime cost-per-distance. A fixed rate is used as typed; in
    /// automatic mode the rate is what the stored sessions actually cost on average, so the
    /// figure follows the market-priced totals instead of a stale typed-in number.
    func effectiveLifetimePricePerKwh() -> Double {
        let fixed = preferences.electricityPricePerKwh
        guard preferences.electricityRatePolicy.isAutomatic, let cost = aggregateChargingCost(),
              cost.currency == chargingCurrency(preferences.currencySymbol) else { return fixed }
        let energy = chargingSessions.reduce(0.0) { $0 + $1.energyDeliveredKwh }
        return energy > 0 ? cost.amount / energy : fixed
    }

    func dataConfidenceNote(for timestamps: [Date]) -> some View {
        let coverage = HistoryInsights.dataCoverage(timestamps: timestamps)
        return Group {
            if coverage.confidence == .low || coverage.confidence == .insufficient {
                Text(L10n.format("Limited data (%@ points): treat this trend as indicative, not conclusive.", "\(coverage.sampleCount)"))
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.semanticWarning)
            }
        }
    }

    func gapSegmentIndex<T: Identifiable>(of points: [T], maxGap: TimeInterval = HistoryInsights.defaultChartGapThreshold,
                                                  timestamp: (T) -> Date) -> [T.ID: Int] {
        let runs = HistoryInsights.segments(of: points, maxGap: maxGap, timestamp: timestamp)
        var result: [T.ID: Int] = [:]
        for (index, run) in runs.enumerated() {
            for point in run { result[point.id] = index }
        }
        return result
    }

    // MARK: - Search field

    func searchField(_ prompt: String, text: Binding<String>, count: Int, total: Int) -> some View {
        HStack(spacing: 4) {
            Image(systemName: "magnifyingglass").hisType(.label).foregroundStyle(.tertiary)
            TextField(prompt, text: text)
                .textFieldStyle(.plain).hisType(.label)
            if !text.wrappedValue.isEmpty {
                Text("\(count)/\(total)").hisType(.caption).foregroundStyle(.secondary)
                Button { text.wrappedValue = "" } label: { Image(systemName: "xmark.circle.fill").hisType(.label) }
                    .buttonStyle(.pressable).accessibilityLabel(L10n.text("Clear search"))
            }
        }
        .padding(5)
        .background(Color.primary.opacity(HisingenTheme.tintedWashOpacity(0.03, increasedContrast: contrast == .increased)), in: RoundedRectangle(cornerRadius: 0))
    }

    struct LabeledField: View {
        let title: String
        @Binding var text: String
        var reason: String? = nil
        var body: some View {
            VStack(alignment: .leading, spacing: 3) {
                Text(title).hisType(.caption).foregroundStyle(.secondary)
                TextField("", text: $text)
                    .hisField()
                    .hisType(.body)
                if let reason {
                    Text(reason)
                        .hisType(.label, weight: .semibold)
                        .foregroundStyle(HisingenTheme.semanticCritical)
                }
            }
        }
    }
}
