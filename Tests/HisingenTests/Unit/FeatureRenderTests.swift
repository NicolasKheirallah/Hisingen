import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Renders the weather-driven views with sample data so a changelog or document can show them.
/// Off unless `HISINGEN_FEATURE_RENDERS` names an output folder, the same arrangement as
/// `PanelInspectionTests`. Every figure is invented for the render: the position, the forecast,
/// the trips and the tyre pressures are fixtures, and the air-quality answer is seeded into the
/// in-memory cache so nothing is requested from the network.
@Suite(.serialized)
@MainActor
struct FeatureRenderTests {
    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func renderChargingCursorAndLongLabels() async throws {
        let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"])
        let output = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        _ = NSApplication.shared
        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }

        let base = Date(timeIntervalSince1970: 1_800_000_000)
        var points: [HistoryInsights.ChargingCurvePoint] = []
        for index in 0..<18 {
            let time = base.addingTimeInterval(Double(index * 180))
            points.append(.init(id: Int64(index), timestamp: time, soc: Double(40 + index),
                                powerKw: index == 5 ? nil : 7.2, voltageVolts: 230, currentAmps: 10.4))
        }
        let curve = SessionCurveCharts(curve: points, targetSoc: 80, averagePowerKw: 7.2,
                                       showsTenToEighty: false, chargerPower: [], chartHeight: 100,
                                       animationKey: "fixture")
            .frame(width: 360)
            .padding(16)
            .background(HisingenTheme.canvas)
        try await write(curve, named: "linked-curve", dark: false, window: window, output: output,
                        settle: .milliseconds(300))
        let scoped = ScopedPreferences(label: "LongLabels")
        for code in ["de", "fi"] {
            try L10n.withInterfaceLanguageOverride(code) {
                let setup = VStack(spacing: 12) {
                    SettingsNavigationBar(
                        selection: .constant(.tabsAndCards), searchText: .constant(""),
                        shortcuts: SettingsShortcuts(recent: [.general], results: [], open: { _ in }, clear: {})
                    )
                    SettingsDisplayCard(binder: PreferenceBinder(preferences: scoped.store, notify: { _ in }, bump: {}))
                }
                .environment(\.preferencesStore, scoped.store)
                .environment(\.dynamicTypeSize, .accessibility5)
                .padding(16)
                .frame(width: 460)
                .background(HisingenTheme.canvas)
                let host = NSHostingView(rootView: setup)
                let frame = NSRect(origin: .zero, size: host.fittingSize)
                host.frame = frame
                window.contentView = host
                window.setContentSize(frame.size)
                host.layoutSubtreeIfNeeded()
                let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: frame))
                host.cacheDisplay(in: frame, to: bitmap)
                let data = try #require(bitmap.representation(using: .png, properties: [:]))
                try data.write(to: output.appendingPathComponent("settings-\(code).png"))
            }
        }
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func renderReportComparison() async throws {
        let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"])
        let output = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        _ = NSApplication.shared
        let window = NSWindow(contentRect: .zero, styleMask: .titled, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }

        window.setFrameOrigin(NSPoint(x: -30000, y: -30000))
        window.makeKeyAndOrderFront(nil)
        let scoped = ScopedPreferences(label: "CompareReports")
        let database = VehicleDatabase.inMemory()
        let history = HistoryWorkspace(database: database, preferences: scoped.store)
        let vin = "YSMCOMPARETEST001"
        let fleet = FleetSnapshot(cars: [CarSummary(vin: vin, title: "Test", modelName: "Polestar 2")],
                                  configuredVINs: ["YSMCOMPARETEST002"])
        let start = Date(timeIntervalSince1970: 1_700_000_000)
        let period = ReportCadence.monthly.period(containing: start)
        seedTrips(into: database, vin: vin, now: start)
        _ = history.addManualChargingSession(
            vin: vin, startedAt: start, endedAt: start.addingTimeInterval(1800),
            locationName: nil, place: .publicCharging, energyKwh: 20, totalCost: 60, pricePerKwh: nil)
        for dark in [false, true] {
            scoped.store.privacyRedactionEnabled = dark
            let view = ReportComparison(history: history, fleet: fleet, vin: vin, period: period)
                .defaultAppStorage(scoped.store.d)
                .environment(\.preferencesStore, scoped.store)
                .environment(\.colorScheme, dark ? .dark : .light)
                .background(HisingenTheme.canvas)
            try await write(view, named: dark ? "comparison-private" : "comparison",
                            dark: dark, window: window, output: output, settle: .milliseconds(500))
            window.recalculateKeyViewLoop()
            let calendar = Calendar.current
            let first = ComparisonDates(from: period.start, through: period.end.addingTimeInterval(-1))
            let earlier = try #require(first.previous())
            let expected = [first.from, first.through, earlier.from, earlier.through].map { calendar.startOfDay(for: $0) }
            func focusDates(backwards: Bool) -> [Date] {
                var dates: [Date] = []
                for _ in 0..<24 {
                    if backwards { window.selectPreviousKeyView(nil) }
                    else { window.selectNextKeyView(nil) }
                    if let picker = window.firstResponder as? NSDatePicker {
                        dates.append(calendar.startOfDay(for: picker.dateValue))
                        if dates.count == 4 { break }
                    }
                }
                return dates
            }
            func lastDateField(in view: NSView) -> NSDatePicker? {
                if let picker = view as? NSDatePicker,
                   calendar.isDate(picker.dateValue, inSameDayAs: earlier.through) {
                    return picker
                }
                for child in view.subviews {
                    if let picker = lastDateField(in: child) { return picker }
                }
                return nil
            }
            let host = try #require(window.contentView)
            let anchor = try #require(lastDateField(in: host))
            try #require(window.makeFirstResponder(anchor))
            #expect(focusDates(backwards: false) == expected)
            #expect(focusDates(backwards: true) == [expected[2], expected[1], expected[0], expected[3]])
            func headingImage() throws -> Data {
                let area = NSRect(x: 18, y: host.isFlipped ? 46 : host.bounds.height - 70,
                                  width: 300, height: 24)
                let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: area))
                host.cacheDisplay(in: area, to: bitmap)
                return try #require(bitmap.representation(using: .png, properties: [:]))
            }
            let original = try headingImage()
            scoped.store.privacyRedactionEnabled.toggle()
            try await Task.sleep(for: .milliseconds(400))
            #expect(try headingImage() != original)
            let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: host.bounds))
            host.cacheDisplay(in: host.bounds, to: bitmap)
            let data = try #require(bitmap.representation(using: .png, properties: [:]))
            try data.write(to: output.appendingPathComponent(dark ? "revealed.png" : "hidden.png"))
        }
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func periodReportKeyboardRoundTrip() async throws {
        _ = NSApplication.shared
        let scoped = ScopedPreferences(label: "ReportKeyboard")
        let history = HistoryWorkspace(database: .inMemory(), preferences: scoped.store)
        let state = VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: 60),
            identity: VehicleIdentitySnapshot(availability: .unknown, modelName: "Polestar 2", vin: "YSMCOMPARETEST001"),
            freshness: SnapshotFreshness(fetchedAt: Date(), readingDates: [:]))
        let view = PeriodReportCard(history: history, state: state)
            .defaultAppStorage(scoped.store.d)
            .environment(\.preferencesStore, scoped.store)
            .frame(width: 520, height: 640)
        let window = NSWindow(contentViewController: NSHostingController(rootView: view))
        window.isReleasedWhenClosed = false
        defer {
            if let sheet = window.attachedSheet { window.endSheet(sheet) }
            window.close()
        }
        window.setFrameOrigin(NSPoint(x: -30000, y: -30000))
        window.makeKeyAndOrderFront(nil)
        try await Task.sleep(for: .milliseconds(500))
        let open = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero,
            modifierFlags: [.command, .option], timestamp: 0, windowNumber: window.windowNumber,
            context: nil, characters: "c", charactersIgnoringModifiers: "c", isARepeat: false, keyCode: 8))
        for _ in 0..<2 {
            #expect(window.performKeyEquivalent(with: open))
            try await Task.sleep(for: .milliseconds(750))
            let sheet = try #require(window.attachedSheet)
            let picker = try #require(sheet.firstResponder as? NSDatePicker)
            let first = ReportCadence.monthly.period(containing: Date()).start
            #expect(Calendar.current.isDate(picker.dateValue, inSameDayAs: first))
            let escape = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero,
                modifierFlags: [], timestamp: 0, windowNumber: sheet.windowNumber,
                context: nil, characters: "\u{1B}", charactersIgnoringModifiers: "\u{1B}", isARepeat: false, keyCode: 53))
            sheet.sendEvent(escape)
            try await Task.sleep(for: .milliseconds(750))
            #expect(window.attachedSheet == nil)
        }
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func logKeyboardSelectionAndPrivacy() async throws {
        _ = NSApplication.shared
        let scoped = ScopedPreferences(label: "SearchKeyboard")
        scoped.store.privacyRedactionEnabled = false
        var opened: [String] = []
        func search(energy: String) -> some View {
            LogSearchControl(vin: "TEST", truncated: false, loading: false, entries: { redacted in
                [LogMatch(category: .charging, key: "a", date: .distantPast,
                          detail: redacted ? "12 kWh" : "12 kWh Café"),
                 LogMatch(category: .charging, key: "b", date: .distantPast, detail: energy)]
            }, canOpenSession: true, openSession: { opened.append($0) })
                .environment(\.preferencesStore, scoped.store)
                .frame(width: 520, height: 640)
        }
        let host = NSHostingController(rootView: search(energy: "31 kWh"))
        let window = NSWindow(contentViewController: host)
        window.isReleasedWhenClosed = false
        defer {
            if let sheet = window.attachedSheet { window.endSheet(sheet) }
            window.close()
        }
        window.setFrameOrigin(NSPoint(x: -30000, y: -30000))
        window.makeKeyAndOrderFront(nil)
        try await Task.sleep(for: .milliseconds(500))
        let find = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero,
            modifierFlags: .command, timestamp: 0, windowNumber: window.windowNumber,
            context: nil, characters: "f", charactersIgnoringModifiers: "f", isARepeat: false, keyCode: 3))
        try #require(window.performKeyEquivalent(with: find))
        try await Task.sleep(for: .milliseconds(750))
        let sheet = try #require(window.attachedSheet)
        let enter = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero,
            modifierFlags: [], timestamp: 0, windowNumber: sheet.windowNumber,
            context: nil, characters: "\r", charactersIgnoringModifiers: "\r", isARepeat: false, keyCode: 36))
        let editor = try #require(sheet.firstResponder as? NSTextView)
        editor.insertText("Café", replacementRange: editor.selectedRange())
        try await Task.sleep(for: .milliseconds(250))
        #expect(editor.string == "Café")
        scoped.store.privacyRedactionEnabled = true
        try await Task.sleep(for: .milliseconds(350))
        let privateEditor = try #require(sheet.firstResponder as? NSTextView)
        #expect(privateEditor.string.isEmpty)
        host.rootView = search(energy: "25 kWh")
        try await Task.sleep(for: .milliseconds(350))
        for query in ["kWh", "Café", "31 kWh", "25 kWh"] {
            privateEditor.insertText(query, replacementRange: NSRange(location: 0, length: privateEditor.string.utf16.count))
            try await Task.sleep(for: .milliseconds(250))
            sheet.sendEvent(enter)
            try await Task.sleep(for: .milliseconds(400))
            if query != "25 kWh" {
                #expect(opened.isEmpty)
                #expect(window.attachedSheet === sheet)
            }
        }
        #expect(opened == ["b"])
        #expect(window.attachedSheet == nil)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func maintenanceConfirmation() async throws {
        _ = NSApplication.shared
        let scoped = ScopedPreferences(label: "MaintenanceConfirmation")
        let history = HistoryWorkspace(database: .inMemory(), preferences: scoped.store)
        let entry = MaintenanceEntry(vin: "TEST", date: Date(), odometerKm: nil,
                                     kind: .service, title: "Test", notes: nil, cost: 50)
        try #require(history.addMaintenanceEntry(entry) != nil)
        var removals = 0
        func control(_ vin: String) -> some View {
            MaintenanceDeleteButton(history: history, entry: entry, activeVIN: vin) { removals += 1 }
                .environment(\.preferencesStore, scoped.store)
                .frame(width: 440, height: 300)
        }
        let host = NSHostingController(rootView: control(entry.vin))
        let window = NSWindow(contentViewController: host)
        window.isReleasedWhenClosed = false
        defer {
            if let sheet = window.attachedSheet { window.endSheet(sheet) }
            window.close()
        }
        window.setFrameOrigin(NSPoint(x: -30000, y: -30000))
        window.makeKeyAndOrderFront(nil)
        try await Task.sleep(for: .milliseconds(500))
        func present() async throws {
            let point = NSPoint(x: host.view.bounds.midX, y: host.view.bounds.midY)
            for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
                let click = try #require(NSEvent.mouseEvent(with: type, location: point, modifierFlags: [],
                    timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber,
                    context: nil, eventNumber: 1, clickCount: 1, pressure: 1))
                window.sendEvent(click)
            }
            try await Task.sleep(for: .milliseconds(700))
            try #require(window.attachedSheet != nil)
        }
        func buttons(_ view: NSView) -> [NSButton] {
            if let button = view as? NSButton { return [button] }
            return view.subviews.flatMap { buttons($0) }
        }
        func choose(_ title: String) async throws {
            let root = try #require(window.attachedSheet?.contentView)
            let button = try #require(buttons(root).first { $0.title == title })
            button.performClick(nil)
            try await Task.sleep(for: .milliseconds(700))
        }

        try await present()
        try await choose(L10n.text("Cancel"))
        #expect(window.attachedSheet == nil)
        #expect(removals == 0)
        #expect(history.maintenanceEntries(for: entry.vin).map(\.id) == [entry.id])

        try await present()
        host.rootView = control("OTHER")
        try await Task.sleep(for: .milliseconds(700))
        try #require(window.attachedSheet == nil)
        #expect(removals == 0)
        #expect(history.maintenanceEntries(for: entry.vin).map(\.id) == [entry.id])
        host.rootView = control(entry.vin)
        try await Task.sleep(for: .milliseconds(300))

        try await present()
        try await choose(L10n.text("Delete"))
        #expect(window.attachedSheet == nil)
        #expect(removals == 1)
        #expect(history.maintenanceEntries(for: entry.vin).isEmpty)

        try await present()
        try await choose(L10n.text("Delete"))
        try await choose(L10n.text("OK"))
        #expect(removals == 1)
        #expect(window.attachedSheet == nil)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func renderSettingsControls() async throws {
        let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"])
        let output = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        _ = NSApplication.shared
        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }

        let scoped = ScopedPreferences(label: "SettingsControls")
        let store = scoped.store
        store.distanceUnit = .miles
        let binder = PreferenceBinder(preferences: store, notify: { _ in }, bump: {})
        for dark in [false, true] {
            let setup = SetupPassView(brand: dark ? .polestar : .volvo, modelName: dark ? nil : "EX30",
                                      onSettingsChanged: { _ in }, onComplete: { _ in })
                .environment(\.preferencesStore, store)
                .environment(\.colorScheme, dark ? .dark : .light)
                .frame(width: dark ? 316 : 424, height: 650)
                .background(HisingenTheme.canvas)
            try await write(setup, named: dark ? "setup-compact" : "setup-light",
                            dark: dark, window: window, output: output, settle: .milliseconds(500))
            let view = VStack(spacing: 12) {
                SettingsNavigationBar(
                    selection: .constant(.general), searchText: .constant(""),
                    shortcuts: SettingsShortcuts(recent: [.general], results: [], open: { _ in }, clear: {})
                )
                SettingsPermissionsCard(notifications: .denied, open: { _ in })
                SettingsDisplayCard(binder: binder)
            }
            .frame(width: dark ? 316 : 424)
            .padding(16)
            .background(HisingenTheme.canvas)
            .environment(\.preferencesStore, store)
            .environment(\.matchedSettingLabel, L10n.text("Temperature unit"))
            .environment(\.colorScheme, dark ? .dark : .light)
            .environment(\.dynamicTypeSize, dark ? .accessibility1 : .large)
            try await write(view, named: dark ? "settings-compact-dark" : "settings-light",
                            dark: dark, window: window, output: output, settle: .milliseconds(300))
            #expect(!store.hasExplicitTemperatureUnit)
            #expect(!store.hasExplicitPressureUnit)
            #expect(!store.hasExplicitEnergyConsumptionUnit)
        }
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func renderWeatherFeatures() async throws {
        let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"])
        let output = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)

        let suite = TestDefaults.suite("io.kheirallah.hisingen.tests.features.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let keychain = KeychainStore(service: suite)
        let preferences = PreferencesStore(defaults: defaults, keychain: keychain)
        preferences.activeBrand = .polestar
        preferences.features = FeatureSelection(
            enabled: preferences.features.enabled.union([.vehicleWeather, .tyreAndWarnings]))

        let database = VehicleDatabase.inMemory()
        let vin = "YSMTEST"
        let now = Date()
        seedTrips(into: database, vin: vin, now: now)
        let history = HistoryWorkspace(database: database, preferences: preferences)

        // Air quality is asked of the network in the app; here the cache already holds the answer.
        let position = (latitude: 57.7089, longitude: 11.9746)
        let airURL = try #require(OutdoorAirQualityClient.url(latitude: position.latitude, longitude: position.longitude))
        _ = await OutdoorAirQualityCache.shared.reading(for: airURL.absoluteString, now: now) {
            OutdoorAirQuality(europeanAQI: 32, particulateMatter25: 8.4)
        }

        // The next 07:30, so every scenario reads as the morning commute.
        let calendar = Calendar.current
        let departure = try #require(calendar.nextDate(
            after: now, matching: DateComponents(hour: 7, minute: 30), matchingPolicy: .nextTime))
        let hourStart = try #require(calendar.date(bySetting: .minute, value: 0, of: departure))
        let schedule = VehicleSchedule(
            kind: .departure, startHour: 7, startMinute: 30, endHour: nil, endMinute: nil,
            weekdays: VehicleWeekday.allCases, isActive: true)

        func state(currentCelsius: Double, condition: String, rangeKm: Int, humidity: Int,
                   forecast: HourlyTemperature, withPosition: Bool = false) -> VehicleState {
            var reading = vehicle(
                vin: vin, battery: 72, rangeKm: rangeKm, target: 90, odometerKm: 28_416,
                weather: VehicleWeather(
                    temperatureCelsius: currentCelsius, condition: condition,
                    apparentTemperatureCelsius: currentCelsius < 10 ? currentCelsius - 3 : currentCelsius,
                    relativeHumidity: humidity,
                    windSpeedKmh: 14, windGustsKmh: 22, precipitationMm: 0,
                    timestamp: now.addingTimeInterval(-600), hourlyTemperatures: [forecast]),
                location: withPosition
                    ? VehicleLocation(latitude: position.latitude, longitude: position.longitude) : nil,
                reportedBatteryCapacityKwh: 78, fetchedAt: now, reportedAt: now)
            reading.energy.schedules = [schedule]
            return reading
        }

        let scenarios: [(String, VehicleState)] = [
            ("weather-icy-roads", state(
                currentCelsius: 2, condition: "Overcast", rangeKm: 300, humidity: 94,
                forecast: HourlyTemperature(time: hourStart, temperatureCelsius: -1,
                                            precipitationMm: 0.4, weatherCode: 61))),
            ("weather-snow", state(
                currentCelsius: -1, condition: "Snow", rangeKm: 300, humidity: 92,
                forecast: HourlyTemperature(time: hourStart, temperatureCelsius: -4,
                                            precipitationMm: 0.6, snowfallCm: 0.8, weatherCode: 71))),
            ("weather-heat", state(
                currentCelsius: 24, condition: "Clear", rangeKm: 340, humidity: 40,
                forecast: HourlyTemperature(time: hourStart, temperatureCelsius: 31))),
            ("weather-range-and-air", state(
                currentCelsius: 5, condition: "Overcast", rangeKm: 300, humidity: 88,
                forecast: HourlyTemperature(time: hourStart, temperatureCelsius: -5), withPosition: true)),
        ]

        _ = NSApplication.shared
        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }

        for (name, scenario) in scenarios {
            for dark in [false, true] {
                // Trips and a position are only supplied where the shot is about the range line and
                // the air-quality row, so the other shots show their own advice line alone.
                let showsHistoryAndAir = name == "weather-range-and-air"
                let view = NowWeatherReadout(state: scenario)
                    .frame(width: 310)
                    .padding(16)
                    .background(Color(nsColor: .windowBackgroundColor))
                    .environment(\.preferencesStore, preferences)
                    .environment(\.historyWorkspace, showsHistoryAndAir ? history : nil)
                    .environment(\.colorScheme, dark ? .dark : .light)
                try await write(view, named: dark ? "\(name)-dark" : name, dark: dark,
                                window: window, output: output, settle: .milliseconds(1_200))
            }
        }

        let tyres = [
            TyrePressure(position: .frontLeft, kilopascals: 232, warning: .none, referenceKilopascals: 250),
            TyrePressure(position: .frontRight, kilopascals: 231, warning: .none, referenceKilopascals: 250),
            TyrePressure(position: .rearLeft, kilopascals: 238, warning: .none, referenceKilopascals: 250),
            TyrePressure(position: .rearRight, kilopascals: 239, warning: .none, referenceKilopascals: 250),
        ]
        for dark in [false, true] {
            let view = TireStatusCardView(tyres: tyres, model: nil, ambientCelsius: -10)
                .frame(width: 380)
                .padding(16)
                .background(Color(nsColor: .windowBackgroundColor))
                .environment(\.preferencesStore, preferences)
                .environment(\.colorScheme, dark ? .dark : .light)
            try await write(view, named: dark ? "tyres-cold-dark" : "tyres-cold", dark: dark,
                            window: window, output: output, settle: .milliseconds(300))
        }
    }

    /// Twenty electric trips on the line consumption = 20 - 0.5 x temperature, spread over -5 to
    /// 20 °C, so the car's own history can back a range estimate. Each trip is two telemetry rows
    /// ten minutes apart, days apart from the next trip.
    private func seedTrips(into database: VehicleDatabase, vin: String, now: Date) {
        for index in 0..<20 {
            let temperature = -5 + 25 * Double(index) / 19
            let consumption = 20 - 0.5 * temperature
            let start = now.addingTimeInterval(-Double(index + 1) * 2 * 86_400)
            let base = 20_000 + Double(index) * 24
            for step in 0..<2 {
                _ = database.history.recordTelemetry(
                    vin: vin, odometerKm: base + Double(step) * 12, tripManualKm: nil, tripAutoKm: nil,
                    avgConsumption: consumption, consumptionUnit: "kwh", ambientTempC: temperature,
                    latitude: nil, longitude: nil,
                    timestamp: start.addingTimeInterval(Double(step) * 600))
            }
        }
    }

    private func write<V: View>(_ view: V, named name: String, dark: Bool, window: NSWindow,
                                output: URL, settle: Duration) async throws {
        let appearance = try #require(NSAppearance(named: dark ? .darkAqua : .aqua))
        window.appearance = appearance
        let host = NSHostingView(rootView: view)
        let size = host.fittingSize
        let frame = NSRect(origin: .zero, size: size)
        host.frame = frame
        window.contentView = host
        window.setContentSize(size)
        host.layoutSubtreeIfNeeded()
        try await Task.sleep(for: settle)
        // The range line and the air-quality row arrive after the first layout.
        let settled = host.fittingSize
        let finalFrame = NSRect(origin: .zero, size: settled)
        host.frame = finalFrame
        window.setContentSize(settled)
        host.layoutSubtreeIfNeeded()
        try await Task.sleep(for: .milliseconds(150))
        let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: finalFrame))
        appearance.performAsCurrentDrawingAppearance { host.cacheDisplay(in: finalFrame, to: bitmap) }
        let data = try #require(bitmap.representation(using: .png, properties: [:]))
        try data.write(to: output.appendingPathComponent("\(name).png"))
    }
}
