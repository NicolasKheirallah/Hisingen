import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Draws whole tabs at the narrowest panel width in the languages with the longest words. Asserts that
/// a tab needs no more than the panel's width in any of them; the pictures are for reading.
@Suite(.serialized)
@MainActor
struct PanelLanguageTests {
    nonisolated static let languages = ["en", "de", "fi", "fr", "nl", "pl", "sv"]

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_PANEL_RENDERS"] != nil), arguments: languages)
    func tabsFitTheNarrowPanel(language: String) throws {
        let output = URL(fileURLWithPath: try #require(ProcessInfo.processInfo.environment["HISINGEN_PANEL_RENDERS"]), isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        let scoped = ScopedPreferences(label: "PanelLanguage-\(language)")
        let preferences = scoped.store
        preferences.hasSeenFirstLaunchWelcome = true
        preferences.activeBrand = .polestar
        preferences.panelSize = .compact
        preferences.features = FeatureSelection(enabled: preferences.features.enabled.union(AppFeature.remoteFeatures))
        preferences.nowQuickControls = NowQuickControl.allCases
        let now = Date()
        var state = vehicle(vin: "YSMTEST", battery: 72, rangeKm: 308, state: .charging, connection: .connected,
                            powerWatts: 7_200, currentAmps: 16, target: 90, estimatedTimeToFullMinutes: 90, brand: .polestar,
                            odometerKm: 28_416, exteriorStatus: ExteriorSnapshot(openings: [], isLocked: true, alarmTriggered: false),
                            airQuality: VehicleAirQuality(cleaningState: .off), reportedBatteryCapacityKwh: 78,
                            fetchedAt: now, reportedAt: now)
        state.energy.currentLimitAmps = 16
        state.energy.schedules = [VehicleSchedule(kind: .globalCharging, startHour: 22, startMinute: 0, endHour: 6, endMinute: 0, isActive: true)]
        state.climateTimers = [VehicleSchedule(kind: .climate, startHour: 7, startMinute: 30, endHour: nil, endMinute: nil,
                                               weekdays: [.monday, .friday], isActive: true)]
        state.freshness.readingDates = [.battery: now, .range: now, .locks: now, .charging: now, .airQuality: now]

        let database = VehicleDatabase.inMemory()
        let cache = CarImageCache(database: database)
        let context = PanelModel(
            display: PanelDisplay(state: state, error: nil, signInRequired: false, activeVin: "YSMTEST", fleet: FleetSnapshot(),
                                  remoteCommandInProgress: false, commandBrand: .polestar, checkingForUpdates: false,
                                  notificationPermission: .authorized, setupMode: false),
            actions: PanelActions(
                onRefresh: {}, onSettings: {}, onClose: {}, onCheckForUpdates: {}, onOpenUpdate: {},
                onRemoteCommand: { _ in }, onSelectCar: { _ in }, onDismissCommandReceipt: { _ in },
                onSettingsChanged: { _ in }, onSignOut: { _ in },
                onTestConnection: { _ in ConnectionCheck(success: false, message: "Fixture", failureKind: nil) }, onCompleteSetup: {}),
            history: HistoryWorkspace(database: database, preferences: preferences),
            accountConnection: AccountConnectionModel(preferences: preferences, keychain: scoped.keychain, builtinCredentials: .init()),
            reverseGeocoder: ReverseGeocoder(), imageCache: cache)

        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: .aqua)
        defer { window.close() }
        let width = PanelSize.compact.width
        for (name, tab) in [("now", TabRef.vehicle), ("plan", .controls), ("car", .info)] {
            let view = HisingenContentView(panel: context, selectedTab: .constant(tab))
                .environment(\.preferencesStore, preferences)
                .environment(\.colorScheme, .light)
                .defaultAppStorage(preferences.d)
            // The language override lives on the thread, so nothing in here may suspend.
            try L10n.withInterfaceLanguageOverride(language) {
                let frame = NSRect(x: 0, y: 0, width: width, height: 540)
                let host = NSHostingView(rootView: view)
                window.contentView = host
                window.setContentSize(frame.size)
                host.frame = frame
                host.layoutSubtreeIfNeeded()
                RunLoop.main.run(until: Date().addingTimeInterval(0.4))
                host.layoutSubtreeIfNeeded()
                let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: frame))
                host.cacheDisplay(in: frame, to: bitmap)
                let png = try #require(bitmap.representation(using: .png, properties: [:]))
                try png.write(to: output.appendingPathComponent("lang-\(language)-\(name).png"))
                for scroll in Self.scrollViews(in: host) where scroll.frame.width > width / 2 {
                    // The panel shows one screen; the document holds the whole tab.
                    if let document = scroll.documentView, let whole = document.bitmapImageRepForCachingDisplay(in: document.bounds) {
                        NSGraphicsContext.saveGraphicsState()
                        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: whole)
                        NSColor.white.setFill()
                        document.bounds.fill()
                        NSGraphicsContext.restoreGraphicsState()
                        document.cacheDisplay(in: document.bounds, to: whole)
                        try whole.representation(using: .png, properties: [:])?
                            .write(to: output.appendingPathComponent("lang-\(language)-\(name)-whole.png"))
                    }
                    let content = scroll.documentView?.frame.width ?? 0
                    #expect(content <= scroll.contentView.bounds.width + 1, "\(name) is wider than the panel in \(language)")
                }
            }
        }
    }

    /// Three cards stand side by side at the narrowest width. A word wider than its line is broken
    /// anywhere, as German "Strombegrenzung" was, so every word of every card name has to fit.
    @Test(arguments: ["da", "de", "en", "es", "fi", "fr", "it", "ko", "nb", "nl", "nn", "pl", "pt", "sv", "zh"])
    func controlCardNamesAreNotBrokenInsideAWord(language: String) throws {
        let preferences = ScopedPreferences(label: "PanelLanguageWords").store
        let margins = 2 * (HisingenTheme.sectionSpacing + HisingenTheme.cardPadding)
        let line = ControlCardMetrics.nameWidth(row: PanelSize.compact.width - margins, columns: 3)
        let size = HisingenTheme.renderedTextSize(HisingenTheme.TypeTier.label.baseSize,
                                                  density: preferences.contentDensity, textSize: preferences.textSize)
        let font = try #require(NSFont(name: "HelveticaNeue", size: size))
        for control in NowQuickControl.allCases {
            let name = L10n.withInterfaceLanguageOverride(language) { control.title }
            for word in name.split(separator: " ") {
                let width = (String(word) as NSString).size(withAttributes: [.font: font]).width
                #expect(width <= line, "\(word) (\(language)) needs \(Int(width)) pt of \(Int(line))")
            }
        }
    }

    private static func scrollViews(in view: NSView) -> [NSScrollView] {
        (view as? NSScrollView).map { [$0] } ?? view.subviews.flatMap(scrollViews(in:))
    }
}
