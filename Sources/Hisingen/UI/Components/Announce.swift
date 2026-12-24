import AppKit
import SwiftUI

/// Tells VoiceOver something the reader did not move to. Silent while no window of the app is on
/// screen, because a closed panel keeps its views alive.
struct Announce: Sendable {
    var post: @MainActor @Sendable (String) -> Void = { text in
        guard NSApplication.shared.windows.contains(where: { $0.isVisible && $0.canBecomeKey }) else { return }
        AccessibilityNotification.Announcement(text).post()
    }

    @MainActor func callAsFunction(_ text: String) { post(text) }
}

extension EnvironmentValues {
    @Entry var announce = Announce()
}
