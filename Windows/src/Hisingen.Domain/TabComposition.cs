using System.Text.Json;

namespace Hisingen.Domain;

/// <summary>
/// A permission that controls whether the app may request a class of vehicle data or send a
/// command. Ported from <c>AppFeature.swift</c>: placement and feature opt-in are separate
/// settings, so hiding a card never changes what the app is allowed to request.
/// </summary>
public enum AppFeature
{
    VehicleIdentity,
    OwnerGreeting,
    VehicleImage,
    ChargingDetails,
    VehicleAvailability,
    VehicleHealth,
    ExteriorStatus,
    TyreAndWarnings,
    SoftwareUpdates,
    ChargingSchedule,
    ChargeLocations,
    ClimateStatus,
    TripMeters,
    ConnectivityDiagnostics,
    AirQuality,
    BatteryDiagnostics,
    VehicleWeather,
    VehicleLocation,
    MultipleVehicles,
    Notifications,
    UpdateChecks,
    RemoteClimate,
    RemotePreCleaning,
    RemoteCharging,
    RemoteSchedules,
    RemoteLocks,
    RemoteWindows,
    RemoteHonkFlash,
    RemoteOta,
    RealTimeUpdates,
    SmartChargingPlanner
}

/// <summary>Stable identifiers and defaults for the feature permissions.</summary>
public static class AppFeatures
{
    public static readonly IReadOnlyList<AppFeature> All = Enum.GetValues<AppFeature>();

    /// <summary>Remote commands stay an explicit choice; a bulk action may never sweep them in.</summary>
    public static readonly IReadOnlySet<AppFeature> Remote = new HashSet<AppFeature>
    {
        AppFeature.RemoteClimate,
        AppFeature.RemotePreCleaning,
        AppFeature.RemoteCharging,
        AppFeature.RemoteSchedules,
        AppFeature.RemoteLocks,
        AppFeature.RemoteWindows,
        AppFeature.RemoteHonkFlash,
        AppFeature.RemoteOta
    };

    /// <summary>The selection an installation gets before the reader changes anything.</summary>
    public static readonly IReadOnlySet<AppFeature> DefaultEnabled = new HashSet<AppFeature>
    {
        AppFeature.VehicleIdentity,
        AppFeature.OwnerGreeting,
        AppFeature.VehicleImage,
        AppFeature.ChargingDetails,
        AppFeature.VehicleAvailability,
        AppFeature.ExteriorStatus,
        AppFeature.TyreAndWarnings,
        AppFeature.SoftwareUpdates,
        AppFeature.ClimateStatus,
        AppFeature.TripMeters,
        AppFeature.VehicleLocation,
        AppFeature.VehicleWeather,
        AppFeature.BatteryDiagnostics,
        AppFeature.MultipleVehicles,
        AppFeature.Notifications,
        AppFeature.UpdateChecks,
        AppFeature.RealTimeUpdates
    };

    public static bool IsRemoteControl(AppFeature feature) => Remote.Contains(feature);

    public static string Id(AppFeature feature) => feature switch
    {
        AppFeature.VehicleIdentity => "vehicle-identity",
        AppFeature.OwnerGreeting => "owner-greeting",
        AppFeature.VehicleImage => "vehicle-image",
        AppFeature.ChargingDetails => "charging-details",
        AppFeature.VehicleAvailability => "vehicle-availability",
        AppFeature.VehicleHealth => "vehicle-health",
        AppFeature.ExteriorStatus => "exterior-status",
        AppFeature.TyreAndWarnings => "tyre-and-warnings",
        AppFeature.SoftwareUpdates => "software-updates",
        AppFeature.ChargingSchedule => "charging-schedule",
        AppFeature.ChargeLocations => "charge-locations",
        AppFeature.ClimateStatus => "climate-status",
        AppFeature.TripMeters => "trip-meters",
        AppFeature.ConnectivityDiagnostics => "connectivity-diagnostics",
        AppFeature.AirQuality => "air-quality",
        AppFeature.BatteryDiagnostics => "battery-diagnostics",
        AppFeature.VehicleWeather => "vehicle-weather",
        AppFeature.VehicleLocation => "vehicle-location",
        AppFeature.MultipleVehicles => "multiple-vehicles",
        AppFeature.Notifications => "notifications",
        AppFeature.UpdateChecks => "update-checks",
        AppFeature.RemoteClimate => "remote-climate",
        AppFeature.RemotePreCleaning => "remote-precleaning",
        AppFeature.RemoteCharging => "remote-charging",
        AppFeature.RemoteSchedules => "remote-schedules",
        AppFeature.RemoteLocks => "remote-locks",
        AppFeature.RemoteWindows => "remote-windows",
        AppFeature.RemoteHonkFlash => "remote-honk-flash",
        AppFeature.RemoteOta => "remote-ota",
        AppFeature.RealTimeUpdates => "real-time-updates",
        AppFeature.SmartChargingPlanner => "smart-charging-planner",
        _ => throw new ArgumentOutOfRangeException(nameof(feature))
    };

    public static AppFeature? Resolve(string? id) => id switch
    {
        "vehicle-identity" => AppFeature.VehicleIdentity,
        "owner-greeting" => AppFeature.OwnerGreeting,
        "vehicle-image" => AppFeature.VehicleImage,
        "charging-details" => AppFeature.ChargingDetails,
        "vehicle-availability" => AppFeature.VehicleAvailability,
        "vehicle-health" => AppFeature.VehicleHealth,
        "exterior-status" => AppFeature.ExteriorStatus,
        "tyre-and-warnings" => AppFeature.TyreAndWarnings,
        "software-updates" => AppFeature.SoftwareUpdates,
        "charging-schedule" => AppFeature.ChargingSchedule,
        "charge-locations" => AppFeature.ChargeLocations,
        "climate-status" => AppFeature.ClimateStatus,
        "trip-meters" => AppFeature.TripMeters,
        "connectivity-diagnostics" => AppFeature.ConnectivityDiagnostics,
        "air-quality" => AppFeature.AirQuality,
        "battery-diagnostics" => AppFeature.BatteryDiagnostics,
        "vehicle-weather" => AppFeature.VehicleWeather,
        "vehicle-location" => AppFeature.VehicleLocation,
        "multiple-vehicles" => AppFeature.MultipleVehicles,
        "notifications" => AppFeature.Notifications,
        "update-checks" => AppFeature.UpdateChecks,
        "remote-climate" => AppFeature.RemoteClimate,
        "remote-precleaning" => AppFeature.RemotePreCleaning,
        "remote-charging" => AppFeature.RemoteCharging,
        "remote-schedules" => AppFeature.RemoteSchedules,
        "remote-locks" => AppFeature.RemoteLocks,
        "remote-windows" => AppFeature.RemoteWindows,
        "remote-honk-flash" => AppFeature.RemoteHonkFlash,
        "remote-ota" => AppFeature.RemoteOta,
        "real-time-updates" => AppFeature.RealTimeUpdates,
        "smart-charging-planner" => AppFeature.SmartChargingPlanner,
        _ => null
    };
}

/// <summary>
/// The five shipped tabs. Declaration order is the default bar order (Now, Plan, Log, Car,
/// Settings). Raw identifiers never change, so a saved composition decodes in later builds.
/// </summary>
public enum BuiltInTab
{
    Vehicle,
    Controls,
    History,
    Info,
    Settings
}

public static class BuiltInTabs
{
    public static readonly IReadOnlyList<BuiltInTab> All = new[]
    {
        BuiltInTab.Vehicle, BuiltInTab.Controls, BuiltInTab.History,
        BuiltInTab.Info, BuiltInTab.Settings
    };

    /// <summary>Every tab except Settings, which is the surface that manages the bar.</summary>
    public static readonly IReadOnlyList<BuiltInTab> Orderable = All.Where(tab => tab != BuiltInTab.Settings).ToArray();

    /// <summary>Settings is never hideable: hiding it would leave no way back.</summary>
    public static readonly IReadOnlyList<BuiltInTab> Hideable = new[]
    {
        BuiltInTab.Vehicle, BuiltInTab.Controls, BuiltInTab.History, BuiltInTab.Info
    };

    public static bool IsHideable(BuiltInTab tab) => Hideable.Contains(tab);

    public static string Id(BuiltInTab tab) => tab switch
    {
        BuiltInTab.Vehicle => "vehicle",
        BuiltInTab.Controls => "controls",
        BuiltInTab.History => "history",
        BuiltInTab.Info => "info",
        BuiltInTab.Settings => "settings",
        _ => throw new ArgumentOutOfRangeException(nameof(tab))
    };

    public static string Title(BuiltInTab tab) => tab switch
    {
        BuiltInTab.Vehicle => "Now",
        BuiltInTab.Controls => "Plan",
        BuiltInTab.History => "Log",
        BuiltInTab.Info => "Car",
        BuiltInTab.Settings => "Settings",
        _ => throw new ArgumentOutOfRangeException(nameof(tab))
    };

    public static string Symbol(BuiltInTab tab) => tab switch
    {
        BuiltInTab.Vehicle => "bolt.car",
        BuiltInTab.Controls => "calendar.day.timeline.left",
        BuiltInTab.History => "chart.xyaxis.line",
        BuiltInTab.Info => "car.side",
        BuiltInTab.Settings => "gearshape",
        _ => throw new ArgumentOutOfRangeException(nameof(tab))
    };
}

/// <summary>
/// Every addressable piece of the interface: a card, a section, a banner, or a tab header.
/// The 80 values are the persistent identifiers from FEATURE-PARITY.md: 68 cards, four headers,
/// six retired vehicle detail cards and two aliases kept for old layouts.
/// </summary>
public enum TabItemId
{
    // Now — twelve cards.
    VehicleHero,
    VehicleReceipts,
    VehicleAttention,
    VehicleExceptions,
    VehicleWeather,
    VehicleCharging,
    VehicleHomeCharger,
    VehicleFuelEngine,
    VehicleReadiness,
    VehicleOpenings,
    VehicleTyres,
    VehicleLocation,

