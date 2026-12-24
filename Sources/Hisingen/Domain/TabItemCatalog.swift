import Foundation
@testable import HisingenSupport

/// One addressable piece of the interface: a card, a section, a banner, or a tab header.
///
/// Every card a tab can draw is named here. The alternative — each tab view deciding for
/// itself what it renders — is what let five tabs accumulate dozens of cards with no single
/// place a reader could turn any of them off, and no place a new card could be added without
/// editing a second list (a jump menu) to keep up.
enum TabItemID: String, CaseIterable, Codable, Hashable, Sendable {
    static let historyPageSizes = [3, 5, 8, 10, 12, 15, 20, 25]

    var defaultHistoryPageSize: Int? {
        switch self {
        case .historyActivity, .historyTrips: return 5
        case .historyChargingSessions, .historyRecentFills: return 8
        case .historyAirCleaning, .historyWarnings: return 10
        case .historyAutomations: return 12
        default: return nil
        }
    }

    // Vehicle
    case vehicleHero = "vehicle-hero"
    case vehicleReceipts = "vehicle-receipts"
    case vehicleAttention = "vehicle-attention"
    case vehicleExceptions = "vehicle-exceptions"
    case vehicleWeather = "vehicle-weather"
    case vehicleCharging = "vehicle-charging"
    case vehicleHomeCharger = "vehicle-home-charger"
    case vehicleHouseEnergy = "vehicle-house-energy"
    case vehicleChargingPlanner = "vehicle-charging-planner"
    case vehicleFuelEngine = "vehicle-fuel-engine"
    case vehicleReadiness = "vehicle-readiness"
    case vehicleOpenings = "vehicle-openings"
    case vehicleTyres = "vehicle-tyres"
    case vehicleLocation = "vehicle-location"
    case vehicleMore = "vehicle-more"
    case vehicleIdentityDetail = "vehicle-identity-detail"
    case vehicleLighting = "vehicle-lighting"
    case vehicleClimate = "vehicle-climate"
    case vehicleSoftware = "vehicle-software"
    case vehicleDiagnostics = "vehicle-diagnostics"

    // Info
    case infoOverview = "info-overview"
    case infoFreshness = "info-freshness"
    case infoDoors = "info-doors"
    case infoTyres = "info-tyres"
    case infoFluids = "info-fluids"
    case infoSoftware = "info-software"
    case infoLocation = "info-location"
    case infoWeather = "info-weather"
    case infoTrip = "info-trip"
    case infoPowertrain = "info-powertrain"
    case infoBatteryHealth = "info-battery-health"
    case infoBatteryDiagnostics = "info-battery-diagnostics"
    case infoAirQuality = "info-air-quality"
    case infoConnectivity = "info-connectivity"
    case infoService = "info-service"
    case infoWarranty = "info-warranty"
    case infoExterior = "info-exterior"
    case infoInterior = "info-interior"
    case infoChargeLocations = "info-charge-locations"
    case infoFactoryBuild = "info-factory-build"
    case infoCapabilities = "info-capabilities"
    case infoActivity = "info-activity"

    // History
    case historyOverview = "history-overview"
    case historyTimeline = "history-timeline"
    case historyActivity = "history-activity"
    case historyWarnings = "history-warnings"
    case historyMonth = "history-month"
    case historyAirCleaning = "history-air-cleaning"
    case historyEmissions = "history-emissions"
    case historyDrivingPatterns = "history-driving-patterns"
    case historyDistance = "history-distance"
    case historyMonthlyMileage = "history-monthly-mileage"
    case historyReports = "history-reports"
    case historyTrips = "history-trips"
    case historyChargingSessions = "history-charging-sessions"
    case historyChargingCurve = "history-charging-curve"
    case historyMonthlyCharging = "history-monthly-charging"
    case historyChargeLocations = "history-charge-locations"
    case historyChargingHistory = "history-charging-history"
    case historyFuelEconomy = "history-fuel-economy"
    case historyRecentFills = "history-recent-fills"
    case historyEfficiency = "history-efficiency"
    case historyConsumption = "history-consumption"
    case historyOdometer = "history-odometer"
    case historyBatteryHealth = "history-battery-health"
    case historyTyrePressure = "history-tyre-pressure"
    case historyAirQuality = "history-air-quality"
    case historyCabinClimate = "history-cabin-climate"
    case historyAutomations = "history-automations"
    case historyLimits = "history-limits"
    case historyRoutes = "history-routes"
    case historyYearReview = "history-year-review"

