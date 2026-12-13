import AppKit
import ApplicationServices
import EventKit
import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsPermissionsCard: View {
    let notifications: NotificationPermission
    let open: (SettingsDestination) -> Void
    @State private var calendar = EKEventStore.authorizationStatus(for: .event)
    @State private var trusted = AXIsProcessTrusted()
    @State private var failedPane: String?

    static func calendarStatus(_ status: EKAuthorizationStatus) -> String {
        switch status {
        case .fullAccess: L10n.text("Granted")
        case .notDetermined: L10n.text("Not requested")
        case .writeOnly: L10n.text("Write only")
        case .restricted: L10n.text("Restricted")
        case .denied: L10n.text("Not granted")
        @unknown default: L10n.text("Unknown")
        }
    }

    private var notificationStatus: String {
        switch notifications {
        case .authorized: L10n.text("Granted")
        case .denied: L10n.text("Not granted")
        case .notDetermined: L10n.text("Not requested")
        }
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 12) {
                CardHeader(symbol: "lock.shield", title: L10n.text("System permissions"), color: HisingenTheme.semanticActive)
                row(L10n.text("Notifications"), status: notificationStatus) {
                    if notifications == .notDetermined {
                        open(.notifications)
                    } else {
                        showPane("com.apple.preference.notifications", title: L10n.text("Notifications"))
                    }
                }
                row(L10n.text("Calendar Preconditioning"), status: Self.calendarStatus(calendar)) {
                    if calendar == .notDetermined {
                        open(.automation)
                    } else {
                        showPane("com.apple.preference.security?Privacy_Calendars", title: L10n.text("Calendar Preconditioning"))
                    }
                }
                row(L10n.text("Keyboard Shortcuts"), status: trusted
                    ? L10n.text("Accessibility permission granted")
                    : L10n.text("Accessibility permission not granted")) {
                    showPane("com.apple.preference.security?Privacy_Accessibility", title: L10n.text("Keyboard Shortcuts"))
                }
                NavigationRow(title: L10n.text("Remote Command Permissions")) { open(.remoteAuthorization) }
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            calendar = EKEventStore.authorizationStatus(for: .event)
            trusted = AXIsProcessTrusted()
        }
    }

    private func row(_ title: String, status: String, action: @escaping () -> Void) -> some View {
        let detail = failedPane == title ? L10n.format("%@ · %@", status, L10n.text("Unavailable")) : status
        return NavigationRow(title: title, detail: detail, action: action)
    }

    private func showPane(_ identifier: String, title: String) {
        guard let url = URL(string: "x-apple.systempreferences:" + identifier),
              NSWorkspace.shared.open(url) else {
            failedPane = title
            return
        }
        failedPane = nil
    }
}
