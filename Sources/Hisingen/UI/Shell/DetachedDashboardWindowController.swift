import AppKit
import SwiftUI
@testable import HisingenSupport

/// Hosts the full Hisingen dashboard and Log/History tabs in a standalone, resizable macOS
/// window so readers can inspect charts, trips, and vehicle diagnostics alongside other apps
/// without keeping the menu bar popover pinned open.
@MainActor
final class DetachedDashboardWindowController: NSObject, NSWindowDelegate {
    private var window: NSWindow?
    private let onClose: () -> Void

    var isVisible: Bool { window?.isVisible == true }

    init(onClose: @escaping () -> Void = {}) {
        self.onClose = onClose
        super.init()
    }

    func show(rootView: AnyView, appearance: NSAppearance?) {
        if let existing = window {
            existing.appearance = appearance
            if let hosting = existing.contentViewController as? NSHostingController<AnyView> {
                hosting.rootView = rootView
            } else {
                existing.contentViewController = NSHostingController(rootView: rootView)
            }
            existing.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let newWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 560, height: 780),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        newWindow.title = L10n.text("Hisingen Dashboard")
        newWindow.minSize = NSSize(width: 420, height: 580)
        newWindow.isReleasedWhenClosed = false
        newWindow.appearance = appearance
        newWindow.setFrameAutosaveName("HisingenDetachedDashboardWindow")
        if newWindow.frame.origin == .zero {
            newWindow.center()
        }
        newWindow.contentViewController = NSHostingController(rootView: rootView)
        newWindow.delegate = self
        self.window = newWindow
        newWindow.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func updateAppearance(_ appearance: NSAppearance?) {
        window?.appearance = appearance
    }

    func close() {
        window?.close()
    }

    func windowWillClose(_ notification: Notification) {
        onClose()
    }
}
