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
    private static let frameName = "HisingenDetachedDashboardWindow"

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
        newWindow.minSize = NSSize(width: PanelLayout.minimumWidth, height: 580)
        newWindow.isReleasedWhenClosed = false
        newWindow.appearance = appearance
        // Setting the content resizes the window, so the saved frame is applied after it.
        let hosting = NSHostingController(rootView: rootView)
        // The reader sizes this window; the content only says how small it may get.
        hosting.sizingOptions = [.minSize]
        newWindow.contentViewController = hosting
        if !newWindow.setFrameUsingName(Self.frameName) {
            newWindow.setContentSize(NSSize(width: 560, height: 780))
            newWindow.center()
        }
        newWindow.setFrameAutosaveName(Self.frameName)
        newWindow.delegate = self
        self.window = newWindow
        newWindow.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func updateAppearance(_ appearance: NSAppearance?) {
        window?.appearance = appearance
    }

    func owns(_ candidate: NSWindow?) -> Bool { candidate != nil && candidate === window }

    func close() {
        window?.close()
    }

    /// A closed window that keeps its content keeps running it: SwiftUI cancels a view's tasks and
    /// timers only when the view goes away. The next `show` builds a new window.
    func windowWillClose(_ notification: Notification) {
        if let closing = window {
            closing.saveFrame(usingName: Self.frameName)
            closing.setFrameAutosaveName("")
            closing.delegate = nil
            closing.contentViewController = nil
            window = nil
            // AppKit is still inside `close()`, so the window has to outlive this callback.
            DispatchQueue.main.async { withExtendedLifetime(closing) {} }
        }
        onClose()
    }
}
