import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.serialized)
@MainActor
struct SettingsScrollTests {
    private func pageOffset(opening page: SettingsDestination) async throws -> CGFloat {
        let scoped = ScopedPreferences(label: "SettingsScroll")
        // Price alerts exist only where prices do, and a new store takes the country from the Mac's region.
        scoped.store.marketCountry = .sweden
        let database = VehicleDatabase.inMemory()
        let view = SettingsView(
            notificationPermission: .denied, state: nil, fleet: FleetSnapshot(), database: database,
            imageCache: CarImageCache(database: database), showsHeaderBar: false,
            onSettingsChanged: { _ in }, onSignOut: { _ in },
            accountConnection: AccountConnectionModel(preferences: scoped.store, keychain: scoped.keychain, builtinCredentials: .init()),
            request: SettingsPageRequest(page: page))
            .environment(\.preferencesStore, scoped.store)
            .environment(\.homeCharging, HomeChargingModel(preferences: scoped.store, database: database))
            .defaultAppStorage(scoped.defaults)
        let frame = NSRect(x: 0, y: 0, width: 1_020, height: 640)
        let window = NSWindow(contentRect: frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        let host = NSHostingView(rootView: view)
        window.contentView = host
        host.frame = frame
        host.layoutSubtreeIfNeeded()
        // The scroll runs in a task, which a nested run loop would hold back.
        try await Task.sleep(for: .milliseconds(600))
        host.layoutSubtreeIfNeeded()
        // The page is the widest of the scroll views; the sidebar is the other.
        let page = try #require(scrollViews(in: host).max { $0.frame.width < $1.frame.width })
        return page.contentView.bounds.minY + page.contentInsets.top
    }

    private func scrollViews(in view: NSView) -> [NSScrollView] {
        ((view as? NSScrollView).map { [$0] } ?? []) + view.subviews.flatMap(scrollViews(in:))
    }

    @Test(arguments: [SettingsDestination.vehicleData, .notifications, .electricity])
    func theFirstCardOpensWithThePageNameInView(_ page: SettingsDestination) async throws {
        #expect(try await pageOffset(opening: page) < 1)
    }

    @Test func aLaterCardIsScrolledTo() async throws {
        #expect(try await pageOffset(opening: .plannerAlerts) > 100)
    }
}
