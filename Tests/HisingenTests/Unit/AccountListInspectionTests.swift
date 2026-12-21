import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Renders the account list in Settings, light and dark. Off unless `HISINGEN_PANEL_RENDERS`
/// names an output folder:
///
///     HISINGEN_PANEL_RENDERS=/tmp/hisingen-accounts sh Scripts/test.sh --filter AccountListInspectionTests
@Suite(.serialized)
@MainActor
struct AccountListInspectionTests {
    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_PANEL_RENDERS"] != nil))
    func accountList() async throws {
        let output = URL(fileURLWithPath: try #require(ProcessInfo.processInfo.environment["HISINGEN_PANEL_RENDERS"]))
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        let scoped = ScopedPreferences(label: "account-list-render")
        let store = scoped.store.accountStore
        for address in ["first@example.invalid", "a.rather.long.address.for.one.account@example.invalid", "active@example.invalid"] {
            if !store.accounts.isEmpty { _ = try store.addAccount(brand: .polestar, label: "") }
            scoped.store.email = address
            store.commitActiveAccount(for: .polestar)
        }
        #expect(store.accounts.count == 3)

        let window = NSWindow(contentRect: .zero, styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        for dark in [false, true] {
            window.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
            let host = NSHostingView(rootView: SettingsAccountList(onSettingsChanged: { _ in })
                .padding(16).frame(width: 420).background(HisingenTheme.canvas)
                .environment(\.preferencesStore, scoped.store)
                .environment(\.colorScheme, dark ? .dark : .light)
                .defaultAppStorage(scoped.defaults))
            let frame = NSRect(origin: .zero, size: NSSize(width: 420, height: host.fittingSize.height))
            host.frame = frame
            window.contentView = host
            window.setContentSize(frame.size)
            host.layoutSubtreeIfNeeded()
            try await Task.sleep(for: .milliseconds(250))
            let bitmap = try #require(host.bitmapImageRepForCachingDisplay(in: frame))
            host.cacheDisplay(in: frame, to: bitmap)
            let png = try #require(bitmap.representation(using: .png, properties: [:]))
            try png.write(to: output.appendingPathComponent("accounts-\(dark ? "dark" : "light").png"))
        }
    }
}