    // Car — twenty-two cards.
    InfoOverview,
    InfoFreshness,
    InfoDoors,
    InfoTyres,
    InfoFluids,
    InfoSoftware,
    InfoLocation,
    InfoWeather,
    InfoTrip,
    InfoPowertrain,
    InfoBatteryHealth,
    InfoBatteryDiagnostics,
    InfoAirQuality,
    InfoConnectivity,
    InfoService,
    InfoWarranty,
    InfoExterior,
    InfoInterior,
    InfoChargeLocations,
    InfoFactoryBuild,
    InfoCapabilities,
    InfoActivity,

    // Log — twenty-six cards.
    HistoryOverview,
    HistoryActivity,
    HistoryWarnings,
    HistoryMonth,
    HistoryAirCleaning,
    HistoryEmissions,
    HistoryDrivingPatterns,
    HistoryDistance,
    HistoryMonthlyMileage,
    HistoryReports,
    HistoryTrips,
    HistoryChargingSessions,
    HistoryChargingCurve,
    HistoryMonthlyCharging,
    HistoryChargeLocations,
    HistoryChargingHistory,
    HistoryFuelEconomy,
    HistoryRecentFills,
    HistoryEfficiency,
    HistoryConsumption,
    HistoryOdometer,
    HistoryBatteryHealth,
    HistoryTyrePressure,
    HistoryAirQuality,
    HistoryCabinClimate,
    HistoryAutomations,

    // Plan — eight cards.
    ControlsClimate,
    ControlsEngine,
    ControlsCharging,
    ControlsChargingPlanner,
    ControlsAccess,
    ControlsWindowsLocate,
    ControlsOta,
    ControlsRoutines,

    // Four headers, offered to any tab but never reordered below a card.
    ControlsBanners,
    VehicleSwitcher,
    InfoNavBar,
    HistoryPeriodPicker,

    // Aliases for identities that were renamed. Canonical() maps these onto the current card.
    VehicleChargingPlanner,
    ControlsReceipts,

    // Retired detail cards. Normalized() drops them from imported layouts and the editor never
    // offers them; Info owns their sections now.
    VehicleMore,
    VehicleIdentityDetail,
    VehicleLighting,
    VehicleClimate,
    VehicleSoftware,
    VehicleDiagnostics
}

public enum TabItemKind
{
    Card,
    Header
}

/// <summary>What the Settings pane and a tab's jump menu call an item.</summary>
public sealed record TabEntry(
    TabItemId Id,
    string Title,
    string Detail,
    BuiltInTab SourceTab,
    TabItemKind Kind,
    AppFeature? Feature)
{
    public bool IsCard => Kind == TabItemKind.Card;
}

/// <summary>
/// The catalogue, alias resolution, shipped layouts and portability rules. Ported from
/// <c>TabItemCatalog.swift</c>; the raw strings are the persisted layout identifiers.
/// </summary>
public static class TabCatalog
{
    private static readonly IReadOnlyDictionary<TabItemId, string> RawIds = new Dictionary<TabItemId, string>
    {
        [TabItemId.VehicleHero] = "vehicle-hero",
        [TabItemId.VehicleReceipts] = "vehicle-receipts",
        [TabItemId.VehicleAttention] = "vehicle-attention",
        [TabItemId.VehicleExceptions] = "vehicle-exceptions",
        [TabItemId.VehicleWeather] = "vehicle-weather",
        [TabItemId.VehicleCharging] = "vehicle-charging",
        [TabItemId.VehicleHomeCharger] = "vehicle-home-charger",
        [TabItemId.VehicleFuelEngine] = "vehicle-fuel-engine",
        [TabItemId.VehicleReadiness] = "vehicle-readiness",
        [TabItemId.VehicleOpenings] = "vehicle-openings",
        [TabItemId.VehicleTyres] = "vehicle-tyres",
        [TabItemId.VehicleLocation] = "vehicle-location",
        [TabItemId.InfoOverview] = "info-overview",
        [TabItemId.InfoFreshness] = "info-freshness",
        [TabItemId.InfoDoors] = "info-doors",
        [TabItemId.InfoTyres] = "info-tyres",
        [TabItemId.InfoFluids] = "info-fluids",
        [TabItemId.InfoSoftware] = "info-software",
        [TabItemId.InfoLocation] = "info-location",
        [TabItemId.InfoWeather] = "info-weather",
        [TabItemId.InfoTrip] = "info-trip",
        [TabItemId.InfoPowertrain] = "info-powertrain",
        [TabItemId.InfoBatteryHealth] = "info-battery-health",
        [TabItemId.InfoBatteryDiagnostics] = "info-battery-diagnostics",
        [TabItemId.InfoAirQuality] = "info-air-quality",
        [TabItemId.InfoConnectivity] = "info-connectivity",
        [TabItemId.InfoService] = "info-service",
        [TabItemId.InfoWarranty] = "info-warranty",
        [TabItemId.InfoExterior] = "info-exterior",
        [TabItemId.InfoInterior] = "info-interior",
        [TabItemId.InfoChargeLocations] = "info-charge-locations",
        [TabItemId.InfoFactoryBuild] = "info-factory-build",
        [TabItemId.InfoCapabilities] = "info-capabilities",
        [TabItemId.InfoActivity] = "info-activity",
        [TabItemId.HistoryOverview] = "history-overview",
        [TabItemId.HistoryActivity] = "history-activity",
        [TabItemId.HistoryWarnings] = "history-warnings",
        [TabItemId.HistoryMonth] = "history-month",
        [TabItemId.HistoryAirCleaning] = "history-air-cleaning",
        [TabItemId.HistoryEmissions] = "history-emissions",
        [TabItemId.HistoryDrivingPatterns] = "history-driving-patterns",
        [TabItemId.HistoryDistance] = "history-distance",
        [TabItemId.HistoryMonthlyMileage] = "history-monthly-mileage",
        [TabItemId.HistoryReports] = "history-reports",
        [TabItemId.HistoryTrips] = "history-trips",
        [TabItemId.HistoryChargingSessions] = "history-charging-sessions",
        [TabItemId.HistoryChargingCurve] = "history-charging-curve",
        [TabItemId.HistoryMonthlyCharging] = "history-monthly-charging",
        [TabItemId.HistoryChargeLocations] = "history-charge-locations",
        [TabItemId.HistoryChargingHistory] = "history-charging-history",
        [TabItemId.HistoryFuelEconomy] = "history-fuel-economy",
        [TabItemId.HistoryRecentFills] = "history-recent-fills",
        [TabItemId.HistoryEfficiency] = "history-efficiency",
        [TabItemId.HistoryConsumption] = "history-consumption",
        [TabItemId.HistoryOdometer] = "history-odometer",
        [TabItemId.HistoryBatteryHealth] = "history-battery-health",
        [TabItemId.HistoryTyrePressure] = "history-tyre-pressure",
        [TabItemId.HistoryAirQuality] = "history-air-quality",
        [TabItemId.HistoryCabinClimate] = "history-cabin-climate",
        [TabItemId.HistoryAutomations] = "history-automations",
        [TabItemId.ControlsClimate] = "controls-climate",
        [TabItemId.ControlsEngine] = "controls-engine",
        [TabItemId.ControlsCharging] = "controls-charging",
        [TabItemId.ControlsChargingPlanner] = "controls-charging-planner",
        [TabItemId.ControlsAccess] = "controls-access",
        [TabItemId.ControlsWindowsLocate] = "controls-windows-locate",
        [TabItemId.ControlsOta] = "controls-ota",
        [TabItemId.ControlsRoutines] = "controls-routines",
        [TabItemId.ControlsBanners] = "controls-banners",
        [TabItemId.VehicleSwitcher] = "vehicle-switcher",
        [TabItemId.InfoNavBar] = "info-nav-bar",
        [TabItemId.HistoryPeriodPicker] = "history-period-picker",
        [TabItemId.VehicleChargingPlanner] = "vehicle-charging-planner",
        [TabItemId.ControlsReceipts] = "controls-receipts",
        [TabItemId.VehicleMore] = "vehicle-more",
        [TabItemId.VehicleIdentityDetail] = "vehicle-identity-detail",
        [TabItemId.VehicleLighting] = "vehicle-lighting",
        [TabItemId.VehicleClimate] = "vehicle-climate",
        [TabItemId.VehicleSoftware] = "vehicle-software",
        [TabItemId.VehicleDiagnostics] = "vehicle-diagnostics"
    };

    // A stored alias names the card readers see today; its original spelling stays in RawIds
    // for StableId so saved layouts and round trips keep the identifier they were written with.
    private static readonly IReadOnlyDictionary<string, TabItemId> ByRawId =
        RawIds.ToDictionary(pair => pair.Value, pair => Canonical(pair.Key), StringComparer.Ordinal);

    public static readonly IReadOnlyList<TabItemId> AllIds = Enum.GetValues<TabItemId>();

    public static readonly IReadOnlySet<TabItemId> Aliases = new HashSet<TabItemId>
    {
        TabItemId.VehicleChargingPlanner,
        TabItemId.ControlsReceipts
    };

    /// <summary>
    /// Identifiers an older layout can still contain. The editor never offers them and
    /// normalization drops them, because Info now owns these detail sections.
    /// </summary>
    public static readonly IReadOnlySet<TabItemId> Retired = new HashSet<TabItemId>
    {
        TabItemId.VehicleMore,
        TabItemId.VehicleIdentityDetail,
        TabItemId.VehicleLighting,
        TabItemId.VehicleClimate,
        TabItemId.VehicleSoftware,
        TabItemId.VehicleDiagnostics
    };

    public static readonly int[] HistoryPageSizes = [3, 5, 8, 10, 12, 15, 20, 25];

