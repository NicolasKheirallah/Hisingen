import AppKit
import HisingenIntents
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport
@testable import HisingenWidget

/// Renders the screens `docs/features.md` shows that the panel and tour renders do not cover, in
/// light and dark at double resolution. Every value is invented. Off unless
/// `HISINGEN_GUIDE_RENDERS` names an output folder:
///
///     HISINGEN_GUIDE_RENDERS=/tmp/hisingen-guide sh Scripts/test.sh --filter FeatureGuideRenderTests
@Suite(.serialized)
@MainActor
struct FeatureGuideRenderTests {
    private static let vin = "YSMTEST"

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_GUIDE_RENDERS"] != nil))
    func settingsAndAutomation() async throws {
        let stage = try Stage(label: "GuideSettings")
        defer { stage.window.close() }
        let preferences = stage.preferences
        preferences.plannerReadyByMinute = 7 * 60
        preferences.plannerMinimumPercentage = 30
        preferences.plannerSplitsWindows = true
        preferences.phoneAlertsEnabled = true
        preferences.recurringReportEnabled = true
        preferences.solarArrayKwp = 9.6
        preferences.solarArrayTiltDegrees = 30
        preferences.solarArrayAzimuthDegrees = 0
        preferences.scheduledCommands = [
            ScheduledCommand(hour: 7, minute: 15, weekdays: [2, 3, 4, 5, 6], command: .startClimate(
                temperatureCelsius: 21, frontLeftSeat: .off, frontRightSeat: .off,
                rearLeftSeat: .off, rearRightSeat: .off, steeringWheel: .off))
        ]
        preferences.locationTriggers = [
            LocationTrigger(id: UUID(), event: .departure, locationID: "home", command: .lock, isEnabled: true)
        ]
        preferences.conditionTriggers = [
            ConditionTrigger(event: .batteryBelow, batteryPercent: 30, command: .stopClimate),
            ConditionTrigger(event: .pluggedIn, batteryPercent: 30, command: .lock)
        ]
        preferences.chargingOverstayRules = [
            ChargingOverstayRule(scope: .location, target: "Harbour garage", graceMinutes: 30, amount: 20,
                                 unit: .perHour, currencySymbol: "kr")
        ]
        AutomaticBackup.setFolder(URL(fileURLWithPath: "/Volumes/Backup/Hisingen"), in: preferences.d)
        let binder = stage.binder
        let fleet = FleetSnapshot(configuredVINs: [Self.vin], activeState: stage.state)
        let palette = [
            CommandPaletteItem(id: "now", title: "Now", symbol: "car", category: .navigation, shortcutHint: "⌘1"),
            CommandPaletteItem(id: "log", title: "Log", symbol: "clock", category: .navigation, shortcutHint: "⌘3"),
            CommandPaletteItem(id: "lock", title: "Lock Vehicle", subtitle: "Polestar 2", symbol: "lock", category: .command),
            CommandPaletteItem(id: "climate", title: "Start Cabin Climate", subtitle: "Polestar 2", symbol: "fan", category: .command)
        ]
        try await stage.write(Card { PlannerRulesRows(binder: binder) }, "planner-rules", width: 560)
        try await stage.write(AutomationSettingsCards(binder: binder, fleet: fleet, state: stage.state), "automations", width: 560)
        try await stage.write(Card { PhoneAlertRows(binder: binder) }, "phone-alerts", width: 560)
        try await stage.write(AutomaticBackupCard(database: stage.database, defaults: preferences.d,
                                                  keychain: preferences.keychain), "automatic-backup", width: 560)
        try await stage.write(SettingsChargingFeesCard(binder: binder, pairings: []), "idle-fees", width: 560)
        try await stage.write(Card { SettingsSolarArrayRows(binder: binder) }, "solar-panels", width: 560)
        try await stage.write(Card { SettingsEuropeanSpotSection(binder: binder) }, "european-prices", width: 560)
        try await stage.write(Card { SettingsHotkeysSection(binder: binder) }, "hotkeys", width: 560)
        try await stage.write(SettingsPermissionsCard(notifications: .authorized, open: { _ in }), "permissions", width: 560)
        try await stage.write(CommandPaletteView(items: palette, onSelect: { _ in }, onDismiss: {}), "command-palette", width: 460)
        try await stage.write(SetupPassView(brand: .polestar, modelName: "Polestar 2", onSettingsChanged: { _ in },
                                            onComplete: { _ in }).frame(height: 650), "first-setup", width: 460)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_GUIDE_RENDERS"] != nil))
    func tripsReportsAndForecast() async throws {
        let stage = try Stage(label: "GuideTrips")
        defer { stage.window.close() }
        let now = Date()
        let history = HistoryWorkspace(database: stage.database, preferences: stage.preferences)
        for index in 0..<40 {
            let start = now.addingTimeInterval(-Double(index + 1) * 1.5 * 86_400)
            for step in 0..<2 {
                _ = stage.database.history.recordTelemetry(
                    vin: Self.vin, odometerKm: 28_000 - Double(index) * 26 + Double(step) * 18, tripManualKm: nil,
                    tripAutoKm: nil, avgConsumption: 17.5 + Double(index % 5), consumptionUnit: "kwh", ambientTempC: 8,
                    latitude: nil, longitude: nil, timestamp: start.addingTimeInterval(Double(step) * 1_500))
            }
        }
        for day in stride(from: 3, through: 57, by: 6) {
            let start = now.addingTimeInterval(-Double(day) * 86_400)
            _ = history.addManualChargingSession(
                vin: Self.vin, startedAt: start, endedAt: start.addingTimeInterval(3 * 3_600), locationName: nil,
                place: .home, energyKwh: 22, totalCost: 31, pricePerKwh: nil)
        }
        _ = history.addMaintenanceEntry(MaintenanceEntry(
            vin: Self.vin, date: now.addingTimeInterval(-9 * 86_400), odometerKm: 27_840, kind: .service,
            title: "Winter tyres fitted", notes: nil, cost: 890))
        let fleet = FleetSnapshot(cars: [CarSummary(vin: Self.vin, title: "Polestar 2", modelName: "Polestar 2")],
                                  configuredVINs: [Self.vin])
        let matches = [
            LogMatch(category: .charging, key: "a", date: now.addingTimeInterval(-86_400), detail: "42% → 80% · 29.6 kWh"),
            LogMatch(category: .trips, key: "b", date: now.addingTimeInterval(-90_000), detail: "18 km · 24 min")
        ]
        let visit = LoggedTrip(id: LoggedTrip.idPrefix + "guide", vin: Self.vin, startedAt: now.addingTimeInterval(-7_200),
                               endedAt: now.addingTimeInterval(-5_100), distanceKm: 32.4,
                               startOdometerKm: 28_018, endOdometerKm: 28_050.4)
        let places = TripDetails(startPlace: "Office", endPlace: "Harbour site", note: "Customer meeting")
        try #require(history.saveLoggedTrip(visit, details: places, purpose: .business))
        stage.preferences.mileageRatePerKm = 2.5
        try await stage.write(TripEntrySheet(request: .edit(visit.entry), history: history, vin: Self.vin, unit: .kilometers,
                                             details: places, purpose: .business, onChange: {}), "trip-entry", width: 420)
        try await stage.write(MileageLogSheet(history: history, preferences: stage.preferences, vin: Self.vin, months: [],
                                              trips: [visit.entry], month: nil, onChange: {}), "mileage-log", width: 460)
        try await stage.write(PeriodReportCard(history: history, state: stage.state, fleet: fleet), "period-report", width: 560)
        try await stage.write(ReportComparison(history: history, fleet: fleet, vin: Self.vin,
                                               period: ReportCadence.monthly.period(containing: now)), "report-comparison", width: 560)
        try await stage.write(LogSearchSheet(vin: Self.vin, truncated: false, loading: false, entries: matches,
                                             canOpenSession: true, openSession: { _ in }), "log-search", width: 520)

        let calendar = Calendar.current
        let midnight = calendar.startOfDay(for: now)
        let noon = midnight.addingTimeInterval(8 * 3_600)
        let points = (0..<48).map { hour in
            let sun = max(0, sin((Double(hour % 24) - 5) / 15 * .pi))
            return SolarForecastPoint(start: midnight.addingTimeInterval(Double(hour) * 3_600),
                                      wattsPerSquareMeter: sun * 620, tiltedWattsPerSquareMeter: sun * 780)
        }
        try await stage.write(SolarForecastLine(
            forecast: SolarForecast(points: points, fetchedAt: noon),
            place: .saved(id: "home", alias: "Home", latitude: 57.7, longitude: 11.9),
            array: SolarArray(kwp: 9.6, tiltDegrees: 30, azimuthDegrees: 0), chargerKw: 11, now: noon), "solar-forecast", width: 440)

        let snapshot = VehicleWidgetSnapshot(
            schemaVersion: 1, vin: Self.vin, name: "Polestar 2", batteryText: "72%", rangeText: "308 km",
            chargingKind: "charging", chargingText: "Charging · 7.3 kW", departureText: "07:30",
            fetchedAt: now.addingTimeInterval(-240), writtenAt: now, languageCode: "en")
        try await stage.write(VehicleWidgetEntryView(entry: .filled(snapshot, now: now))
            .frame(width: 329, height: 140), "widget", width: 361)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_GUIDE_RENDERS"] != nil))
    func chargerScheduleAndDemandPeaks() async throws {
        let stage = try Stage(label: "GuideCharger")
        defer { stage.window.close() }
        let transport = MockHomeAssistantTransport()
        transport.route("PUT", "/createtoken", .json(
            #"{"TokenInfo":{"Token":"TK","Created":"2026-11-18T10:36:29.7829322Z","ValidTo":"2036-11-18T10:36:29.7829323Z"}}"#))
        transport.route("GET", "/getaccountoverview", .json(
            #"{"Items":[{"ItemId":1762080000000,"ItemType":"Phase","Name":"House","TimeZone":"Europe/Stockholm"}]}"#))
        transport.route({ $0.url?.path == "/getlatestpackets" }) { _ in .json("[]") }
        transport.route("PUT", "/getphasedata", .json(Self.hourlyMeterJSON(endingAt: Date())))
        let model = HomeChargingModel(
            preferences: stage.preferences, database: stage.database,
            dependencies: HomeChargingModel.Dependencies(
                transport: transport, socketConnector: nil, now: { Date() },
                wait: { _ in try await Task.sleep(for: .seconds(3_600)) }, spotPrices: { _ in [] }, observesWake: false))
        model.start()
        defer { model.stop() }
        let meters = try await model.houseMeter.connect(credentials: DirectChargerCredentials(username: "owner@example.se", password: "render"))
        model.houseMeter.select(try #require(meters.first))
        stage.preferences.demandPlanCapKw = 8
        let zone = try #require(TimeZone(identifier: "Europe/Stockholm"))
        try await stage.write(SettingsDemandPeaksCard(model: model, preferences: stage.preferences), "demand-peaks", width: 560)
        try await stage.write(EaseeScheduleSheet(model: model, current: EaseeNightSchedule(
            startMinute: 23 * 60, stopMinute: 6 * 60, maximumAmps: 16, timeZone: zone)), "easee-night-hours", width: 420)
    }

    /// A meter whose register rises through ten days, with a few evening hours far above the rest.
    private static func hourlyMeterJSON(endingAt end: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(identifier: "Europe/Stockholm")
        formatter.dateFormat = "yyyy-MM-dd'T'HH:00:00"
        var register = 1_000.0
        let rows = (0..<240).reversed().map { back -> String in
            let kwh = back % 71 == 20 ? 7.4 : back % 47 == 11 ? 6.1 : 1.3
            register += kwh
            let stamp = formatter.string(from: end.addingTimeInterval(-Double(back) * 3_600))
            return #"{"ts":"\#(stamp)","data":{"hwi":\#(register),"hwo":0}}"#
        }
        return #"[{"dt":"x","data":[\#(rows.joined(separator: ","))]}]"#
    }

    @MainActor
    private struct Stage {
        let output: URL
        let window: NSWindow
        let scoped: ScopedPreferences
        let database = VehicleDatabase.inMemory()
        let state: VehicleState
        var preferences: PreferencesStore { scoped.store }
        var binder: PreferenceBinder { PreferenceBinder(preferences: scoped.store, notify: { _ in }, bump: {}) }

        init(label: String) throws {
            let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_GUIDE_RENDERS"])
            output = URL(fileURLWithPath: path, isDirectory: true)
            try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
            _ = NSApplication.shared
            window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
            window.isReleasedWhenClosed = false
            scoped = ScopedPreferences(label: label)
            var state = vehicle(vin: FeatureGuideRenderTests.vin, battery: 62, connection: .connected, target: 80)
            state.identity.modelName = "Polestar 2"
            state.energy.locations = [ChargeLocationSnapshot(
                id: "home", alias: "Home", latitude: 57.7, longitude: 11.9, ampLimit: 16, minimumSoc: 0,
                optimisedChargingEnabled: false, optimisedChargingMode: 0, kind: 2)]
            self.state = state
        }

        func write(_ content: some View, _ name: String, width: CGFloat) async throws {
            for dark in [false, true] {
                let appearance = try #require(NSAppearance(named: dark ? .darkAqua : .aqua))
                window.appearance = appearance
                let host = NSHostingView(rootView: content
                    .padding(16)
                    .frame(width: width)
                    .background(HisingenTheme.canvas)
                    .environment(\.preferencesStore, preferences)
                    .environment(\.colorScheme, dark ? .dark : .light)
                    .defaultAppStorage(preferences.d))
                var frame = NSRect.zero
                // Some cards load their rows after the first layout, so measure again once settled.
                for _ in 0..<2 {
                    frame = NSRect(origin: .zero, size: NSSize(width: width, height: max(host.fittingSize.height, 60)))
                    host.frame = frame
                    window.contentView = host
                    window.setContentSize(frame.size)
                    host.layoutSubtreeIfNeeded()
                    try await Task.sleep(for: .milliseconds(500))
                }
                #expect(host.fittingSize.width <= width + 0.5, "\(name) overflows its width")
                let bitmap = try #require(NSBitmapImageRep(
                    bitmapDataPlanes: nil, pixelsWide: Int(frame.width) * 2, pixelsHigh: Int(frame.height) * 2,
                    bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                    colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
                bitmap.size = frame.size
                appearance.performAsCurrentDrawingAppearance { host.cacheDisplay(in: frame, to: bitmap) }
                let data = try #require(bitmap.representation(using: .png, properties: [:]))
                try data.write(to: output.appendingPathComponent("\(name)-\(dark ? "dark" : "light").png"))
            }
        }
    }
}
