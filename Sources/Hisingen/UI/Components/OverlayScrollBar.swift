import AppKit
import SwiftUI

/// Draws the enclosing scroll view's bar over its content. With "Show scroll bars: Always" the bar
/// takes 17 pt of its own, so the right edge moved in on a tab that scrolls and out on one that fits.
private struct OverlayScrollBar: NSViewRepresentable {
    func makeNSView(context: Context) -> Probe { Probe() }
    func updateNSView(_ view: Probe, context: Context) { view.apply() }

    @MainActor
    final class Probe: NSView {
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            NotificationCenter.default.removeObserver(self)
            guard window != nil else { return }
            NotificationCenter.default.addObserver(
                self, selector: #selector(preferenceChanged),
                name: NSScroller.preferredScrollerStyleDidChangeNotification, object: nil)
            apply()
        }

        func apply() { enclosingScrollView?.scrollerStyle = .overlay }

        /// The scroll view answers the same notification, so this one goes last.
        @objc private func preferenceChanged() {
            Task { @MainActor [weak self] in self?.apply() }
        }
    }
}

extension View {
    /// Goes on the content inside a panel's scroll view.
    func overlaysScrollBar() -> some View { background(OverlayScrollBar()) }
}