    private static readonly TabEntry[] Catalog =
    [
        new(TabItemId.VehicleHero, "Vehicle hero", "Render, model badge, plate, and the at-a-glance state line.", BuiltInTab.Vehicle, TabItemKind.Card, AppFeature.VehicleImage),
        new(TabItemId.VehicleReceipts, "Command receipts", "Outcome of remote commands still awaiting confirmation.", BuiltInTab.Vehicle, TabItemKind.Card, null),
        new(TabItemId.VehicleAttention, "Attention", "Refresh errors and provider data warnings.", BuiltInTab.Vehicle, TabItemKind.Card, null),
        new(TabItemId.VehicleExceptions, "Needs Attention", "Alarm, open panel, tyre, fluid and software exceptions.", BuiltInTab.Vehicle, TabItemKind.Card, null),
        new(TabItemId.VehicleWeather, "Ambient Conditions", "Weather at the vehicle's reported position.", BuiltInTab.Vehicle, TabItemKind.Card, AppFeature.VehicleWeather),
        new(TabItemId.VehicleCharging, "Charging", "Charge level, power, connector state and completion time.", BuiltInTab.Vehicle, TabItemKind.Card, AppFeature.ChargingDetails),
        new(TabItemId.VehicleHomeCharger, "Home charger", "What the home charger reports: wall power, session energy and its plan. Needs a saved charger login.", BuiltInTab.Vehicle, TabItemKind.Card, null),
        new(TabItemId.VehicleFuelEngine, "Fuel & Engine", "Fuel level, range and combustion engine state.", BuiltInTab.Vehicle, TabItemKind.Card, null),
        new(TabItemId.VehicleReadiness, "Vehicle readiness", "Whether the car is ready to drive, and what is not.", BuiltInTab.Vehicle, TabItemKind.Card, null),
        new(TabItemId.VehicleOpenings, "Doors & Openings", "Door, window, frunk and tailgate state.", BuiltInTab.Vehicle, TabItemKind.Card, AppFeature.ExteriorStatus),
        new(TabItemId.VehicleTyres, "Tyre Status", "Per-wheel pressure schematic and iTPMS state.", BuiltInTab.Vehicle, TabItemKind.Card, AppFeature.TyreAndWarnings),
        new(TabItemId.VehicleLocation, "Vehicle Location", "Parking position, address and Apple Maps link.", BuiltInTab.Vehicle, TabItemKind.Card, AppFeature.VehicleLocation),

        new(TabItemId.InfoOverview, "Overview", "Studio render with exterior angle and interior switcher.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleImage),
        new(TabItemId.InfoFreshness, "Reading Freshness", "What the vehicle reported, and what it left out.", BuiltInTab.Info, TabItemKind.Card, null),
        new(TabItemId.InfoDoors, "Doors & Openings", "Every opening with per-panel lock state.", BuiltInTab.Info, TabItemKind.Card, AppFeature.ExteriorStatus),
        new(TabItemId.InfoTyres, "Tyres", "Pressure schematic with recommended ranges.", BuiltInTab.Info, TabItemKind.Card, AppFeature.TyreAndWarnings),
        new(TabItemId.InfoFluids, "Fluids & Lighting", "Fluid levels and lamp warning flags.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleHealth),
        new(TabItemId.InfoSoftware, "Software & Updates", "Full software state including release notes.", BuiltInTab.Info, TabItemKind.Card, AppFeature.SoftwareUpdates),
        new(TabItemId.InfoLocation, "Parking Location", "Address, coordinates, altitude and a map.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleLocation),
        new(TabItemId.InfoWeather, "Ambient Conditions", "Weather at the vehicle's reported position.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleWeather),
        new(TabItemId.InfoTrip, "Trip Computer", "Manual and automatic trip meters.", BuiltInTab.Info, TabItemKind.Card, AppFeature.TripMeters),
        new(TabItemId.InfoPowertrain, "Powertrain & Specs", "Architecture, performance and capacity figures.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleIdentity),
        new(TabItemId.InfoBatteryHealth, "Battery Health", "State of health, degradation and usable capacity.", BuiltInTab.Info, TabItemKind.Card, AppFeature.BatteryDiagnostics),
        new(TabItemId.InfoBatteryDiagnostics, "Battery Diagnostics", "Raw battery state, module health and energy use.", BuiltInTab.Info, TabItemKind.Card, AppFeature.BatteryDiagnostics),
        new(TabItemId.InfoAirQuality, "Air Quality", "Cabin AQI, particulate matter and clean-zone state.", BuiltInTab.Info, TabItemKind.Card, AppFeature.AirQuality),
        new(TabItemId.InfoConnectivity, "Connectivity & Wake", "Modem state, signal strength and wake reason.", BuiltInTab.Info, TabItemKind.Card, AppFeature.ConnectivityDiagnostics),
        new(TabItemId.InfoService, "Service Schedule", "Distance and time to the next service.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleHealth),
        new(TabItemId.InfoWarranty, "Warranty & Protection", "Factory warranty and corrosion coverage.", BuiltInTab.Info, TabItemKind.Card, null),
        new(TabItemId.InfoExterior, "Exterior & Styling", "Paint, wheels and exterior equipment.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleIdentity),
        new(TabItemId.InfoInterior, "Interior & Cabin", "Upholstery, steering orientation and cabin equipment.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleIdentity),
        new(TabItemId.InfoChargeLocations, "Saved Charge Locations", "Saved charging locations and their aliases.", BuiltInTab.Info, TabItemKind.Card, AppFeature.ChargeLocations),
        new(TabItemId.InfoFactoryBuild, "Factory Build & Identity", "Build week, factory specification and market data.", BuiltInTab.Info, TabItemKind.Card, AppFeature.VehicleIdentity),
        new(TabItemId.InfoCapabilities, "Vehicle Capabilities", "Which provider capabilities this exact car reports.", BuiltInTab.Info, TabItemKind.Card, null),
        new(TabItemId.InfoActivity, "Vehicle Activity History", "Local log of telemetry changes and commands.", BuiltInTab.Info, TabItemKind.Card, null),

        new(TabItemId.HistoryOverview, "Overview", "Period totals for distance, energy and cost.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryActivity, "Observed Changes", "Observed changes recorded in this period.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryWarnings, "Warning Timeline", "Vehicle warnings recorded in this period.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryMonth, "Month Comparison", "This month against the previous one.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryAirCleaning, "Air Cleaning", "Cabin cleaning cycles and their runtime.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryEmissions, "Emissions", "Avoided and actual tailpipe emissions.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryDrivingPatterns, "Driving Patterns", "When and how the car is driven.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryDistance, "Distance", "Distance over time for the selected period.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryMonthlyMileage, "Monthly Mileage", "Distance per month across the whole record.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryReports, "Period Report", "Distance, energy, cost, maintenance and depreciation for a week or month.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryTrips, "Trips", "Segment list with search, sort and hiding.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryChargingSessions, "Charging Sessions", "Session list with energy, cost and location.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryChargingCurve, "Charging Curve", "Power curve of the selected session.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryMonthlyCharging, "Charging by Month", "Energy and cost per month.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryChargeLocations, "Charge Locations", "Where charging happened, and how much.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryChargingHistory, "Charging Summary", "Charging totals, power, timing and cost for the selected period.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryFuelEconomy, "Fuel Economy", "Measured consumption between fill-ups.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryRecentFills, "Recent Fill-ups", "Logged fill-ups with price and odometer.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryEfficiency, "Efficiency", "Consumption per distance over time.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryConsumption, "Consumption", "Combustion consumption over time.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryOdometer, "Odometer", "Mileage progression across the record.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryBatteryHealth, "Battery Health", "State of health over time.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryTyrePressure, "Tyre Pressure", "Tyre pressure readings over time.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryAirQuality, "Air Quality", "Cabin and outside particulate matter over time.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryCabinClimate, "Cabin Climate", "Cabin temperature and climate runtime.", BuiltInTab.History, TabItemKind.Card, null),
        new(TabItemId.HistoryAutomations, "Automations", "Audit trail of every remote command sent.", BuiltInTab.History, TabItemKind.Card, null),

        new(TabItemId.ControlsClimate, "Climate controls", "Start climate, set temperature and seat heating.", BuiltInTab.Controls, TabItemKind.Card, AppFeature.RemoteClimate),
        new(TabItemId.ControlsEngine, "Engine controls", "Remote start and stop for combustion vehicles.", BuiltInTab.Controls, TabItemKind.Card, AppFeature.RemoteClimate),
        new(TabItemId.ControlsCharging, "Charging controls", "Charge target, current limit and charging override.", BuiltInTab.Controls, TabItemKind.Card, AppFeature.RemoteCharging),
        new(TabItemId.ControlsChargingPlanner, "Smart Charging Planner", "The departure-aware charging plan for this vehicle.", BuiltInTab.Controls, TabItemKind.Card, AppFeature.SmartChargingPlanner),
        new(TabItemId.ControlsAccess, "Lock controls", "Lock, unlock and tailgate control.", BuiltInTab.Info, TabItemKind.Card, AppFeature.RemoteLocks),
        new(TabItemId.ControlsWindowsLocate, "Windows, honk & flash", "Window closing, honk and flash to locate.", BuiltInTab.Info, TabItemKind.Card, AppFeature.RemoteWindows),
        new(TabItemId.ControlsOta, "Vehicle software controls", "Install an available software update now.", BuiltInTab.Info, TabItemKind.Card, AppFeature.RemoteOta),
        new(TabItemId.ControlsRoutines, "Routines", "Save a sequence of commands to send in order, such as starting climate, setting a charge target and locking.", BuiltInTab.Controls, TabItemKind.Card, null),

        new(TabItemId.ControlsBanners, "Command status banners", "Sent, failed and offline notices, above the controls.", BuiltInTab.Controls, TabItemKind.Header, null),
        new(TabItemId.VehicleSwitcher, "Vehicle switcher", "Chips for moving between the vehicles on this account.", BuiltInTab.Vehicle, TabItemKind.Header, AppFeature.MultipleVehicles),
        new(TabItemId.InfoNavBar, "Section jump bar", "Freshness line, jump menu and the vehicle report menu.", BuiltInTab.Info, TabItemKind.Header, null),
        new(TabItemId.HistoryPeriodPicker, "Period picker", "7 / 30 / 90 day, year, all and custom range controls.", BuiltInTab.History, TabItemKind.Header, null)
    ];

    private static readonly IReadOnlyDictionary<TabItemId, TabEntry> ById =
        Catalog.ToDictionary(entry => entry.Id, entry => entry);

    /// <summary>Cards that read only the snapshot, preferences and the command gate.</summary>
    public static readonly IReadOnlySet<TabItemId> StandaloneItems = new HashSet<TabItemId>
    {
        TabItemId.VehicleSwitcher,
        TabItemId.VehicleHero,
        TabItemId.VehicleCharging,
        TabItemId.VehicleHomeCharger,
        TabItemId.VehicleOpenings,
        TabItemId.VehicleTyres,
        TabItemId.VehicleReadiness,
        TabItemId.VehicleLocation,
        TabItemId.VehicleWeather,
        TabItemId.VehicleReceipts,
        TabItemId.VehicleAttention,
        TabItemId.ControlsChargingPlanner,
        TabItemId.ControlsClimate,
        TabItemId.ControlsAccess,
        TabItemId.ControlsWindowsLocate,
        TabItemId.ControlsOta
    };

    /// <summary>Headers and cards with metadata; the retired ids and aliases are not entries.</summary>
    public static IReadOnlyList<TabEntry> Entries => Catalog;

    public static IReadOnlyList<TabItemId> Cards => Catalog.Where(entry => entry.IsCard).Select(entry => entry.Id).ToArray();

    public static IReadOnlyList<TabItemId> Headers => Catalog.Where(entry => entry.Kind == TabItemKind.Header).Select(entry => entry.Id).ToArray();

    public static string Id(TabItemId id) =>
        RawIds.TryGetValue(id, out var raw) ? raw : "square.dashed";

    public static TabItemId? Resolve(string? id) =>
        id is not null && ByRawId.TryGetValue(id, out var item) ? item : null;

    /// <summary>Renamed identities resolve to the card readers see today.</summary>
    public static TabItemId Canonical(TabItemId id) => id switch
    {
        TabItemId.VehicleChargingPlanner => TabItemId.ControlsChargingPlanner,
        TabItemId.ControlsReceipts => TabItemId.VehicleReceipts,
        _ => id
    };

    public static bool IsAlias(TabItemId id) => Aliases.Contains(id);

    public static bool IsRetired(TabItemId id) => Retired.Contains(id);

    public static TabEntry? Entry(TabItemId id) => ById.GetValueOrDefault(Canonical(id));

    public static AppFeature? PrimaryFeature(TabItemId id) => Entry(id)?.Feature;

    public static bool IsCard(TabItemId id) => Entry(id)?.IsCard ?? false;

    public static bool IsHeader(TabItemId id) => Entry(id)?.Kind == TabItemKind.Header;

    public static int DefaultHistoryPageSize(TabItemId id) => Canonical(id) switch
    {
        TabItemId.HistoryActivity or TabItemId.HistoryTrips => 5,
        TabItemId.HistoryChargingSessions or TabItemId.HistoryRecentFills => 8,
        TabItemId.HistoryAirCleaning or TabItemId.HistoryWarnings => 10,
        TabItemId.HistoryAutomations => 12,
        _ => 0
    };

    public static IReadOnlySet<TabItemId> NowInlineItems =>
        DefaultItems(BuiltInTab.Vehicle).Concat([TabItemId.VehicleTyres]).ToHashSet();

    public static IReadOnlySet<TabItemId> PortableCards =>
        StandaloneItems.Where(IsCard).ToHashSet();

    /// <summary>
    /// The cards the Plan surface can draw, in its shipped order plus the portable cards a reader
    /// may place deliberately. Membership is a renderer contract: a card not here is not drawn on
    /// Plan even when it belongs to another tab, and no portable card is drawn unless placed.
    /// </summary>
    public static readonly IReadOnlyList<TabItemId> PlanRenderedCards =
    [
        TabItemId.ControlsCharging,
        TabItemId.ControlsChargingPlanner,
        TabItemId.VehicleHomeCharger,
        TabItemId.VehicleReceipts,
        TabItemId.ControlsClimate,
        TabItemId.ControlsEngine,
        TabItemId.ControlsRoutines,
        TabItemId.ControlsAccess,
        TabItemId.ControlsWindowsLocate,
        TabItemId.ControlsOta,
        TabItemId.VehicleCharging,
        TabItemId.VehicleOpenings,
        TabItemId.VehicleTyres,
        TabItemId.VehicleLocation,
        TabItemId.VehicleReadiness,
        TabItemId.VehicleWeather,
        TabItemId.VehicleAttention,
        TabItemId.VehicleHero
    ];

    /// <summary>Cards whose content needs a capability the vehicle may not report.</summary>
    public static readonly IReadOnlySet<TabItemId> CapabilitySensitive = new HashSet<TabItemId>
    {
        TabItemId.VehicleChargingPlanner,
        TabItemId.ControlsChargingPlanner,
        TabItemId.ControlsCharging,
        TabItemId.VehicleFuelEngine,
        TabItemId.ControlsEngine,
        TabItemId.VehicleReadiness,
        TabItemId.InfoBatteryHealth,
        TabItemId.HistoryChargingSessions,
        TabItemId.HistoryChargingCurve,
        TabItemId.HistoryMonthlyCharging,
        TabItemId.HistoryChargeLocations,
        TabItemId.HistoryChargingHistory,
        TabItemId.HistoryBatteryHealth,
        TabItemId.HistoryFuelEconomy,
        TabItemId.HistoryRecentFills,
        TabItemId.HistoryConsumption
    };

    /// <summary>The home charger reads a saved charger login rather than the vehicle snapshot.</summary>
    public static bool RequiresSignIn(TabItemId id) => Canonical(id) == TabItemId.VehicleHomeCharger;

    public static bool RequiresCapability(TabItemId id) => CapabilitySensitive.Contains(Canonical(id));

    public static IReadOnlyList<TabItemId> ItemsIn(BuiltInTab tab) =>
        Catalog.Where(entry => entry.SourceTab == tab).Select(entry => entry.Id).ToArray();

    /// <summary>
    /// Stable ordering for an imported set: headers first, then the shipped order of each tab,
    /// then anything the reader added. Used to compare layouts irrespective of alias spelling.
    /// </summary>
    public static IReadOnlyList<TabItemId> CanonicalOrder(IEnumerable<TabItemId> items)
    {
        var rank = new Dictionary<TabItemId, int>();
        var order = 0;
        foreach (var tab in BuiltInTabs.All)
        {
            foreach (var id in DefaultItems(tab))
            {
                rank.TryAdd(id, order++);
            }
        }

        return items
            .Select(Canonical)
            .Where(id => !Retired.Contains(id))
            .Distinct()
            .OrderBy(id => IsHeader(id) ? 0 : 1)
            .ThenBy(id => rank.TryGetValue(id, out var position) ? position : int.MaxValue)
            .ThenBy(Id)
            .ToArray();
    }

    /// <summary>Whether a shipped tab has a renderer for an item.</summary>
    public static bool CanRender(TabItemId id, TabRef tab)
    {
        var canonical = Canonical(id);
        if (tab.BuiltIn is not { } builtIn)
        {
            return true;
        }

        if (builtIn == BuiltInTab.Settings)
        {
            return false;
        }

        return DefaultItems(builtIn).Contains(canonical) || PortableCards.Contains(canonical);
    }

    /// <summary>Everything a tab has a renderer for, including portable cards from other tabs.</summary>
    public static IReadOnlySet<TabItemId> Roster(TabRef tab)
    {
        if (tab.BuiltIn is not { } builtIn)
        {
            return StandaloneItems;
        }

        return builtIn == BuiltInTab.Settings
            ? new HashSet<TabItemId>()
            : DefaultItems(builtIn).Concat(PortableCards).ToHashSet();
    }

    /// <summary>The shipped layout of each built-in tab, in the order it was designed in.</summary>
    public static IReadOnlyList<TabItemId> DefaultItems(BuiltInTab tab) => tab switch
    {
        BuiltInTab.Vehicle => new[]
        {
            TabItemId.VehicleSwitcher, TabItemId.VehicleHero, TabItemId.VehicleReadiness,
            TabItemId.VehicleReceipts, TabItemId.VehicleAttention, TabItemId.VehicleExceptions,
            TabItemId.VehicleWeather, TabItemId.VehicleCharging, TabItemId.VehicleHomeCharger,
            TabItemId.ControlsChargingPlanner, TabItemId.VehicleFuelEngine, TabItemId.VehicleOpenings,
            TabItemId.VehicleLocation
        },
        BuiltInTab.Info => new[]
        {
            TabItemId.InfoNavBar, TabItemId.InfoOverview, TabItemId.InfoLocation, TabItemId.InfoDoors,
            TabItemId.ControlsAccess, TabItemId.ControlsWindowsLocate, TabItemId.InfoTyres,
            TabItemId.InfoFluids, TabItemId.InfoService, TabItemId.InfoWarranty,
            TabItemId.InfoBatteryHealth, TabItemId.InfoBatteryDiagnostics, TabItemId.InfoSoftware,
            TabItemId.ControlsOta, TabItemId.InfoFactoryBuild, TabItemId.InfoPowertrain,
            TabItemId.InfoExterior, TabItemId.InfoInterior, TabItemId.InfoChargeLocations,
            TabItemId.InfoWeather, TabItemId.InfoAirQuality, TabItemId.InfoTrip,
            TabItemId.InfoConnectivity, TabItemId.InfoCapabilities, TabItemId.InfoActivity,
            TabItemId.InfoFreshness
        },
        BuiltInTab.History => new[]
        {
            TabItemId.HistoryPeriodPicker, TabItemId.HistoryOverview,
            TabItemId.HistoryChargingSessions, TabItemId.HistoryChargingCurve,
            TabItemId.HistoryActivity, TabItemId.HistoryWarnings, TabItemId.HistoryAutomations,
            TabItemId.HistoryMonth, TabItemId.HistoryChargingHistory, TabItemId.HistoryMonthlyCharging,
            TabItemId.HistoryChargeLocations, TabItemId.HistoryTrips, TabItemId.HistoryDrivingPatterns,
            TabItemId.HistoryDistance, TabItemId.HistoryMonthlyMileage, TabItemId.HistoryReports,
            TabItemId.HistoryOdometer, TabItemId.HistoryEfficiency, TabItemId.HistoryConsumption,
            TabItemId.HistoryFuelEconomy, TabItemId.HistoryRecentFills, TabItemId.HistoryEmissions,
            TabItemId.HistoryAirCleaning, TabItemId.HistoryAirQuality, TabItemId.HistoryCabinClimate,
            TabItemId.HistoryBatteryHealth, TabItemId.HistoryTyrePressure
        },
        BuiltInTab.Controls => new[]
        {
            TabItemId.ControlsBanners, TabItemId.ControlsCharging, TabItemId.VehicleHomeCharger,
            TabItemId.VehicleReceipts, TabItemId.ControlsChargingPlanner, TabItemId.ControlsClimate,
            TabItemId.ControlsEngine, TabItemId.ControlsRoutines
        },
        _ => Array.Empty<TabItemId>()
    };
}

/// <summary>Which tab the panel is showing: a shipped tab or one of the reader's own.</summary>
public readonly record struct TabRef
{
    public BuiltInTab? BuiltIn { get; }
    public string? CustomId { get; }

    private TabRef(BuiltInTab? builtIn, string? customId)
    {
        BuiltIn = builtIn;
        CustomId = customId;
    }

    public static TabRef Of(BuiltInTab tab) => new(tab, null);

    public static TabRef Custom(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return new TabRef(null, id);
    }

    public static readonly TabRef Vehicle = Of(BuiltInTab.Vehicle);
    public static readonly TabRef Controls = Of(BuiltInTab.Controls);
    public static readonly TabRef History = Of(BuiltInTab.History);
    public static readonly TabRef Info = Of(BuiltInTab.Info);
    public static readonly TabRef Settings = Of(BuiltInTab.Settings);

    /// <summary>The key this tab is stored under; custom ids are generated once and never changed.</summary>
    public string StorageKey => BuiltIn is { } tab
        ? "builtin:" + BuiltInTabs.Id(tab)
        : "custom:" + CustomId!;

    public static TabRef? FromStorageKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        if (key.StartsWith("builtin:", StringComparison.Ordinal))
        {
            var raw = key["builtin:".Length..];
            foreach (var candidate in BuiltInTabs.All)
            {
                if (BuiltInTabs.Id(candidate) == raw)
                {
                    return Of(candidate);
                }
            }

            return null;
        }

        return key.StartsWith("custom:", StringComparison.Ordinal) && key.Length > "custom:".Length
            ? Custom(key["custom:".Length..])
            : null;
    }

    public override string ToString() => StorageKey;
}

/// <summary>A tab the reader built. Its id is persisted and never regenerated.</summary>
public sealed record CustomTab(string Id, string Name, string Symbol)
{
    public TabRef Reference => TabRef.Custom(Id);

    /// <summary>Glyphs already drawn by the app, so a custom tab cannot introduce a missing icon.</summary>
    public static readonly IReadOnlyList<string> SymbolChoices =
    [
        "square.grid.2x2", "bolt.car", "car.side", "bolt.fill", "batteryblock",
        "thermometer.medium", "location.fill", "chart.xyaxis.line", "chart.pie.fill",
        "powerplug.fill", "lock.fill", "fan", "wind", "road.lanes", "gauge.with.needle",
        "wrench.and.screwdriver", "shield.lefthalf.filled", "star.fill", "leaf.fill",
        "speedometer", "calendar", "clock", "mappin.and.ellipse"
    ];
}

/// <summary>How much of a card a placement draws.</summary>
public enum CardViewType
{
    Summary,
    Full
}

/// <summary>Which cards have two forms, and where their full form lives.</summary>
public static class CardViewSupport
{
    private static readonly IReadOnlyDictionary<TabItemId, BuiltInTab> SummaryDestinations =
        new Dictionary<TabItemId, BuiltInTab>
        {
            [TabItemId.ControlsChargingPlanner] = BuiltInTab.Controls,
            [TabItemId.VehicleHomeCharger] = BuiltInTab.Controls,
            [TabItemId.VehicleReadiness] = BuiltInTab.Controls,
            [TabItemId.VehicleOpenings] = BuiltInTab.Info,
            [TabItemId.VehicleLocation] = BuiltInTab.Info
        };

    public static bool HasMultipleViews(TabItemId id) => SummaryDestinations.ContainsKey(TabCatalog.Canonical(id));

    public static BuiltInTab? Destination(TabItemId id) =>
        SummaryDestinations.GetValueOrDefault(TabCatalog.Canonical(id));

    public static IReadOnlyList<CardViewType> Choices(TabItemId id, TabRef tab)
    {
        if (!HasMultipleViews(id))
        {
            return new[] { CardViewType.Full };
        }

        return Destination(id) == tab.BuiltIn
            ? new[] { CardViewType.Full }
            : new[] { CardViewType.Summary, CardViewType.Full };
    }

    /// <summary>Now has always drawn these cards as summaries; every other tab draws them full.</summary>
    public static CardViewType DefaultType(TabItemId id, TabRef tab) =>
        tab.BuiltIn == BuiltInTab.Vehicle && Choices(id, tab).Contains(CardViewType.Summary)
            ? CardViewType.Summary
            : CardViewType.Full;
}

/// <summary>What the Settings pane can say about a card on this car right now.</summary>
public enum PlacementMode
{
    Drawable,
    SwitchedOff,
    NotReported,
    Unsupported,
    NotSignedIn
}

/// <summary>
/// Pure availability rules ported from <c>TabItemAvailability.swift</c>. The booleans describe
/// the requirements of <paramref name="itemId"/>: pass <c>true</c> when a requirement does not
/// apply. <paramref name="placement"/> is the placement state read back from the composition.
/// Source precedence is not signed in, then unsupported, then switched off, then drawable; a
/// card with no reported reading is <see cref="PlacementMode.NotReported"/>.
/// </summary>
public static class TabAvailability
{
    public static PlacementMode Evaluate(
        TabItemId itemId,
        bool featureEnabled,
        bool capability,
        bool signedIn,
        PlacementMode placement)
    {
        if (!signedIn || placement == PlacementMode.NotSignedIn)
        {
            return PlacementMode.NotSignedIn;
        }

        // A retired identity has no renderer in this build, so it can never be drawn.
        var canonical = TabCatalog.Canonical(itemId);
        if (TabCatalog.IsRetired(canonical) || !capability || placement == PlacementMode.Unsupported)
        {
            return PlacementMode.Unsupported;
        }

        if (!featureEnabled || placement == PlacementMode.SwitchedOff)
        {
            return PlacementMode.SwitchedOff;
        }

        return placement == PlacementMode.NotReported ? PlacementMode.NotReported : PlacementMode.Drawable;
    }
}

/// <summary>
/// Which tabs exist, what is on each one, and in what order. Ported from
/// <c>TabComposition.swift</c>. Card placement and feature opt-in live here together only so a
/// native settings surface can write both; <see cref="SetFeature"/> never touches a placement.
/// </summary>
public sealed record TabComposition
{
    public const int CurrentVersion = 5;

    public TabComposition()
    {
    }

    /// <summary>Deep-copy constructor, also used by <c>with</c> expressions.</summary>
    public TabComposition(TabComposition other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Version = other.Version;
        TabContents = other.TabContents.ToDictionary(
            entry => entry.Key, entry => new List<TabItemId>(entry.Value), StringComparer.Ordinal);
        HiddenItems = new HashSet<TabItemId>(other.HiddenItems);
        HiddenPlacements = other.HiddenPlacements.ToDictionary(
            entry => entry.Key, entry => new HashSet<TabItemId>(entry.Value), StringComparer.Ordinal);
        CardViewTypes = other.CardViewTypes.ToDictionary(
            entry => entry.Key,
            entry => new Dictionary<TabItemId, CardViewType>(entry.Value),
            StringComparer.Ordinal);
        HiddenTabs = new HashSet<BuiltInTab>(other.HiddenTabs);
        CustomTabs = other.CustomTabs.Select(tab => tab with { }).ToList();
        TabOrder = new List<string>(other.TabOrder);
        EnabledFeatures = new HashSet<AppFeature>(other.EnabledFeatures);
    }

    /// <summary>Version 5 gives the home charger its own card.</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Tabs whose contents differ from the shipped layout, keyed by storage key.</summary>
    public Dictionary<string, List<TabItemId>> TabContents { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Items switched off where they live; hiding keeps their position.</summary>
    public HashSet<TabItemId> HiddenItems { get; set; } = [];

    /// <summary>Items switched off as a placement on a tab that does not own them.</summary>
    public Dictionary<string, HashSet<TabItemId>> HiddenPlacements { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Placement-specific card forms, keyed by tab and canonical item id.</summary>
    public Dictionary<string, Dictionary<TabItemId, CardViewType>> CardViewTypes { get; set; } = new(StringComparer.Ordinal);

    public HashSet<BuiltInTab> HiddenTabs { get; set; } = [];

    /// <summary>Tabs the reader built, in creation order, with ids that survive every update.</summary>
    public List<CustomTab> CustomTabs { get; set; } = [];

    /// <summary>The reader's tab order as storage keys; empty means the shipped order.</summary>
    public List<string> TabOrder { get; set; } = [];

    /// <summary>Feature permissions. Independent of where any card is placed or hidden.</summary>
    public HashSet<AppFeature> EnabledFeatures { get; set; } = new(AppFeatures.DefaultEnabled);

    public static TabComposition Default => new();

    // MARK: - Reading

    public IReadOnlyList<TabItemId> Items(TabRef tab) =>
        TabContents.TryGetValue(tab.StorageKey, out var stored)
            ? stored
            : tab.BuiltIn is { } builtIn ? TabCatalog.DefaultItems(builtIn) : Array.Empty<TabItemId>();

    public bool Shows(TabItemId item) => !HiddenItems.Contains(TabCatalog.Canonical(item));

    public bool IsHidden(TabItemId item) => !Shows(item);

    private static bool OwnsVisibility(TabItemId item, TabRef tab) =>
        tab.BuiltIn is { } builtIn && TabCatalog.Entry(item)?.SourceTab == builtIn;

    /// <summary>
    /// The card's own switch applies where it lives; a card placed elsewhere is governed only
    /// by that placement, so hiding it on Now does not take it off a custom tab.
    /// </summary>
    public bool IsHidden(TabItemId item, TabRef tab)
    {
        var id = TabCatalog.Canonical(item);
        return OwnsVisibility(id, tab)
            ? HiddenItems.Contains(id)
            : HiddenPlacements.TryGetValue(tab.StorageKey, out var hidden) && hidden.Contains(id);
    }

    public bool Shows(TabItemId item, TabRef tab) => !IsHidden(item, tab);

    /// <summary>Every switch that applies to one tab.</summary>
    public IReadOnlySet<TabItemId> HiddenItemsFor(TabRef tab)
    {
        var result = new HashSet<TabItemId>(HiddenItems.Where(item => OwnsVisibility(item, tab)));
        if (HiddenPlacements.TryGetValue(tab.StorageKey, out var placed))
        {
            result.UnionWith(placed);
        }

        return result;
    }

    public CardViewType? StoredViewType(TabItemId item, TabRef tab) =>
        CardViewTypes.TryGetValue(tab.StorageKey, out var values)
        && values.TryGetValue(TabCatalog.Canonical(item), out var type)
            ? type
            : null;

    public CardViewType ViewType(TabItemId item, TabRef tab) =>
        StoredViewType(item, tab) ?? CardViewSupport.DefaultType(item, tab);

    public CustomTab? CustomTab(string id) => CustomTabs.FirstOrDefault(tab => tab.Id == id);

    public string Title(TabRef tab) => tab.CustomId is { } id
        ? CustomTab(id)?.Name ?? "Custom Tab"
        : tab.BuiltIn is { } builtIn ? BuiltInTabs.Title(builtIn) : "Tab";

    public string Symbol(TabRef tab) => tab.CustomId is { } id
        ? CustomTab(id)?.Symbol ?? "square.grid.2x2"
        : tab.BuiltIn is { } builtIn ? BuiltInTabs.Symbol(builtIn) : "square.grid.2x2";

    /// <summary>
    /// Tabs the bar draws in order. Settings is appended when asked for, but never composable.
    /// </summary>
    public IReadOnlyList<TabRef> VisibleTabs(bool includeSettings = false)
    {
        var result = OrderedTabs().Where(IsVisible).ToList();
        if (includeSettings)
        {
            result.Add(TabRef.Settings);
        }

        return result;
    }

    /// <summary>Every tab, hidden or not, in the reader's order. Settings is never listed here.</summary>
    public IReadOnlyList<TabRef> OrderedTabs()
    {
        var existing = BuiltInTabs.Orderable.Select(TabRef.Of)
            .Concat(CustomTabs.Select(tab => tab.Reference))
            .ToList();
        if (TabOrder.Count == 0)
        {
            return existing;
        }

        var remaining = new List<TabRef>(existing);
        var ordered = new List<TabRef>(remaining.Count);
        foreach (var key in TabOrder)
        {
            var index = remaining.FindIndex(tab => tab.StorageKey == key);
            if (index < 0)
            {
                continue;
            }

            ordered.Add(remaining[index]);
            remaining.RemoveAt(index);
        }

        ordered.AddRange(remaining);
        return ordered;
    }

    /// <summary>
    /// Writes an explicit order. Storing the shipped order is the same as storing nothing, so a
    /// tab added in a later build keeps its place at the end of the reader's arrangement.
    /// </summary>
    public void SetTabOrder(IEnumerable<TabRef> tabs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var keys = tabs.Select(tab => tab.StorageKey).Where(key => seen.Add(key)).ToList();
        var shipped = new TabComposition(this) { TabOrder = new List<string>() };
        TabOrder = keys.SequenceEqual(shipped.OrderedTabs().Select(tab => tab.StorageKey))
            ? new List<string>()
            : keys;
    }

    public void MoveTab(TabRef tab, int offset)
    {
        var order = OrderedTabs().ToList();
        var index = order.IndexOf(tab);
        if (index < 0 || index + offset < 0 || index + offset >= order.Count)
        {
            return;
        }

        (order[index], order[index + offset]) = (order[index + offset], order[index]);
        SetTabOrder(order);
    }

    public void MoveTab(TabRef tab, TabRef target)
    {
        if (tab == target)
        {
            return;
        }

        var order = OrderedTabs().ToList();
        var from = order.IndexOf(tab);
        var to = order.IndexOf(target);
        if (from < 0 || to < 0)
        {
            return;
        }

        order.RemoveAt(from);
        order.Insert(to, tab);
        SetTabOrder(order);
    }

    public void MoveTabToFirst(TabRef tab)
    {
        var order = OrderedTabs().ToList();
        var from = order.IndexOf(tab);
        if (from <= 0)
        {
            return;
        }

        order.RemoveAt(from);
        order.Insert(0, tab);
        SetTabOrder(order);
    }

    public void ResetTabOrder() => TabOrder = [];

    public bool CanMoveTab(TabRef tab, int offset)
    {
        var order = OrderedTabs().ToList();
        var index = order.IndexOf(tab);
        return index >= 0 && index + offset >= 0 && index + offset < order.Count;
    }

    public bool IsShipped(TabRef tab) => !TabContents.ContainsKey(tab.StorageKey) && tab.BuiltIn is not null;

    public bool IsVisible(TabRef tab)
    {
        if (tab.BuiltIn is { } builtIn)
        {
            return builtIn == BuiltInTab.Settings || !HiddenTabs.Contains(builtIn);
        }

        return tab.CustomId is { } id && CustomTabs.Any(candidate => candidate.Id == id);
    }

    /// <summary>Cards and headers a tab draws, with hidden ones removed.</summary>
    public IReadOnlyList<TabItemId> VisibleItems(TabRef tab)
    {
        if (!IsVisible(tab))
        {
            return Array.Empty<TabItemId>();
        }

        var visible = RenderableItems(tab).Where(item => Shows(item, tab)).ToList();
        InjectNowTyres(tab, visible);
        return visible;
    }

    /// <summary>
    /// Tyres belongs to Now's inline cards (<see cref="TabCatalog.NowInlineItems"/>) but is not
    /// part of the shipped list a saved layout stores, so a Now layout that never placed it
    /// still draws it, in its designed slot after Openings (before Location when Openings is
    /// absent, at the end when neither neighbour is drawn). The insertion only shapes this
    /// returned list: it never writes <see cref="Items"/>, so saving through the editor cannot
    /// persist a card the reader never placed. A deliberate hide — the card's own switch in
    /// <see cref="HiddenItems"/>, or a hidden placement on this tab — suppresses it, and a
    /// layout that did place Tyres keeps the reader's stored position instead. Mirrors the
    /// macOS <c>nowInlineItems</c>/<c>includesNewItems</c> drawing path, vehicle tab only.
    /// </summary>
    private void InjectNowTyres(TabRef tab, List<TabItemId> visible)
    {
        if (tab.BuiltIn != BuiltInTab.Vehicle
            || visible.Contains(TabItemId.VehicleTyres)
            || IsHidden(TabItemId.VehicleTyres, tab)
            || (HiddenPlacements.TryGetValue(tab.StorageKey, out var hiddenPlacements)
                && hiddenPlacements.Contains(TabItemId.VehicleTyres)))
        {
            return;
        }

        var openingsIndex = visible.IndexOf(TabItemId.VehicleOpenings);
        if (openingsIndex >= 0)
        {
            visible.Insert(openingsIndex + 1, TabItemId.VehicleTyres);
            return;
        }

        var locationIndex = visible.IndexOf(TabItemId.VehicleLocation);
        if (locationIndex >= 0)
        {
            visible.Insert(locationIndex, TabItemId.VehicleTyres);
        }
        else
        {
            visible.Add(TabItemId.VehicleTyres);
        }
    }

    public IReadOnlyList<TabItemId> RenderableItems(TabRef tab) =>
        Items(tab).Where(item => TabCatalog.CanRender(item, tab)).ToArray();

    public IReadOnlyList<TabItemId> VisibleCards(TabRef tab) =>
        VisibleItems(tab).Where(TabCatalog.IsCard).ToArray();

    // MARK: - Writing

    public void SetItem(TabItemId item, bool shown)
    {
        var id = TabCatalog.Canonical(item);
        if (shown)
        {
            HiddenItems.Remove(id);
        }
        else
        {
            HiddenItems.Add(id);
        }
    }

    public void SetItem(TabItemId item, bool shown, TabRef tab)
    {
        var id = TabCatalog.Canonical(item);
        if (OwnsVisibility(id, tab))
        {
            SetItem(id, shown);
            return;
        }

        if (shown)
        {
            if (HiddenPlacements.TryGetValue(tab.StorageKey, out var hidden))
            {
                hidden.Remove(id);
                if (hidden.Count == 0)
                {
                    HiddenPlacements.Remove(tab.StorageKey);
                }
            }
        }
        else
        {
            if (!HiddenPlacements.TryGetValue(tab.StorageKey, out var set))
            {
                HiddenPlacements[tab.StorageKey] = set = [];
            }

            set.Add(id);
        }
    }

    public void SetTab(BuiltInTab tab, bool shown)
    {
        if (!BuiltInTabs.IsHideable(tab))
        {
            return;
        }

        if (shown)
        {
            HiddenTabs.Remove(tab);
        }
        else
        {
            HiddenTabs.Add(tab);
        }
    }

    /// <summary>
    /// Writes an arrangement. A built-in tab keeps its own cards ahead of borrowed ones, and an
    /// arrangement that returns to the shipped layout drops the override.
    /// </summary>
    public void SetItems(IEnumerable<TabItemId> items, TabRef tab)
    {
        var deduplicated = new List<TabItemId>();
        foreach (var raw in items)
        {
            var id = TabCatalog.Canonical(raw);
            if (!deduplicated.Contains(id))
            {
                deduplicated.Add(id);
            }
        }

        if (tab.BuiltIn is { } builtIn)
        {
            var own = builtIn == BuiltInTab.Vehicle
                ? TabCatalog.NowInlineItems
                : TabCatalog.DefaultItems(builtIn).ToHashSet();
            var ordered = deduplicated.Where(own.Contains).Concat(deduplicated.Where(id => !own.Contains(id))).ToList();
            if (ordered.SequenceEqual(TabCatalog.DefaultItems(builtIn)))
            {
                TabContents.Remove(tab.StorageKey);
                return;
            }

            deduplicated = ordered;
        }

        TabContents[tab.StorageKey] = deduplicated;
    }

    public void Move(TabItemId item, TabRef tab, int offset)
    {
        var current = Items(tab).ToList();
        var index = current.IndexOf(item);
        if (index < 0 || !CanMove(item, tab, offset))
        {
            return;
        }

        (current[index], current[index + offset]) = (current[index + offset], current[index]);
        SetItems(current, tab);
    }

    public void Move(TabItemId item, TabItemId target, TabRef tab)
    {
        if (item == target)
        {
            return;
        }

        var current = Items(tab).ToList();
        var from = current.IndexOf(item);
        var to = current.IndexOf(target);
        if (from < 0 || to < 0)
        {
            return;
        }

        current.RemoveAt(from);
        current.Insert(to, item);
        SetItems(current, tab);
    }

    public bool CanMove(TabItemId item, TabRef tab, int offset)
    {
        var current = Items(tab).ToList();
        var index = current.IndexOf(item);
        if (index < 0 || index + offset < 0 || index + offset >= current.Count)
        {
            return false;
        }

        if (tab.BuiltIn is not { } builtIn)
        {
            return true;
        }

        // A borrowed card lives below the tab's own cards and has no place among them.
        var own = builtIn == BuiltInTab.Vehicle
            ? TabCatalog.NowInlineItems
            : TabCatalog.DefaultItems(builtIn).ToHashSet();
        return own.Contains(item) && own.Contains(current[index + offset]);
    }

    /// <summary>Puts an item on a tab: headers at the top, cards appended below.</summary>
    public void AddItem(TabItemId item, TabRef tab)
    {
        var id = TabCatalog.Canonical(item);
        if (!TabCatalog.CanRender(id, tab) || TabCatalog.Entry(id) is not { } entry)
        {
            return;
        }

        SetItem(id, true, tab);
        var current = Items(tab).ToList();
        if (current.Contains(id))
        {
            return;
        }

        if (entry.IsCard)
        {
            current.Add(id);
        }
        else
        {
            current.Insert(0, id);
        }

        SetItems(current, tab);
    }

    public void RemoveItem(TabItemId item, TabRef tab)
    {
        var id = TabCatalog.Canonical(item);
        var ownsCard = OwnsVisibility(id, tab);
        var current = Items(tab).ToList();
        if (!current.Contains(id))
        {
            if (ownsCard)
            {
                HiddenItems.Add(id);
            }

            return;
        }

        current.RemoveAll(candidate => candidate == id);
        SetItems(current, tab);
        if (CardViewTypes.TryGetValue(tab.StorageKey, out var views))
        {
            views.Remove(id);
            if (views.Count == 0)
            {
                CardViewTypes.Remove(tab.StorageKey);
            }
        }

        if (ownsCard)
        {
            HiddenItems.Add(id);
        }
        else if (HiddenPlacements.TryGetValue(tab.StorageKey, out var hidden))
        {
            hidden.Remove(id);
            if (hidden.Count == 0)
            {
                HiddenPlacements.Remove(tab.StorageKey);
            }
        }
    }

    public void SetViewType(CardViewType type, TabItemId item, TabRef tab)
    {
        var id = TabCatalog.Canonical(item);
        if (!TabCatalog.CanRender(id, tab)
            || !Items(tab).Contains(id)
            || !CardViewSupport.Choices(id, tab).Contains(type))
        {
            return;
        }

        if (!CardViewTypes.TryGetValue(tab.StorageKey, out var values))
        {
            CardViewTypes[tab.StorageKey] = values = [];
        }

        if (type == CardViewSupport.DefaultType(id, tab))
        {
            values.Remove(id);
        }
        else
        {
            values[id] = type;
        }

        if (values.Count == 0)
        {
            CardViewTypes.Remove(tab.StorageKey);
        }
    }

    public void ClearViewTypes(TabRef tab) => CardViewTypes.Remove(tab.StorageKey);

    // MARK: - Custom tabs

    public TabRef AddCustomTab(string name, string symbol = "square.grid.2x2")
    {
        var tab = new CustomTab(Guid.NewGuid().ToString("N"), UniqueName(name), symbol);
        CustomTabs.Add(tab);
        return tab.Reference;
    }

    public void Rename(string id, string name)
    {
        var index = CustomTabs.FindIndex(tab => tab.Id == id);
        if (index < 0)
        {
            return;
        }

        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        CustomTabs[index] = CustomTabs[index] with { Name = trimmed };
    }

    public void SetSymbol(string id, string symbol)
    {
        var index = CustomTabs.FindIndex(tab => tab.Id == id);
        if (index >= 0)
        {
            CustomTabs[index] = CustomTabs[index] with { Symbol = symbol };
        }
    }

    public void RemoveCustomTab(string id)
    {
        var reference = TabRef.Custom(id);
        CustomTabs.RemoveAll(tab => tab.Id == id);
        TabContents.Remove(reference.StorageKey);
        HiddenPlacements.Remove(reference.StorageKey);
        CardViewTypes.Remove(reference.StorageKey);
        TabOrder.RemoveAll(key => key == reference.StorageKey);
        // Removing a tab can leave the stored order equal to the shipped one; canonicalise it.
        SetTabOrder(OrderedTabs());
    }

    public TabRef? DuplicateCustomTab(string id)
    {
        var source = CustomTab(id);
        if (source is null)
        {
            return null;
        }

        var copy = AddCustomTab(source.Name + " copy", source.Symbol);
        var carried = VisibleItems(source.Reference);
        SetItems(carried, copy);
        foreach (var item in carried)
        {
            if (StoredViewType(item, source.Reference) is { } type)
            {
                SetViewType(type, item, copy);
            }
        }

        return copy;
    }

    private string UniqueName(string proposed)
    {
        var trimmed = proposed.Trim();
        var name = trimmed.Length == 0 ? "My Tab" : trimmed;
        if (CustomTabs.All(tab => tab.Name != name))
        {
            return name;
        }

        var index = 2;
        while (CustomTabs.Any(tab => tab.Name == name + " " + index))
        {
            index++;
        }

        return name + " " + index;
    }

    // MARK: - Feature gating

    public bool IsFeatureEnabled(AppFeature feature) => EnabledFeatures.Contains(feature);

    /// <summary>
    /// Changes a permission without writing a tab, card, placement or hidden item. This is the
    /// independence rule behind Settings → Features and the tab/card editor.
    /// </summary>
    public void SetFeature(AppFeature feature, bool enabled)
    {
        if (enabled)
        {
            EnabledFeatures.Add(feature);
        }
        else
        {
            EnabledFeatures.Remove(feature);
        }
    }

    /// <summary>Availability for one item on one tab, combining permissions with placement.</summary>
    public PlacementMode Availability(TabItemId item, bool capability, bool signedIn, TabRef tab)
    {
        var feature = TabCatalog.PrimaryFeature(item);
        var featureEnabled = feature is null || IsFeatureEnabled(feature.Value);
        var placement = IsHidden(item, tab) ? PlacementMode.SwitchedOff : PlacementMode.Drawable;
        return TabAvailability.Evaluate(item, featureEnabled, capability, signedIn, placement);
    }

    // MARK: - Repair and migration

    /// <summary>
    /// Upgrades an older layout and drops everything this build can no longer draw. Idempotent:
    /// normalizing a normalized composition changes nothing.
    /// </summary>
    public TabComposition Normalized()
    {
        var result = new TabComposition(this);
        var seenCustomIds = new HashSet<string>(StringComparer.Ordinal);
        result.CustomTabs = result.CustomTabs
            .Where(tab => !string.IsNullOrWhiteSpace(tab.Id) && seenCustomIds.Add(tab.Id))
            .ToList();

        if (result.Version < 2)
        {
            var key = TabRef.History.StorageKey;
            if (result.TabContents.TryGetValue(key, out var items))
            {
                foreach (var id in new[] { TabItemId.HistoryWarnings, TabItemId.HistoryTyrePressure })
                {
                    if (!items.Contains(id))
                    {
                        items.Add(id);
                    }
                }
            }

            result.Version = 2;
        }

        if (result.Version < 3)
        {
            // Lock, windows/locate and software controls moved from Plan to Car.
            TabItemId[] moved =
            [
                TabItemId.ControlsAccess, TabItemId.ControlsWindowsLocate, TabItemId.ControlsOta
            ];
            var carKey = TabRef.Info.StorageKey;
            if (result.TabContents.TryGetValue(carKey, out var carItems))
            {
                foreach (var id in moved)
                {
                    if (!carItems.Contains(id) && !result.HiddenItems.Contains(id))
                    {
                        carItems.Add(id);
                    }
                }
            }

            var planKey = TabRef.Controls.StorageKey;
            if (result.TabContents.TryGetValue(planKey, out var planItems))
            {
                planItems.RemoveAll(moved.Contains);
            }

            result.Version = 3;
        }

        if (result.Version < 4)
        {
            if (result.HiddenItems.Remove(TabItemId.VehicleChargingPlanner))
            {
                AddHiddenPlacement(result, TabRef.Vehicle, TabItemId.ControlsChargingPlanner);
            }

            if (result.HiddenItems.Remove(TabItemId.ControlsReceipts))
            {
                AddHiddenPlacement(result, TabRef.Controls, TabItemId.VehicleReceipts);
            }

            result.Version = 4;
        }

        if (result.Version < 5)
        {
            // The home charger used to be a section inside Charging; it is its own card now.
            var keys = new HashSet<string>(result.TabContents.Keys, StringComparer.Ordinal)
            {
                TabRef.Vehicle.StorageKey,
                TabRef.Controls.StorageKey
            };
            foreach (var key in keys)
            {
                if (TabRef.FromStorageKey(key) is not { } tab || tab.BuiltIn == BuiltInTab.Settings)
                {
                    continue;
                }

                var anchor = tab.BuiltIn == BuiltInTab.Controls
                    ? TabItemId.ControlsCharging
                    : TabItemId.VehicleCharging;
                if (result.TabContents.TryGetValue(key, out var items))
                {
                    var index = items.IndexOf(anchor);
                    if (index >= 0 && !items.Contains(TabItemId.VehicleHomeCharger))
                    {
                        items.Insert(index + 1, TabItemId.VehicleHomeCharger);
                    }
                }

                if (!result.IsHidden(anchor, tab))
                {
                    continue;
                }

                if (OwnsVisibility(TabItemId.VehicleHomeCharger, tab))
                {
                    result.HiddenItems.Add(TabItemId.VehicleHomeCharger);
                }
                else
                {
                    AddHiddenPlacement(result, tab, TabItemId.VehicleHomeCharger);
                }
            }

            result.Version = 5;
        }

        result.HiddenTabs.Remove(BuiltInTab.Settings);
        var customIds = result.CustomTabs.Select(tab => tab.Id).ToHashSet(StringComparer.Ordinal);
        var known = TabCatalog.AllIds.Where(id => !TabCatalog.IsRetired(id)).ToHashSet();
        result.HiddenItems = result.HiddenItems.Select(TabCatalog.Canonical).Where(known.Contains).ToHashSet();

        var contents = new Dictionary<string, List<TabItemId>>(StringComparer.Ordinal);
        foreach (var (key, items) in result.TabContents)
        {
            if (TabRef.FromStorageKey(key) is not { } tab)
            {
                continue;
            }

            if (tab.CustomId is { } id && !customIds.Contains(id))
            {
                continue;
            }

            var seen = new HashSet<TabItemId>();
            var filtered = new List<TabItemId>();
            foreach (var raw in items)
            {
                var canonical = TabCatalog.Canonical(raw);
                if (!known.Contains(canonical)
                    || !TabCatalog.CanRender(canonical, tab)
                    || !seen.Add(canonical))
                {
                    continue;
                }

                filtered.Add(canonical);
            }

            if (filtered.Count == 0 && (items.Count != 0 || tab.BuiltIn is null))
            {
                continue;
            }

            // A built-in tab back at the shipped layout tracks future default changes again.
            if (tab.BuiltIn is { } builtIn && filtered.SequenceEqual(TabCatalog.DefaultItems(builtIn)))
            {
                continue;
            }

            contents[key] = filtered;
        }

        result.TabContents = contents;

        var placements = new Dictionary<string, HashSet<TabItemId>>(StringComparer.Ordinal);
        foreach (var (key, hidden) in result.HiddenPlacements)
        {
            if (TabRef.FromStorageKey(key) is not { } tab)
            {
                continue;
            }

            if (tab.CustomId is { } id && !customIds.Contains(id))
            {
                continue;
            }

            var placed = result.Items(tab).Select(TabCatalog.Canonical).ToHashSet();
            var filtered = hidden.Select(TabCatalog.Canonical).Where(placed.Contains).ToHashSet();
            if (filtered.Count > 0)
            {
                placements[key] = filtered;
            }
        }

        result.HiddenPlacements = placements;

        var views = new Dictionary<string, Dictionary<TabItemId, CardViewType>>(StringComparer.Ordinal);
        foreach (var (key, values) in result.CardViewTypes)
        {
            if (TabRef.FromStorageKey(key) is not { } tab || tab.BuiltIn == BuiltInTab.Settings)
            {
                continue;
            }

            if (tab.CustomId is { } id && !customIds.Contains(id))
            {
                continue;
            }

            var placed = result.Items(tab).Select(TabCatalog.Canonical).ToHashSet();
            var filtered = new Dictionary<TabItemId, CardViewType>();
            foreach (var (raw, type) in values)
            {
                var canonical = TabCatalog.Canonical(raw);
                if (!placed.Contains(canonical)
                    || !CardViewSupport.Choices(canonical, tab).Contains(type)
                    || type == CardViewSupport.DefaultType(canonical, tab))
                {
                    continue;
                }

                filtered[canonical] = type;
            }

            if (filtered.Count > 0)
            {
                views[key] = filtered;
            }
        }

        result.CardViewTypes = views;

        var validKeys = BuiltInTabs.Orderable
            .Select(tab => TabRef.Of(tab).StorageKey)
            .Concat(customIds.Select(id => TabRef.Custom(id).StorageKey))
            .ToHashSet(StringComparer.Ordinal);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        result.TabOrder = result.TabOrder.Where(key => seenKeys.Add(key) && validKeys.Contains(key)).ToList();
        result.EnabledFeatures = result.EnabledFeatures.Where(AppFeatures.All.Contains).ToHashSet();
        return result;
    }

    private static void AddHiddenPlacement(TabComposition composition, TabRef tab, TabItemId item)
    {
        if (!composition.HiddenPlacements.TryGetValue(tab.StorageKey, out var hidden))
        {
            composition.HiddenPlacements[tab.StorageKey] = hidden = [];
        }

        hidden.Add(TabCatalog.Canonical(item));
    }

    // MARK: - Persistence

    /// <summary>Writes a composition with stable string identifiers, including aliases on read.</summary>
    public string ToJson() => JsonSerializer.Serialize(new
    {
        version = Version,
        tabContents = TabContents.ToDictionary(
            entry => entry.Key, entry => entry.Value.Select(TabCatalog.Id).ToArray()),
        hiddenItems = HiddenItems.Select(TabCatalog.Id).ToArray(),
        hiddenPlacements = HiddenPlacements.ToDictionary(
            entry => entry.Key, entry => entry.Value.Select(TabCatalog.Id).ToArray()),
        cardViewTypes = CardViewTypes.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.ToDictionary(
                value => TabCatalog.Id(value.Key),
                value => value.Value.ToString().ToLowerInvariant(),
                StringComparer.Ordinal)),
        hiddenTabs = HiddenTabs.Select(BuiltInTabs.Id).ToArray(),
        customTabs = CustomTabs.Select(tab => new { id = tab.Id, name = tab.Name, symbol = tab.Symbol }).ToArray(),
        tabOrder = TabOrder.ToArray(),
        enabledFeatures = EnabledFeatures.Select(AppFeatures.Id).ToArray()
    });

    /// <summary>
    /// Reads a composition leniently: unknown cards and tabs drop out alone instead of discarding
    /// the whole arrangement. The result is migrated to the current version.
    /// </summary>
    public static TabComposition FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var result = new TabComposition();
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // A corrupt stored layout costs the arrangement, not the interface.
            return result;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            result.Version = ReadInt(root, "version", 1);
            result.TabContents = ReadStringLists(root, "tabContents").ToDictionary(
                entry => entry.Key,
                entry => entry.Value.Select(ResolveId).OfType<TabItemId>().ToList(),
                StringComparer.Ordinal);
            result.HiddenItems = ReadStrings(root, "hiddenItems")
                .Select(ResolveId).OfType<TabItemId>().ToHashSet();
            result.HiddenPlacements = ReadStringLists(root, "hiddenPlacements").ToDictionary(
                entry => entry.Key,
                entry => entry.Value.Select(ResolveId).OfType<TabItemId>().ToHashSet(),
                StringComparer.Ordinal);

            var views = new Dictionary<string, Dictionary<TabItemId, CardViewType>>(StringComparer.Ordinal);
            if (root.TryGetProperty("cardViewTypes", out var viewObject)
                && viewObject.ValueKind == JsonValueKind.Object)
            {
                foreach (var tabProperty in viewObject.EnumerateObject())
                {
                    var values = new Dictionary<TabItemId, CardViewType>();
                    if (tabProperty.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var value in tabProperty.Value.EnumerateObject())
                        {
                            if (ResolveId(value.Name) is { } id
                                && value.Value.ValueKind == JsonValueKind.String
                                && Enum.TryParse<CardViewType>(value.Value.GetString(), true, out var type))
                            {
                                values[id] = type;
                            }
                        }
                    }

                    if (values.Count > 0)
                    {
                        views[tabProperty.Name] = values;
                    }
                }
            }

            result.CardViewTypes = views;
            result.HiddenTabs = ReadStrings(root, "hiddenTabs")
                .Select(ResolveBuiltIn)
                .OfType<BuiltInTab>()
                .ToHashSet();
            result.CustomTabs = ReadCustomTabs(root);
            result.TabOrder = ReadStrings(root, "tabOrder");
            result.EnabledFeatures = root.TryGetProperty("enabledFeatures", out var features)
                && features.ValueKind == JsonValueKind.Array
                    ? ReadStrings(root, "enabledFeatures")
                        .Select(AppFeatures.Resolve).OfType<AppFeature>().ToHashSet()
                    : new HashSet<AppFeature>(AppFeatures.DefaultEnabled);
            return result.Normalized();
        }
    }

    private static BuiltInTab? ResolveBuiltIn(string raw)
    {
        foreach (var tab in BuiltInTabs.All)
        {
            if (BuiltInTabs.Id(tab) == raw)
            {
                return tab;
            }
        }

        return null;
    }

    private static TabItemId? ResolveId(string raw) => TabCatalog.Resolve(raw);

    private static int ReadInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : fallback;

    private static List<string> ReadStrings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .ToList()
            : [];

    private static Dictionary<string, List<string>> ReadStringLists(JsonElement root, string name)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                result[property.Name] = property.Value.ValueKind == JsonValueKind.Array
                    ? property.Value.EnumerateArray()
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!)
                        .ToList()
                    : [];
            }
        }

        return result;
    }

    private static List<CustomTab> ReadCustomTabs(JsonElement root)
    {
        var result = new List<CustomTab>();
        if (!root.TryGetProperty("customTabs", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = item.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String
                ? idValue.GetString()
                : null;
            var name = item.TryGetProperty("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
                ? nameValue.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var symbol = item.TryGetProperty("symbol", out var symbolValue)
                && symbolValue.ValueKind == JsonValueKind.String
                    ? symbolValue.GetString()
                    : null;
            result.Add(new CustomTab(id, name, symbol ?? "square.grid.2x2"));
        }

        return result;
    }
}
