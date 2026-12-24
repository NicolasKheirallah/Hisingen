import AppKit
import SwiftUI
@testable import HisingenSupport

/// Turns the weekly history copy on by choosing where it goes.
@MainActor
struct AutomaticBackupCard: View {
    let database: VehicleDatabase
    let defaults: UserDefaults
    let keychain: KeychainStore

    @State private var passphrase = ""
    @State private var repeated = ""
    @State private var encryptionMessage: (text: String, failed: Bool)?
    @State private var confirmingConversion = false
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
            encryptionRows
        }
    }

    /// Covers the weekly copies and Export Database Backup alike.
    @ViewBuilder
    private var encryptionRows: some View {
        let encrypting = AutomaticBackup.isEncrypting(in: defaults)
        SettingsGroupHeading(encrypting ? L10n.text("New backups are encrypted.") : L10n.text("Encrypt Backups"))
        SettingsNote(L10n.text("Without the passphrase an encrypted backup cannot be opened. Keep it somewhere safe."))
        SettingsRow(L10n.text("Passphrase")) {
            HisSecureField("", text: $passphrase, label: L10n.text("Passphrase")).frame(width: 220)
        }
        SettingsRow(L10n.text("Repeat passphrase")) {
            HisSecureField("", text: $repeated, label: L10n.text("Repeat passphrase")).frame(width: 220)
        }
        HStack(spacing: 8) {
            Button(encrypting ? L10n.text("Change Passphrase") : L10n.text("Turn On Encryption"), action: saveEncryption)
                .disabled(passphrase.isEmpty || repeated.isEmpty)
            if encrypting {
                Button(L10n.text("Turn Off Encryption"), action: turnEncryptionOff)
                if let folder = AutomaticBackup.folder(in: defaults),
                   AutomaticBackup.copies(in: folder).contains(where: { !$0.encrypted }) {
                    Button(L10n.text("Encrypt Existing Copies…")) { confirmingConversion = true }
                }
            }
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
        .disabled(isWorking)
        .padding(.vertical, SettingsMetrics.rowPadding)
        .confirmationDialog(L10n.text("Encrypt the existing copies?"), isPresented: $confirmingConversion,
                            titleVisibility: .visible) {
            Button(L10n.text("Encrypt and Remove Plain Copies"), role: .destructive, action: convertCopies)
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Each weekly copy is encrypted and checked, then the readable file is removed. Files you exported yourself are not touched."))
        }
        if let encryptionMessage {
            SettingsFeedbackLine(message: encryptionMessage.text, isError: encryptionMessage.failed)
        }
    }

    private func saveEncryption() {
        guard passphrase.count >= PortableBackupArchive.minimumPassphraseLength else {
            encryptionMessage = (L10n.format("Use at least %d characters.", PortableBackupArchive.minimumPassphraseLength), true)
            return
        }
        guard passphrase == repeated else {
            encryptionMessage = (L10n.text("The passphrases do not match."), true)
            return
        }
        do {
            try AutomaticBackup.turnEncryptionOn(passphrase: passphrase, keychain: keychain, defaults: defaults)
            (passphrase, repeated) = ("", "")
            encryptionMessage = (L10n.text("Passphrase saved. Earlier encrypted copies still open with the earlier one."), false)
        } catch {
            encryptionMessage = (error.localizedDescription, true)
        }
        revision += 1
    }

    private func turnEncryptionOff() {
        do {
            try AutomaticBackup.turnEncryptionOff(keychain: keychain, defaults: defaults)
            encryptionMessage = (L10n.text("New backups are readable files. Encrypted copies still need their passphrase."), false)
        } catch {
            encryptionMessage = (error.localizedDescription, true)
        }
        revision += 1
    }

    private func convertCopies() {
        guard let folder = AutomaticBackup.folder(in: defaults),
              let stored = try? keychain.readBackupPassphrase() else {
            encryptionMessage = (message(for: .passphraseMissing), true)
            return
        }
        isWorking = true
        Task {
            let converted = await Task.detached(priority: .userInitiated) {
                try? AutomaticBackup.encryptExistingCopies(in: folder, passphrase: stored)
            }.value
            isWorking = false
            encryptionMessage = converted.map { (L10n.format("Copies encrypted: %d", $0), false) }
                ?? (L10n.text("Not every copy could be encrypted. The readable files that failed were kept."), true)
            revision += 1
        }
    }

    private func message(for failure: AutomaticBackup.Failure) -> String {
        switch failure {
        case .folderMissing: L10n.text("The backup folder cannot be found. Reconnect its disk or choose another folder.")
        case .writeFailed: L10n.text("The last backup could not be written. Check the folder's free space and permissions.")
        case .passphraseMissing: L10n.text("No backup was written because the passphrase is missing. Set it again.")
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
        Task { [keychain] in
            // The result is read back from defaults, where the weekly run leaves it too.
            await Task.detached(priority: .userInitiated) { [database] in
                try? AutomaticBackup.run(database: database, defaults: store.defaults, keychain: keychain)
            }.value
            isWorking = false
            revision += 1
        }
    }
}
