import AppKit
import SwiftUI
@testable import HisingenSupport

/// Lets the reader have every finished report written to a folder without asking.
@MainActor
struct RecurringReportFolderRow: View {
    let binder: PreferenceBinder

    private var preferences: PreferencesStore { binder.preferences }

    var body: some View {
        let path = preferences.recurringReportFolder
        SettingsRow(L10n.text("Also save each report as a file."),
                    detail: path.isEmpty ? nil : L10n.format("Saving reports to %@", (path as NSString).abbreviatingWithTildeInPath),
                    isDependent: true) {
            HStack(spacing: 8) {
                if !path.isEmpty { Button(L10n.text("Stop saving")) { set("") } }
                Button(L10n.text("Choose folder…")) { choose() }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        guard panel.runModal() == .OK, let url = panel.url else { return }
        set(url.path)
    }

    private func set(_ path: String) {
        preferences.recurringReportFolder = path
        preferences.recurringReportFolderWarning = ""
        binder.bump()
        binder.notify(.reporting)
    }
}