    // Controls
    case controlsBanners = "controls-banners"
    case controlsReceipts = "controls-receipts"
    case controlsClimate = "controls-climate"
    case controlsEngine = "controls-engine"
    case controlsCharging = "controls-charging"
    case controlsChargingPlanner = "controls-charging-planner"
    case controlsAccess = "controls-access"
    case controlsWindowsLocate = "controls-windows-locate"
    case controlsOTA = "controls-ota"
    case controlsRoutines = "controls-routines"

    // Shared headers, offered to any tab
    case vehicleSwitcher = "vehicle-switcher"
    case infoNavBar = "info-nav-bar"
    case historyPeriodPicker = "history-period-picker"
}

/// How a tab item behaves in the layout.
enum TabItemKind: String, Codable, Hashable, Sendable {
    /// A card. Ordered, movable, hideable.
    case card
    /// A strip pinned above the cards (a nav bar, a period picker, a banner stack). Hideable
    /// but never reordered away from the top: a period picker that could be dropped between
    /// two charts would silently change what those charts describe.
    case header
}

/// One catalogued item. `title` is the reader-facing name used in Settings and in the tab's
/// jump menu, so both name the same thing.
struct TabItem: Identifiable, Hashable, Sendable {
    let id: TabItemID
    let title: String
    let symbol: String
    /// The tab this item was designed for. Curation uses it to group the catalog, and a new
    /// tab preselects it; a reader may place an item on any tab regardless.
    let sourceTab: BuiltInTab
    let kind: TabItemKind
    let detailKey: String
    /// The feature that controls requests for the card's primary data.
    let feature: AppFeature?

    var detail: String { L10n.text(detailKey) }
    var isCard: Bool { kind == .card }
}

/// The complete inventory of things a tab can render.
///
/// `defaultItems(for:)` is the shipped layout of each built-in tab, in the order it was
/// designed in. It is the fallback for every reader who never opens the new settings pane,
/// so a tab must render identically to the pre-composition build when nothing is customised.
enum TabItemCatalog {
    /// Ids an older layout can still contain. The catalogue no longer carries their metadata,
    /// `normalized()` drops them, and the editor never offers them: these detail cards and their
    /// wrapper duplicated the sections Info now owns.
    static let retiredVehicleDetailItems: Set<TabItemID> = [
        .vehicleMore, .vehicleIdentityDetail, .vehicleLighting,
        .vehicleClimate, .vehicleSoftware, .vehicleDiagnostics
    ]

