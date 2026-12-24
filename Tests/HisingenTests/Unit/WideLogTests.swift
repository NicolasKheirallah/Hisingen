import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.serialized)
@MainActor
struct WideLogTests {
    @Test func twoColumnsNeedRoomForTheTextSize() {
        #expect(!LogColumns.fits(PanelLayout.maximumWidth, textScale: 1))
        #expect(!LogColumns.fits(919, textScale: 1))
        #expect(LogColumns.fits(920, textScale: 1))
        #expect(!LogColumns.fits(1_000, textScale: 1.2))
        #expect(LogColumns.fits(1_104, textScale: 1.2))
    }

    @Test func cardsGoToTheShorterColumnInReadingOrder() {
        #expect(LogColumns.balanced([]).leading.isEmpty)
        #expect(LogColumns.balanced([4]).trailing.isEmpty)
        let columns = LogColumns.balanced([12, 4, 4, 4, 1, 4])
        #expect(columns.leading == [0, 4])
        #expect(columns.trailing == [1, 2, 3, 5])
        #expect(Set(columns.leading + columns.trailing) == Set(0..<6))
    }

    /// The long period report stands beside the short cards, not under them.
    @Test func reportsFillBothColumns() {
        let cards = ["month", "limits", "reports", "monthly-mileage", "year-review"]
        let columns = LogColumns.balanced(cards.map(LogColumns.weight))
        #expect(columns.leading.map { cards[$0] } == ["month", "monthly-mileage", "year-review"])
        #expect(columns.trailing.map { cards[$0] } == ["limits", "reports"])
    }

    private func panel(_ scoped: ScopedPreferences, database: VehicleDatabase, detached: Bool) -> PanelModel {
        let state = vehicle(vin: "YSMTEST", battery: 72, brand: .polestar, odometerKm: 28_416, fetchedAt: Date(), reportedAt: Date())
        return PanelModel(
            display: PanelDisplay(state: state, error: nil, signInRequired: false, activeVin: "YSMTEST", fleet: FleetSnapshot(),
                                  remoteCommandInProgress: false, commandBrand: .polestar, checkingForUpdates: false,
                                  notificationPermission: .authorized, setupMode: false),
            actions: PanelActions(
                onRefresh: {}, onSettings: {}, onClose: {}, onCheckForUpdates: {}, onOpenUpdate: {},
                onRemoteCommand: { _ in }, onSelectCar: { _ in }, onDismissCommandReceipt: { _ in },
                onSettingsChanged: { _ in }, onSignOut: { _ in },
                onTestConnection: { _ in ConnectionCheck(success: false, message: "Fixture", failureKind: nil) }, onCompleteSetup: {}),
            history: HistoryWorkspace(database: database, preferences: scoped.store),
            accountConnection: AccountConnectionModel(preferences: scoped.store, keychain: scoped.keychain, builtinCredentials: .init()),
            reverseGeocoder: ReverseGeocoder(), imageCache: CarImageCache(database: database), isDetached: detached)
    }

    private func root(_ model: PanelModel, _ scoped: ScopedPreferences, tab: TabRef, dark: Bool = false) -> some View {
        HisingenContentView(panel: model, selectedTab: .constant(tab))
            .environment(\.preferencesStore, scoped.store)
            .environment(\.colorScheme, dark ? .dark : .light)
            .defaultAppStorage(scoped.store.d)
    }

    /// The panel keeps its own size whatever it is hosted in; the dashboard fills its window.
    @Test func onlyTheDashboardWindowGrowsWithItsWindow() throws {
        _ = NSApplication.shared
        let scoped = ScopedPreferences(label: "WideLog")
        scoped.store.hasSeenFirstLaunchWelcome = true
        scoped.store.panelSize = .compact
        let layout = PanelLayout.resolve(from: scoped.store)
        for detached in [false, true] {
            let model = panel(scoped, database: .inMemory(), detached: detached)
            let controller = NSHostingController(rootView: root(model, scoped, tab: .history))
            let offered = CGSize(width: 1_240, height: 860)
            let size = controller.sizeThatFits(in: offered)
            #expect(size.width == (detached ? offered.width : layout.width))
            #expect(controller.sizeThatFits(in: CGSize(width: 200, height: 200)).width == layout.width)
        }
    }

    /// The real window with the real page: it follows the reader's size and keeps the panel's width as its least.
    @Test func theDashboardWindowKeepsTheSizeItIsGiven() async throws {
        _ = NSApplication.shared
        let name = "HisingenDetachedDashboardWindow"
        NSWindow.removeFrame(usingName: name)
        defer { NSWindow.removeFrame(usingName: name) }
        let scoped = ScopedPreferences(label: "WideLogWindow")
        scoped.store.hasSeenFirstLaunchWelcome = true
        scoped.store.panelSize = .compact
        let controller = DetachedDashboardWindowController()
        defer { controller.close() }
        controller.show(rootView: AnyView(root(panel(scoped, database: .inMemory(), detached: true), scoped, tab: .history)), appearance: nil)
        let window = try #require(NSApplication.shared.windows.first { $0.frameAutosaveName == name })
        // Low enough for any screen: AppKit shortens a titled window that does not fit.
        let height = 600.0
        for width in [1_100.0, 620.0] {
            window.setContentSize(NSSize(width: width, height: height))
            try await Task.sleep(for: .milliseconds(300))
            window.layoutIfNeeded()
            #expect(window.contentView?.frame.size == NSSize(width: width, height: height))
        }
        #expect(window.contentMinSize.width >= PanelLayout.minimumWidth || window.minSize.width >= PanelLayout.minimumWidth)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func renderWideWindow() async throws {
        let output = URL(fileURLWithPath: try #require(ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"]), isDirectory: true)
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        _ = NSApplication.shared
        let scoped = ScopedPreferences(label: "WideLogRender")
        scoped.store.hasSeenFirstLaunchWelcome = true
        let database = VehicleDatabase.inMemory()
        _ = try FeatureRenderTests().seedChartViews(database, vin: "YSMTEST", now: Date())
        let window = NSWindow(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        let shots: [(String, TabRef, LogPage, CGFloat, Bool)] = [
            ("timeline", .history, .timeline, 1_240, false), ("timeline", .history, .timeline, 1_240, true),
            ("trends", .history, .trends, 1_240, false), ("trends", .history, .trends, 1_240, true),
            ("reports", .history, .reports, 1_240, false), ("trends-below", .history, .trends, 880, false),
            ("trends-wider", .history, .trends, 1_700, false),
            ("now", .vehicle, .timeline, 1_240, false), ("settings", .settings, .timeline, 1_240, false)
        ]
        for (name, tab, page, width, dark) in shots {
            scoped.store.logPage = page.rawValue
            let appearance = try #require(NSAppearance(named: dark ? .darkAqua : .aqua))
            window.appearance = appearance
            let host = NSHostingView(rootView: root(panel(scoped, database: database, detached: true), scoped, tab: tab, dark: dark))
            host.sizingOptions = []
            let frame = NSRect(x: 0, y: 0, width: width, height: 1_300)
            window.contentView = host
            window.setContentSize(frame.size)
            host.frame = frame
            host.layoutSubtreeIfNeeded()
            try await Task.sleep(for: .seconds(2))
            host.layoutSubtreeIfNeeded()
            let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: frame))
            appearance.performAsCurrentDrawingAppearance { host.cacheDisplay(in: frame, to: bitmap) }
            let png = try #require(bitmap.representation(using: .png, properties: [:]))
            try png.write(to: output.appendingPathComponent("wide-\(name)-\(Int(width))-\(dark ? "dark" : "light").png"))
        }
    }
}
