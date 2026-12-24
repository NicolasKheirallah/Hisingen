import AppKit
import SwiftUI
@testable import HisingenSupport

/// Turns the weekly history copy on by choosing where it goes.
@MainActor
struct AutomaticBackupCard: View {
    let database: VehicleDatabase
    let defaults: UserDefaults

    @State private var revision = 0
    @State private var isWorking = false

    var body: some View {
        let _ = revision
        let folder = AutomaticBackup.folder(in: defaults)
        SettingsCard(
            L10n.text("Automatic Backup"),
            note: L10n.text("Saves a copy of your history every week. Keeps the last four and one a month for a year.")
        ) {
            SettingsRow(L10n.text("Folder"), detail: folder.map { ($0.path as NSString).abbreviatingWithTildeInPath } ?? L10n.text("None chosen")) {
                HStack(spacing: 8) {
                    if folder != nil {
                        Button(L10n.text("Turn Off")) {
                            AutomaticBackup.setFolder(nil, in: defaults)
                            revision += 1
                        }
                    }
                    Button(folder == nil ? L10n.text("Choose Folder…") : L10n.text("Change Folder…"), action: chooseFolder)
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(isWorking)
            }
            if folder != nil {
                SettingsRow(L10n.text("Last Backup"), detail: AutomaticBackup.lastRun(in: defaults).map {
                    Format.dateTimeFormatter.string(from: $0)
                } ?? L10n.text("Not yet")) {
                    HStack(spacing: 8) {
                        if isWorking { ProgressView().controlSize(.small) }
                        Button(L10n.text("Back Up Now"), action: backUp)
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(isWorking || !database.storageAvailable)
                    }
                }
                if let failure = AutomaticBackup.lastFailure(in: defaults), !isWorking {
                    InlineValidationLabel(message: message(for: failure)).padding(.vertical, 6)
                }
            }
            SettingsNote(L10n.text("Copies include vehicle identifiers and saved locations. Erasing history in Hisingen does not remove them."))
                .padding(.top, 10)
        }
    }

    private func message(for failure: AutomaticBackup.Failure) -> String {
        switch failure {
        case .folderMissing: L10n.text("The backup folder cannot be found. Reconnect its disk or choose another folder.")
        case .writeFailed: L10n.text("The last backup could not be written. Check the folder's free space and permissions.")
        }
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.prompt = L10n.text("Choose")
        panel.message = L10n.text("A folder on another disk or in iCloud Drive also protects your history if this Mac is lost.")
        panel.begin { result in
            guard result == .OK, let folder = panel.url else { return }
            AutomaticBackup.setFolder(folder, in: defaults)
            backUp()
        }
    }

    private func backUp() {
        isWorking = true
        let store = AutomaticBackup.Store(defaults: defaults)
        Task {
            // The result is read back from defaults, where the weekly run leaves it too.
            await Task.detached(priority: .userInitiated) { [database] in
                try? AutomaticBackup.run(database: database, defaults: store.defaults)
            }.value
            isWorking = false
            revision += 1
        }
    }
}
