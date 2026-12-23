import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenSupport

@MainActor
struct SettingsSQLiteBackupCard: View {
    let database: VehicleDatabase
    let defaults: UserDefaults
    let keychain: KeychainStore
    let onRestore: () -> Void

    @State private var pendingImport: URL?
    @State private var preview: VehicleDatabase.BackupPreview?
    @State private var pendingPassphrase: String?
    @State private var isWorking = false
    @State private var combination: (source: URL, passphrase: String?, report: VehicleDatabase.CombineReport)?
    @State private var feedback: (message: String, isError: Bool)?

    private static let contentType = UTType(filenameExtension: "sqlite") ?? .data
    private static let archiveType = UTType(filenameExtension: PortableBackupArchive.fileExtension) ?? .data
    nonisolated private static let logger = AppLog.logger("settings-backup")

    /// Why a transfer stopped, in a form that survives the hop out of the worker task.
    private enum TransferFailure: Sendable {
        case invalidBackup
        case newerSchema(storeVersion: Int, supportedVersion: Int)
        case preRestoreBackupFailed
        case destinationIsLiveDatabase
        case cannotDecrypt
        case other(String)
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "cylinder.split.1x2", title: L10n.text("Database Backup"), color: .secondary)
                Text(L10n.text("Exports may contain vehicle identifiers and telemetry. Review files before sharing them."))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 8) {
                    Button(L10n.text("Export Database Backup")) { exportBackup() }
                    Button(L10n.text("Restore from Backup…")) { chooseBackup() }
                    Button(L10n.text("Check a Backup…")) { chooseBackupToCheck() }
                    Button(L10n.text("Combine from Another Mac…")) { pickBackup(then: previewCombination) }
                    if isWorking { ProgressView().controlSize(.small) }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(isWorking || !database.storageAvailable)

                Text(AutomaticBackup.lastSuccessfulCheck(in: defaults).map {
                    L10n.format("Last successful recovery check: %@", Format.dateTimeFormatter.string(from: $0))
                } ?? L10n.text("No backup has passed a recovery check yet."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)

                if let feedback {
                    Label(feedback.message, systemImage: feedback.isError
                          ? "exclamationmark.triangle" : "checkmark.circle")
                        .hisType(.micro)
                        .foregroundStyle(feedback.isError ? HisingenTheme.semanticCritical : HisingenTheme.semanticGood)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .sheet(isPresented: Binding(get: { preview != nil }, set: { if !$0 { cancelRestore() } })) {
            if let preview, let pendingImport {
                BackupRestorePreview(preview: preview, fileName: pendingImport.lastPathComponent,
                                     onCancel: cancelRestore, onRestore: restoreBackup)
            }
        }
        .sheet(isPresented: Binding(get: { combination != nil }, set: { if !$0 { combination = nil } })) {
            if let combination {
                CombineHistorySheet(report: combination.report, fileName: combination.source.lastPathComponent,
                                    onCancel: { self.combination = nil }, onCombine: combineHistory)
            }
        }
    }

    private func previewCombination(of source: URL, passphrase: String?) {
        runTransfer(
            success: nil,
            failure: L10n.text("The backup could not be read."),
            url: source,
            operation: { [database] in
                let report = try database.previewCombine(from: source, passphrase: passphrase)
                Task { @MainActor in combination = (source, passphrase, report) }
            }
        )
    }

    private func combineHistory() {
        guard let pending = combination else { return }
        combination = nil
        runTransfer(
            success: L10n.text("The history was combined."),
            failure: L10n.text("The history could not be combined."),
            url: pending.source,
            operation: { [database] in _ = try database.combine(from: pending.source, passphrase: pending.passphrase) }
        ) {
            onRestore()
        }
    }

    private func cancelRestore() {
        preview = nil
        pendingImport = nil
        pendingPassphrase = nil
    }

    private func exportBackup() {
        let passphrase: String?
        do {
            passphrase = try AutomaticBackup.passphraseForWriting(keychain: keychain, defaults: defaults)
        } catch {
            feedback = (L10n.text("No backup was written because the passphrase is missing. Set it again."), true)
            return
        }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [passphrase == nil ? Self.contentType : Self.archiveType]
        panel.nameFieldStringValue = "Hisingen-history."
            + (passphrase == nil ? "sqlite" : PortableBackupArchive.fileExtension)
        panel.begin { result in
            guard result == .OK, let destination = panel.url else { return }
            runTransfer(
                success: L10n.text("Database backup exported."),
                failure: L10n.text("Export failed"),
                url: destination,
                operation: { [database] in
                    try database.exportSQLiteBackup(to: destination, passphrase: passphrase)
                }
            )
        }
    }

    private func chooseBackup() {
        pickBackup { source, passphrase in loadPreview(of: source, passphrase: passphrase) }
    }

    private func chooseBackupToCheck() {
        pickBackup { source, passphrase in
            let store = AutomaticBackup.Store(defaults: defaults)
            runTransfer(
                success: L10n.text("The backup passed the recovery check. Nothing on this Mac was changed."),
                failure: L10n.text("The backup failed the recovery check."),
                url: source,
                operation: { [database] in
                    _ = try AutomaticBackup.check(source, database: database, defaults: store.defaults,
                                                  passphrase: passphrase)
                }
            )
        }
    }

    /// Picks a backup and, for an encrypted one, asks for its passphrase.
    private func pickBackup(then use: @escaping @MainActor (URL, String?) -> Void) {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [Self.contentType, Self.archiveType]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.directoryURL = AutomaticBackup.folder(in: defaults)
        panel.begin { result in
            guard result == .OK, let source = panel.url else { return }
            guard PortableBackupArchive.isArchive(source) else { return use(source, nil) }
            guard let passphrase = askForPassphrase() else { return }
            use(source, passphrase)
        }
    }

    private func askForPassphrase() -> String? {
        let alert = NSAlert()
        alert.messageText = L10n.text("This backup is encrypted")
        alert.informativeText = L10n.text("Enter the passphrase it was written with.")
        let field = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.stringValue = (try? keychain.readBackupPassphrase()) ?? ""
        field.setAccessibilityLabel(L10n.text("Passphrase"))
        alert.accessoryView = field
        alert.window.initialFirstResponder = field
        alert.addButton(withTitle: L10n.text("Open"))
        alert.addButton(withTitle: L10n.text("Cancel"))
        guard alert.runModal() == .alertFirstButtonReturn else { return nil }
        return field.stringValue
    }

    private func loadPreview(of source: URL, passphrase: String?) {
        runTransfer(
            success: nil,
            failure: L10n.text("The backup could not be read."),
            url: source,
            operation: { [database] in
                let loaded = try database.previewSQLiteBackup(from: source, passphrase: passphrase)
                Task { @MainActor in
                    pendingImport = source
                    pendingPassphrase = passphrase
                    preview = loaded
                }
            }
        )
    }

    private func restoreBackup() {
        guard let source = pendingImport else { return }
        let passphrase = pendingPassphrase
        cancelRestore()
        runTransfer(
            success: L10n.text("Database restored. Reopen Hisingen to reload cached vehicle readings."),
            failure: L10n.text("The backup could not be restored."),
            url: source,
            operation: { [database] in try database.restoreSQLiteBackup(from: source, passphrase: passphrase) }
        ) {
            VehicleMemoryCacheRegistry.shared.dropSnapshots(.all)
            WidgetSnapshotWriter.remove()
            onRestore()
        }
    }

    private func runTransfer(success: String?, failure: String, url: URL,
                             operation: @escaping @Sendable () throws -> Void,
                             completed: @escaping @MainActor () -> Void = {}) {
        isWorking = true
        feedback = nil
        Task { @MainActor in
            let refused: TransferFailure? = await Task.detached(priority: .utility) {
                let accessed = url.startAccessingSecurityScopedResource()
                defer { if accessed { url.stopAccessingSecurityScopedResource() } }
                do {
                    try operation()
                    return nil
                } catch let error as VehicleDatabase.DatabaseBackupError {
                    Self.logger.error("Database transfer refused: \(DiagnosticRedaction.describe(error), privacy: .public)")
                    return Self.classify(error)
                } catch {
                    Self.logger.error("Database transfer failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
                    return TransferFailure.other(String(describing: error))
                }
            }.value
            isWorking = false
            if let refused {
                feedback = (Self.message(for: refused, fallback: failure), true)
            } else {
                if let success { feedback = (success, false) }
                completed()
            }
        }
    }

    nonisolated private static func classify(_ error: VehicleDatabase.DatabaseBackupError) -> TransferFailure {
        switch error {
        case .invalidBackup:
            return .invalidBackup
        case .unsupportedVersion(let storeVersion, let supportedVersion):
            return .newerSchema(storeVersion: storeVersion, supportedVersion: supportedVersion)
        case .preRestoreBackupFailed:
            return .preRestoreBackupFailed
        case .destinationIsLiveDatabase:
            return .destinationIsLiveDatabase
        case .passphraseRequired, .cannotDecrypt:
            return .cannotDecrypt
        }
    }

    nonisolated private static func message(for failure: TransferFailure, fallback: String) -> String {
        switch failure {
        case .invalidBackup:
            return L10n.text("This file is not a Hisingen database backup.")
        case .newerSchema(let storeVersion, let supportedVersion):
            return VehicleDatabase.SchemaIncompatibility(
                storeVersion: storeVersion, supportedVersion: supportedVersion).message
        case .preRestoreBackupFailed:
            return L10n.text("Hisingen could not save a safety copy of the current database, so nothing was restored.")
        case .destinationIsLiveDatabase:
            return L10n.text("Choose a different location. Hisingen cannot export over its own database file.")
        case .cannotDecrypt:
            return L10n.text("The passphrase is wrong or the file is damaged.")
        case .other:
            return fallback
        }
    }
}