    static let all: [TabItem] = [
        // MARK: Vehicle
        TabItem(id: .vehicleHero, title: L10n.text("Vehicle hero"), symbol: "car.side",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Render, model badge, plate, and the at-a-glance state line.", feature: .vehicleImage),
        TabItem(id: .vehicleReceipts, title: L10n.text("Command receipts"), symbol: "checkmark.circle",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Outcome of remote commands still awaiting confirmation.", feature: nil),
        TabItem(id: .vehicleAttention, title: L10n.text("Reading Problems"), symbol: "exclamationmark.triangle.fill",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Refresh errors and provider data warnings.", feature: nil),
        TabItem(id: .vehicleExceptions, title: L10n.text("Needs Attention"), symbol: "exclamationmark.circle.fill",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Alarm, open panel, tyre, fluid and software exceptions.", feature: nil),
        TabItem(id: .vehicleWeather, title: L10n.text("Ambient Conditions"), symbol: "cloud.sun",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Weather at the vehicle's reported position.", feature: .vehicleWeather),
        TabItem(id: .vehicleCharging, title: L10n.text("heading.charging"), symbol: "bolt",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Charge level, power, connector state and completion time.", feature: .chargingDetails),
        TabItem(id: .vehicleHomeCharger, title: L10n.text("Home charger"), symbol: "his.wallbox",
                sourceTab: .vehicle, kind: .card,
                detailKey: "What the home charger reports: wall power, session energy and its plan. Needs a saved charger login.",
                feature: nil),
        TabItem(id: .vehicleHouseEnergy, title: L10n.text("House Energy"), symbol: "house",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Live house power, energy use and prices. Needs Tibber or a house meter.",
                feature: nil),
        TabItem(id: .vehicleFuelEngine, title: L10n.text("Fuel & Engine"), symbol: "fuelpump",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Fuel level, range and combustion engine state.", feature: nil),
        TabItem(id: .vehicleReadiness, title: L10n.text("Vehicle readiness"), symbol: "checklist",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Whether the car is ready to drive, and what is not.", feature: nil),
        TabItem(id: .vehicleOpenings, title: L10n.text("Doors & Openings"), symbol: "car.side.lock",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Door, window, frunk and tailgate state.", feature: .exteriorStatus),
        TabItem(id: .vehicleTyres, title: L10n.text("Tyre Status"), symbol: "circle.grid.2x2",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Per-wheel pressure schematic and iTPMS state.", feature: .tyreAndWarnings),
        TabItem(id: .vehicleLocation, title: L10n.text("Vehicle Location"), symbol: "location",
                sourceTab: .vehicle, kind: .card,
                detailKey: "Parking position, address and Apple Maps link.", feature: .vehicleLocation),

        // MARK: Info
        TabItem(id: .infoOverview, title: L10n.text("Overview"), symbol: "photo.artframe",
                sourceTab: .info, kind: .card,
                detailKey: "Studio render with exterior angle and interior switcher.", feature: .vehicleImage),
        TabItem(id: .infoFreshness, title: L10n.text("Reading Freshness"), symbol: "clock",
                sourceTab: .info, kind: .card,
                detailKey: "What the vehicle reported, and what it left out.", feature: nil),
        TabItem(id: .infoDoors, title: L10n.text("Doors & Openings"), symbol: "car.side.lock",
                sourceTab: .info, kind: .card,
                detailKey: "Every opening with per-panel lock state.", feature: .exteriorStatus),
        TabItem(id: .infoTyres, title: L10n.text("Tyres"), symbol: "circle.grid.2x2",
                sourceTab: .info, kind: .card,
                detailKey: "Pressure schematic with recommended ranges.", feature: .tyreAndWarnings),
        TabItem(id: .infoFluids, title: L10n.text("Fluids & Lighting"), symbol: "drop",
                sourceTab: .info, kind: .card,
                detailKey: "Fluid levels and lamp warning flags.", feature: .vehicleHealth),
        TabItem(id: .infoSoftware, title: L10n.text("Software & Updates"), symbol: "arrow.down.circle",
                sourceTab: .info, kind: .card,
                detailKey: "Full software state including release notes.", feature: .softwareUpdates),
        TabItem(id: .infoLocation, title: L10n.text("Parking Location"), symbol: "mappin.and.ellipse",
                sourceTab: .info, kind: .card,
                detailKey: "Address, coordinates, altitude and a map.", feature: .vehicleLocation),
        TabItem(id: .infoWeather, title: L10n.text("Ambient Conditions"), symbol: "cloud.sun",
                sourceTab: .info, kind: .card,
                detailKey: "Weather at the vehicle's reported position.", feature: .vehicleWeather),
        TabItem(id: .infoTrip, title: L10n.text("Trip Computer"), symbol: "his.range",
                sourceTab: .info, kind: .card,
                detailKey: "Manual and automatic trip meters.", feature: .tripMeters),
        TabItem(id: .infoPowertrain, title: L10n.text("Powertrain & Specs"), symbol: "his.powertrain",
                sourceTab: .info, kind: .card,
                detailKey: "Architecture, performance and capacity figures.", feature: .vehicleIdentity),
        TabItem(id: .infoBatteryHealth, title: L10n.text("Battery Health"), symbol: "batteryblock",
                sourceTab: .info, kind: .card,
                detailKey: "State of health, degradation and usable capacity.", feature: .batteryDiagnostics),
        TabItem(id: .infoBatteryDiagnostics, title: L10n.text("Battery Diagnostics"), symbol: "his.diagnostics",
                sourceTab: .info, kind: .card,
                detailKey: "Raw battery state, module health and energy use.", feature: .batteryDiagnostics),
        TabItem(id: .infoAirQuality, title: L10n.text("Air Quality"), symbol: "wind",
                sourceTab: .info, kind: .card,
                detailKey: "Cabin AQI, particulate matter and clean-zone state.", feature: .airQuality),
        TabItem(id: .infoConnectivity, title: L10n.text("Connectivity & Wake"), symbol: "antenna.radiowaves.left.and.right",
                sourceTab: .info, kind: .card,
                detailKey: "Modem state, signal strength and wake reason.", feature: .connectivityDiagnostics),
        TabItem(id: .infoService, title: L10n.text("Service Schedule"), symbol: "wrench.and.screwdriver",
                sourceTab: .info, kind: .card,
                detailKey: "Distance and time to the next service.", feature: .vehicleHealth),
        TabItem(id: .infoWarranty, title: L10n.text("Warranty & Protection"), symbol: "shield.checkered",
                sourceTab: .info, kind: .card,
                detailKey: "Factory warranty and corrosion coverage.", feature: nil),
        TabItem(id: .infoExterior, title: L10n.text("Exterior & Styling"), symbol: "paintpalette",
                sourceTab: .info, kind: .card,
                detailKey: "Paint, wheels and exterior equipment.", feature: .vehicleIdentity),
        TabItem(id: .infoInterior, title: L10n.text("Interior & Cabin"), symbol: "carseat.left",
                sourceTab: .info, kind: .card,
                detailKey: "Upholstery, steering orientation and cabin equipment.", feature: .vehicleIdentity),
        TabItem(id: .infoChargeLocations, title: L10n.text("Saved Charge Locations"), symbol: "his.chargeLocation",
                sourceTab: .info, kind: .card,
                detailKey: "Saved charging locations and their aliases.", feature: .chargeLocations),
        TabItem(id: .infoFactoryBuild, title: L10n.text("Factory Build & Identity"), symbol: "his.factory",
                sourceTab: .info, kind: .card,
                detailKey: "Build week, factory specification and market data.", feature: .vehicleIdentity),
        TabItem(id: .infoCapabilities, title: L10n.text("Vehicle Capabilities"), symbol: "checklist",
                sourceTab: .info, kind: .card,
                detailKey: "Which provider capabilities this exact car reports.", feature: nil),
        TabItem(id: .infoActivity, title: L10n.text("Vehicle Activity History"), symbol: "his.activity",
                sourceTab: .info, kind: .card,
                detailKey: "Local log of telemetry changes and commands.", feature: nil),

        // MARK: History
        TabItem(id: .historyOverview, title: L10n.text("Overview"), symbol: "chart.pie",
                sourceTab: .history, kind: .card,
                detailKey: "Period totals for distance, energy and cost.", feature: nil),
        TabItem(id: .historyTimeline, title: L10n.text("Timeline"), symbol: "list.bullet.rectangle",
                sourceTab: .history, kind: .card,
                detailKey: "Drives, charges and events, day by day.", feature: nil),
        TabItem(id: .historyLimits, title: L10n.text("Budget and Lease"), symbol: "target",
                sourceTab: .history, kind: .card,
                detailKey: "Charging budget, lease distance, petrol and charging plans.", feature: nil),
        TabItem(id: .historyRoutes, title: L10n.text("Places and Routes"), symbol: "map",
                sourceTab: .history, kind: .card,
                detailKey: "Drives you repeat and where the car stopped.", feature: nil),
        TabItem(id: .historyYearReview, title: L10n.text("Year in Review"), symbol: "calendar",
                sourceTab: .history, kind: .card,
                detailKey: "A square for each day of the year, and its records.", feature: nil),
        TabItem(id: .historyActivity, title: L10n.text("Observed Changes"), symbol: "his.activity",
                sourceTab: .history, kind: .card,
                detailKey: "Observed changes recorded in this period.", feature: nil),
        TabItem(id: .historyWarnings, title: L10n.text("Warning Timeline"), symbol: "exclamationmark.triangle",
                sourceTab: .history, kind: .card,
                detailKey: "Vehicle warnings recorded in this period.", feature: nil),
        TabItem(id: .historyMonth, title: L10n.text("Month Comparison"), symbol: "calendar",
                sourceTab: .history, kind: .card,
                detailKey: "This month against the previous one.", feature: nil),
        TabItem(id: .historyAirCleaning, title: L10n.text("Air Cleaning"), symbol: "aqi.medium",
                sourceTab: .history, kind: .card,
                detailKey: "Cabin cleaning cycles and their runtime.", feature: nil),
        TabItem(id: .historyEmissions, title: L10n.text("Emissions"), symbol: "leaf",
                sourceTab: .history, kind: .card,
                detailKey: "Avoided and actual tailpipe emissions.", feature: nil),
        TabItem(id: .historyDrivingPatterns, title: L10n.text("Driving Patterns"), symbol: "steeringwheel",
                sourceTab: .history, kind: .card,
                detailKey: "When and how the car is driven.", feature: nil),
        TabItem(id: .historyDistance, title: L10n.text("Distance"), symbol: "road.lanes",
                sourceTab: .history, kind: .card,
                detailKey: "Distance over time for the selected period.", feature: nil),
        TabItem(id: .historyMonthlyMileage, title: L10n.text("Monthly Mileage"), symbol: "calendar",
                sourceTab: .history, kind: .card,
                detailKey: "Distance per month across the whole record.", feature: nil),
        TabItem(id: .historyReports, title: L10n.text("Period Report"), symbol: "doc.text",
                sourceTab: .history, kind: .card,
                detailKey: "Distance, energy, cost, maintenance and depreciation for a week or month.", feature: nil),
        TabItem(id: .historyTrips, title: L10n.text("Trips"), symbol: "point.topleft.down.to.point.bottomright.curvepath",
                sourceTab: .history, kind: .card,
                detailKey: "Segment list with search, sort and hiding.", feature: nil),
        TabItem(id: .historyChargingSessions, title: L10n.text("Charging Sessions"), symbol: "his.sessions",
                sourceTab: .history, kind: .card,
                detailKey: "Session list with energy, cost and location.", feature: nil),
        TabItem(id: .historyChargingCurve, title: L10n.text("Charging Curve"), symbol: "chart.line.uptrend.xyaxis",
                sourceTab: .history, kind: .card,
                detailKey: "Power curve of the selected session.", feature: nil),
        TabItem(id: .historyMonthlyCharging, title: L10n.text("Charging by Month"), symbol: "his.calendarCharge",
                sourceTab: .history, kind: .card,
                detailKey: "Energy and cost per month.", feature: nil),
        TabItem(id: .historyChargeLocations, title: L10n.text("Charge Locations"), symbol: "his.chargeLocation",
                sourceTab: .history, kind: .card,
                detailKey: "Where charging happened, and how much.", feature: nil),
        TabItem(id: .historyChargingHistory, title: L10n.text("Charging Summary"), symbol: "bolt",
                sourceTab: .history, kind: .card,
                detailKey: "Charging totals, power, timing and cost for the selected period.", feature: nil),
        TabItem(id: .historyFuelEconomy, title: L10n.text("Fuel Economy"), symbol: "fuelpump",
                sourceTab: .history, kind: .card,
                detailKey: "Measured consumption between fill-ups.", feature: nil),
        TabItem(id: .historyRecentFills, title: L10n.text("Recent Fill-ups"), symbol: "his.fillUp",
                sourceTab: .history, kind: .card,
                detailKey: "Logged fill-ups with price and odometer.", feature: nil),
        TabItem(id: .historyEfficiency, title: L10n.text("Efficiency"), symbol: "gauge.with.needle",
                sourceTab: .history, kind: .card,
                detailKey: "Consumption per distance over time.", feature: nil),
        TabItem(id: .historyConsumption, title: L10n.text("Consumption"), symbol: "chart.bar",
                sourceTab: .history, kind: .card,
                detailKey: "Combustion consumption over time.", feature: nil),
        TabItem(id: .historyOdometer, title: L10n.text("Odometer"), symbol: "speedometer",
                sourceTab: .history, kind: .card,
                detailKey: "Mileage progression across the record.", feature: nil),
        TabItem(id: .historyBatteryHealth, title: L10n.text("Battery Health"), symbol: "batteryblock",
                sourceTab: .history, kind: .card,
                detailKey: "State of health over time.", feature: nil),
        TabItem(id: .historyTyrePressure, title: L10n.text("Tyre Pressure"), symbol: "his.tyrePressure",
                sourceTab: .history, kind: .card,
                detailKey: "Tyre pressure readings over time.", feature: nil),
        TabItem(id: .historyAirQuality, title: L10n.text("Air Quality"), symbol: "wind",
                sourceTab: .history, kind: .card,
                detailKey: "Cabin and outside particulate matter over time.", feature: nil),
        TabItem(id: .historyCabinClimate, title: L10n.text("Cabin Climate"), symbol: "thermometer.medium",
                sourceTab: .history, kind: .card,
                detailKey: "Cabin temperature and climate runtime.", feature: nil),
        TabItem(id: .historyAutomations, title: L10n.text("Automations"), symbol: "list.bullet.rectangle",
                sourceTab: .history, kind: .card,
                detailKey: "Audit trail of every remote command sent.", feature: nil),

        // MARK: Controls
        TabItem(id: .controlsBanners, title: L10n.text("Vehicle is offline"), symbol: "wifi.slash",
                sourceTab: .controls, kind: .header,
                detailKey: "Commands may not be delivered until it reconnects.", feature: nil),
        TabItem(id: .controlsClimate, title: L10n.text("Climate controls"), symbol: "fan",
                sourceTab: .controls, kind: .card,
                detailKey: "Cabin temperature, seat heating and air cleaning, where the car offers them.", feature: .remoteClimate),
        TabItem(id: .controlsEngine, title: L10n.text("Engine controls"), symbol: "engine.combustion",
                sourceTab: .controls, kind: .card,
                detailKey: "Remote start and stop for combustion vehicles.", feature: .remoteClimate),
        TabItem(id: .controlsCharging, title: L10n.text("Charging controls"), symbol: "bolt",
                sourceTab: .controls, kind: .card,
                detailKey: "Charge target, current limit and charging override.", feature: .remoteCharging),
        TabItem(id: .controlsChargingPlanner, title: L10n.text("Smart Charging Planner"), symbol: "calendar.badge.clock",
                sourceTab: .controls, kind: .card,
                detailKey: "The departure-aware charging plan for this vehicle.", feature: .smartChargingPlanner),
        TabItem(id: .controlsAccess, title: L10n.text("Lock controls"), symbol: "lock",
                sourceTab: .info, kind: .card,
                detailKey: "Lock, unlock and tailgate control.", feature: .remoteLocks),
        TabItem(id: .controlsWindowsLocate, title: L10n.text("Windows, honk & flash"), symbol: "car.window.left",
                sourceTab: .info, kind: .card,
                detailKey: "Window closing, honk and flash to locate.", feature: .remoteWindows),
        TabItem(id: .controlsOTA, title: L10n.text("Vehicle software controls"), symbol: "arrow.down.circle",
                sourceTab: .info, kind: .card,
                detailKey: "Install an available software update now.", feature: .remoteOTA),
        TabItem(id: .controlsRoutines, title: L10n.text("Routines"), symbol: "list.number",
                sourceTab: .controls, kind: .card,
                detailKey: "Save a sequence of commands to send in order, such as starting climate, setting a charge target and locking.",
                feature: nil),

        // MARK: Shared headers
        TabItem(id: .vehicleSwitcher, title: L10n.text("Vehicle switcher"), symbol: "car.2",
                sourceTab: .vehicle, kind: .header,
                detailKey: "Chips for moving between the vehicles on this account.", feature: .multipleVehicles),
        TabItem(id: .infoNavBar, title: L10n.text("Section jump bar"), symbol: "list.bullet.indent",
                sourceTab: .info, kind: .header,
                detailKey: "Freshness line, jump menu and the vehicle report menu.", feature: nil),
        TabItem(id: .historyPeriodPicker, title: L10n.text("Period picker"), symbol: "calendar",
                sourceTab: .history, kind: .header,
                detailKey: "7 / 30 / 90 day, year, all and custom range controls.", feature: nil)
    ]

    private static let byID: [TabItemID: TabItem] = Dictionary(
        uniqueKeysWithValues: all.map { ($0.id, $0) }
    )

    static func canonicalID(_ id: TabItemID) -> TabItemID {
        switch id {
        case .vehicleChargingPlanner: return .controlsChargingPlanner
        case .controlsReceipts: return .vehicleReceipts
        default: return id
        }
    }

    static func item(_ id: TabItemID) -> TabItem? { byID[canonicalID(id)] }

    /// Falls back to the raw value so an item that somehow escaped the table still renders
    /// with a readable name instead of crashing a tab.
    static func title(_ id: TabItemID) -> String { item(id)?.title ?? id.rawValue }

    static func symbol(_ id: TabItemID) -> String { item(id)?.symbol ?? "square.dashed" }

    static func items(in tab: BuiltInTab) -> [TabItem] {
        all.filter { $0.sourceTab == tab }
    }

    static var headers: [TabItem] { all.filter { $0.kind == .header } }

    static var cards: [TabItem] { all.filter(\.isCard) }

    /// Cards that draw from the snapshot, the reader's preferences and the command gate alone.
    /// A tab of the reader's own can render these wherever they are put; every other card owns
    /// state that only the tab it came from supplies.
    static let standaloneItems: Set<TabItemID> = [
        .vehicleSwitcher,
        .vehicleHero,
        .vehicleCharging,
        .vehicleHomeCharger,
        .vehicleHouseEnergy,
        .vehicleOpenings,
        .vehicleTyres,
        .vehicleReadiness,
        .vehicleLocation,
        .vehicleWeather,
        .vehicleReceipts,
        .vehicleAttention,
        .controlsChargingPlanner,
        .controlsClimate,
        .controlsAccess,
        .controlsWindowsLocate,
        .controlsOTA
    ]

    static var nowInlineItems: Set<TabItemID> {
        Set(defaultItems(for: .vehicle)).union([.vehicleTyres])
    }

    static func isStandalone(_ id: TabItemID) -> Bool { standaloneItems.contains(id) }

    /// Standalone cards that may be appended to a shipped tab. The vehicle switcher is a
    /// header, so it stays in the tab strip of a tab of the reader's own rather than being
    /// appended below another tab's cards.
    static let portableCards: Set<TabItemID> = standaloneItems.filter {
        item($0)?.isCard == true
    }

    /// Whether `tab` can ever draw `id`.
    ///
    /// Settings, the card picker, the composition and the tab views all ask this one question.
    /// A shipped tab draws its own layout and may also take a standalone card from another tab;
    /// a tab of the reader's own may name any card, and `TabCardStack` states which of them it
    /// draws and which stay on their home tab. Settings itself draws no cards.
    static func canRender(_ id: TabItemID, on tab: TabRef) -> Bool {
        guard let builtIn = tab.builtIn else { return true }
        guard builtIn != .settings else { return false }
        return Set(defaultItems(for: builtIn)).union(portableCards).contains(id)
    }

    /// The items `tab` draws. A shipped tab draws its own layout plus any portable cards
    /// placed on it; a tab of the reader's own draws only standalone cards, because the rest
    /// need the tab that gives them state. `TabCardStack` names those separately.
    static func roster(for tab: TabRef) -> Set<TabItemID> {
        guard let builtIn = tab.builtIn else { return standaloneItems }
        guard builtIn != .settings else { return [] }
        return Set(defaultItems(for: builtIn)).union(portableCards)
    }

    /// The shipped layout of each built-in tab, in the order it was designed in.
    ///
    /// This is also the roster of what that tab can draw: Settings lists it, the picker offers
    /// it, and the tab view iterates it. A card that is not here has no renderer on that tab.
    static func defaultItems(for tab: BuiltInTab) -> [TabItemID] {
        switch tab {
        case .vehicle:
            return [
                .vehicleSwitcher, .vehicleHero, .vehicleReadiness, .vehicleReceipts, .vehicleAttention,
                .vehicleExceptions, .vehicleWeather, .vehicleCharging, .vehicleHomeCharger, .controlsChargingPlanner,
                .vehicleFuelEngine, .vehicleOpenings, .vehicleLocation
            ]
        case .info:
            return [
                .infoNavBar, .infoOverview, .infoLocation, .infoDoors, .controlsAccess, .controlsWindowsLocate,
                .infoTyres, .infoFluids, .infoService, .infoWarranty, .infoBatteryHealth, .infoBatteryDiagnostics,
                .infoSoftware, .controlsOTA, .infoFactoryBuild, .infoPowertrain, .infoExterior, .infoInterior,
                .infoChargeLocations, .infoWeather, .infoAirQuality, .infoTrip, .infoConnectivity,
                .infoCapabilities, .infoActivity, .infoFreshness
            ]
        case .history:
            return [
                .historyPeriodPicker, .historyOverview, .historyTimeline,
                .historyChargingSessions, .historyChargingCurve,
                .historyActivity, .historyWarnings, .historyAutomations, .historyMonth, .historyLimits,
                .historyChargingHistory, .historyMonthlyCharging, .historyChargeLocations, .historyTrips, .historyDrivingPatterns,
                .historyDistance, .historyRoutes, .historyReports, .historyMonthlyMileage, .historyYearReview, .historyOdometer,
                .historyEfficiency, .historyConsumption, .historyFuelEconomy, .historyRecentFills, .historyEmissions,
                .historyAirCleaning, .historyAirQuality, .historyCabinClimate,
                .historyBatteryHealth, .historyTyrePressure
            ]
        case .controls:
            return [
                .controlsBanners, .controlsCharging, .vehicleHomeCharger, .vehicleReceipts, .controlsChargingPlanner,
                .controlsClimate, .controlsEngine, .controlsRoutines
            ]
        case .settings:
            // Settings is its own surface, managed by the settings sections rather than by
            // this catalog. It is listed so a hidden-tab set can name it.
            return []
        }
    }
}
