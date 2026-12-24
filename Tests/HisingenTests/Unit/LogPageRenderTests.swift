import AppKit
import Foundation
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

extension FeatureRenderTests {
    /// Each page of Log with a full month behind it, and what a new or a petrol car sees.
    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func renderLogPages() async throws {
        let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"])
        let output = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        _ = NSApplication.shared
        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        let scoped = ScopedPreferences(label: "LogPages")
        let database = VehicleDatabase.inMemory()
        let vin = "YSMTEST"
        let now = Date()
        let session = try seedChartViews(database, vin: vin, now: now)
        for day in 1..<5 {
            let leaves = Calendar.current.startOfDay(for: now).addingTimeInterval(-Double(day) * 86_400 + 12 * 3_600)
            _ = database.history.saveLoggedTrip(
                LoggedTrip(id: "route-\(day)", vin: vin, startedAt: leaves, endedAt: leaves.addingTimeInterval(1_300), distanceKm: 18.4,
                           averageConsumption: 17.5 + Double(day), startLatitude: 57.70, startLongitude: 11.97,
                           endLatitude: 57.78, endLongitude: 12.05), details: TripDetails(), purpose: nil)
        }
        for minute in 0..<3 {
            _ = database.history.recordCommandAudit(vin: vin, command: "start-climate", status: "failed", durationMs: 900,
                                                    error: "The vehicle did not answer.", timestamp: now.addingTimeInterval(-Double(minute) * 60 - 4_000))
        }
        _ = database.history.recordCommandAudit(vin: vin, command: "lock", status: "confirmed", timestamp: now.addingTimeInterval(-90_000))
        _ = database.history.recordSoftwareVersion(vin: vin, version: "3.4", timestamp: now.addingTimeInterval(-25 * 86_400))
        _ = database.history.recordSoftwareVersion(vin: vin, version: "3.5", timestamp: now.addingTimeInterval(-10 * 86_400))
        var settings = LogSettings()
        settings.monthlyBudget = 600
        settings.petrolPricePerLitre = 18.5
        settings.petrolLitresPer100Km = 7
        settings.lease = LeaseTerms(startDate: now.addingTimeInterval(-300 * 86_400), endDate: now.addingTimeInterval(800 * 86_400),
                                    allowedKm: 45_000, startOdometerKm: 10, excessPricePerKm: 1.5)
        settings.chargingPlans = [PublicChargingPlan(network: "Highway", pricePerKwh: 4, regularPricePerKwh: 6.2, monthlyFee: 120)]
        settings.places = [NamedPlace(name: "Home", latitude: 57.70, longitude: 11.97)]
        scoped.store.setLogSettings(settings, for: vin)

        func page(_ page: LogPage?, _ name: String, width: CGFloat = 573, dark: Bool, database: VehicleDatabase,
                  powertrain: PowertrainType = .bev, session: String? = nil, scrolls: Bool = false) async throws {
            // The Log restores the last opened session, which belongs only on the pages that ask for one.
            scoped.store.setSelectedHistorySession(session, for: vin)
            let log = HistoryDashboardView(
                state: vehicle(vin: vin, battery: 72, powertrain: powertrain), history: HistoryWorkspace(database: database, preferences: scoped.store),
                initialSection: nil, initialChargingSessionID: session, startPage: page)
                .frame(width: width)
            // Sections load lazily, so the page with an opened session is drawn the way the panel shows it.
            let shown = Group { if scrolls { ScrollView { log }.frame(width: width, height: 1_100) } else { log } }
                .background(HisingenTheme.canvas)
                .defaultAppStorage(scoped.store.d)
                .environment(\.preferencesStore, scoped.store)
                .environment(\.colorScheme, dark ? .dark : .light)
            try await write(shown, named: "page-\(name)-\(dark ? "dark" : "light")", dark: dark, window: window, output: output, settle: .seconds(3))
        }
        for (each, name) in [(LogPage.timeline, "timeline"), (.trends, "trends"), (.reports, "reports")] {
            try await page(each, name, dark: false, database: database)
            try await page(each, name, dark: true, database: database)
            try await page(each, "\(name)-narrow", width: 460, dark: false, database: database)
        }
        try await page(.timeline, "session", dark: false, database: database, session: session)
        try await page(.timeline, "hybrid", dark: false, database: database, powertrain: .phev)
        try await page(.timeline, "hybrid-session", dark: false, database: database, powertrain: .phev, session: session, scrolls: true)
        try await page(.timeline, "timeline-scrolled", dark: false, database: database, scrolls: true)
        for (each, name) in [(LogPage.timeline, "timeline"), (.trends, "trends"), (.reports, "reports")] {
            try await page(each, "empty-\(name)", dark: false, database: .inMemory())
        }
        let sheet = HStack(alignment: .top, spacing: 24) {
            LogSetupSheet(settings: settings, places: settings.places, preferences: scoped.store, odometerKm: 14_000, showsElectric: true) { _ in }
            LogExportSheet(periodTitle: "30 days", unavailable: { _, _ in nil }, items: LogExportItem.allCases) { _, _, _ in }
        }
        .environment(\.preferencesStore, scoped.store).environment(\.colorScheme, .light)
        try await write(sheet, named: "sheets", dark: false, window: window, output: output, settle: .milliseconds(400))
    }
}
