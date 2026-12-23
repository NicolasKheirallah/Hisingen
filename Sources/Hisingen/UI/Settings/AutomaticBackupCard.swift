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
        Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "clock.arrow.circlepath", title: L10n.text("Automatic Backup"), color: .secondary)
                note(L10n.text("Saves a copy of your history every week. Keeps the last four and one a month for a year."))
                if let folder {
                    KVRow(L10n.text("Folder"), (folder.path as NSString).abbreviatingWithTildeInPath, symbol: "folder")
                    KVRow(L10n.text("Last Backup"), AutomaticBackup.lastRun(in: defaults).map {
                        Format.dateTimeFormatter.string(from: $0)
                    } ?? L10n.text("Not yet"), symbol: "clock")
                    if let failure = AutomaticBackup.lastFailure(in: defaults), !isWorking {
                        InlineValidationLabel(message: message(for: failure))
                    }
                }
                HStack(spacing: 8) {
                    Button(folder == nil ? L10n.text("Choose Folder…") : L10n.text("Change Folder…")) { chooseFolder() }
                    if folder != nil {
                        Button(L10n.text("Back Up Now")) { backUp() }
                            .disabled(!database.storageAvailable)
                        Button(L10n.text("Turn Off")) {
                            AutomaticBackup.setFolder(nil, in: defaults)
                            revision += 1
                        }
                    }
                    if isWorking { ProgressView().controlSize(.small) }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(isWorking)
                note(L10n.text("Copies include vehicle identifiers and saved locations. Erasing history in Hisingen does not remove them."))
                Divider().opacity(HisingenTheme.dividerOpacity)
                encryptionRows
            }
        }
    }

    /// Covers the weekly copies and Export Database Backup alike.
    @ViewBuilder
    private var encryptionRows: some View {
        let encrypting = AutomaticBackup.isEncrypting(in: defaults)
        Text(encrypting ? L10n.text("New backups are encrypted.") : L10n.text("Encrypt Backups"))
            .hisType(.body, weight: .medium)
        note(L10n.text("Without the passphrase an encrypted backup cannot be opened. Keep it somewhere safe."))
        HisSecureField(L10n.text("Passphrase"), text: $passphrase, label: L10n.text("Passphrase"))
        HisSecureField(L10n.text("Repeat passphrase"), text: $repeated, label: L10n.text("Repeat passphrase"))
        HStack(spacing: 8) {
            Button(encrypting ? L10n.text("Change Passphrase") : L10n.text("Turn On Encryption")) { saveEncryption() }
                .disabled(passphrase.isEmpty || repeated.isEmpty)
            if encrypting {
                Button(L10n.text("Turn Off Encryption")) { turnEncryptionOff() }
                if let folder = AutomaticBackup.folder(in: defaults),
                   AutomaticBackup.copies(in: folder).contains(where: { !$0.encrypted }) {
                    Button(L10n.text("Encrypt Existing Copies…")) { confirmingConversion = true }
                }
            }
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
        .disabled(isWorking)
        .confirmationDialog(L10n.text("Encrypt the existing copies?"), isPresented: $confirmingConversion,
                            titleVisibility: .visible) {
            Button(L10n.text("Encrypt and Remove Plain Copies"), role: .destructive) { convertCopies() }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Each weekly copy is encrypted and checked, then the readable file is removed. Files you exported yourself are not touched."))
        }
        if let encryptionMessage {
            if encryptionMessage.failed { InlineValidationLabel(message: encryptionMessage.text) }
            else { note(encryptionMessage.text) }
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

    private func note(_ text: String) -> some View {
        Text(text).hisType(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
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
