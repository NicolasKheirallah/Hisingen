import AppKit
import SwiftUI
@testable import HisingenSupport

/// What this build is, and where to read about it or report a problem.
@MainActor
struct SettingsVersionFooter: View {
    @State private var copied = false

    private static let repository = "https://github.com/NicolasKheirallah/Hisingen"

    private static func info(_ key: String) -> String? {
        Bundle.main.object(forInfoDictionaryKey: key) as? String
    }

    static var versionText: String {
        L10n.format("%@ (build %@)", info("CFBundleShortVersionString") ?? L10n.text("Development build"),
                    info("CFBundleVersion") ?? "1")
    }

    var body: some View {
        SettingsCard(L10n.text("About Hisingen")) {
            SettingsActionRow(
                title: L10n.text("Version"), detail: Self.versionText,
                button: copied ? L10n.text("Copied") : L10n.text("Copy"), action: copy)
            link(L10n.text("Release notes"), "/releases")
            link(L10n.text("Report a problem"), "/issues",
                 detail: L10n.text("Opens GitHub. Diagnostic logs can be exported under Privacy & Data."))
            link(L10n.text("Source code and licence"), "/blob/main/LICENSE")
            link(L10n.text("Third-party notices"), "/blob/main/THIRD_PARTY_NOTICES.md")
            HStack(spacing: 4) {
                Text(L10n.text("Created by")).foregroundStyle(HisingenTheme.inkMuted)
                Button("Nicolas Kheirallah") { open("https://github.com/NicolasKheirallah") }
                    .buttonStyle(.link)
            }
            .hisType(.label)
            .padding(.top, 12)
        }
    }

    private func link(_ title: String, _ path: String, detail: String? = nil) -> some View {
        SettingsActionRow(title: title, detail: detail, button: L10n.text("button.open")) { open(Self.repository + path) }
    }

    private func open(_ address: String) {
        if let url = URL(string: address) { NSWorkspace.shared.open(url) }
    }

    private func copy() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(
            "Hisingen \(Self.versionText), macOS \(ProcessInfo.processInfo.operatingSystemVersionString)", forType: .string)
        copied = true
        Task {
            try? await Task.sleep(for: .seconds(2))
            copied = false
        }
    }
}
