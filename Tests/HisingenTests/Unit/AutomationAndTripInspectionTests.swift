import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Renders the planner rules, condition triggers, phone alerts, automatic backup and trip sheets in
/// light and dark. Off unless `HISINGEN_PANEL_RENDERS` names an output folder.
@Suite(.serialized)
@MainActor
struct AutomationAndTripInspectionTests {
    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_PANEL_RENDERS"] != nil))
    func render() async throws {
        let path = try #require(ProcessInfo.processInfo.environment["HISINGEN_PANEL_RENDERS"])
        let output = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        _ = NSApplication.shared
        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }

        let scoped = ScopedPreferences(label: "AutomationRenders")
        let preferences = scoped.store
        preferences.plannerReadyByMinute = 7 * 60
        preferences.plannerMinimumPercentage = 30
        preferences.plannerSplitsWindows = true
        preferences.phoneAlertsEnabled = true
        preferences.conditionTriggers = [
            ConditionTrigger(event: .batteryBelow, batteryPercent: 30, command: .lock),
            ConditionTrigger(event: .pluggedIn, batteryPercent: 30, command: .lock)
        ]
        AutomaticBackup.setFolder(FileManager.default.temporaryDirectory, in: preferences.d)
        let binder = PreferenceBinder(preferences: preferences, notify: { _ in }, bump: {})
        let database = VehicleDatabase.inMemory()
        let history = HistoryWorkspace(database: database, preferences: preferences)
        var state = vehicle(vin: "YSMTEST", battery: 62, connection: .connected, target: 80)
        state.identity.modelName = "Polestar 2"
        let fleet = FleetSnapshot(configuredVINs: ["YSMTEST"], activeState: state)

        let views: [(String, CGFloat, AnyView)] = [
            ("planner-rules", 560, AnyView(Card { PlannerRulesRows(binder: binder) })),
            ("condition-triggers", 560, AnyView(ConditionTriggersCard(binder: binder, fleet: fleet))),
            ("phone-alerts", 560, AnyView(Card { PhoneAlertRows(binder: binder) })),
            ("automatic-backup", 560, AnyView(AutomaticBackupCard(database: database, defaults: preferences.d))),
            ("trip-entry", 420, AnyView(TripEntrySheet(
                request: .add, history: history, vin: "YSMTEST", unit: .kilometers, details: TripDetails(),
                purpose: .business, onChange: {}))),
            ("mileage-log", 460, AnyView(MileageLogSheet(
                history: history, preferences: preferences, vin: "YSMTEST", months: [], trips: [], month: nil, onChange: {})))
        ]
        for (name, width, content) in views {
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
                let size = host.fittingSize
                let frame = NSRect(origin: .zero, size: NSSize(width: width, height: max(size.height, 60)))
                host.frame = frame
                window.contentView = host
                window.setContentSize(frame.size)
                host.layoutSubtreeIfNeeded()
                try await Task.sleep(for: .milliseconds(250))
                host.layoutSubtreeIfNeeded()
                let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: frame))
                appearance.performAsCurrentDrawingAppearance { host.cacheDisplay(in: frame, to: bitmap) }
                let data = try #require(bitmap.representation(using: .png, properties: [:]))
                try data.write(to: output.appendingPathComponent("new-\(name)-\(dark ? "dark" : "light").png"))
                #expect(size.width <= width + 0.5, "\(name) overflows its width")
            }
        }
    }
}
