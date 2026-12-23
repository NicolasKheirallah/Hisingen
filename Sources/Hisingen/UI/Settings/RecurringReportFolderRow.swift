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
        VStack(alignment: .leading, spacing: 6) {
            Text(path.isEmpty ? L10n.text("Also save each report as a file.")
                              : L10n.format("Saving reports to %@", (path as NSString).abbreviatingWithTildeInPath))
                .hisType(.micro)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 8) {
                Button(L10n.text("Choose folder…")) { choose() }.buttonStyle(.hisSecondary)
                if !path.isEmpty {
                    Button(L10n.text("Stop saving")) { set("") }.buttonStyle(.hisSecondary)
                }
            }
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
