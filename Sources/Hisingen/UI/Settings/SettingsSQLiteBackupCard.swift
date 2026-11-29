import AppKit
import SwiftUI
import UniformTypeIdentifiers

@MainActor
struct SettingsSQLiteBackupCard: View {
    let database: VehicleDatabase
    let onRestore: () -> Void

    @State private var pendingImport: URL?
    @State private var confirmingRestore = false
    @State private var isWorking = false
    @State private var feedback: (message: String, isError: Bool)?

    private static let contentType = UTType(filenameExtension: "sqlite") ?? .data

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
                    if isWorking { ProgressView().controlSize(.small) }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(isWorking || !database.storageAvailable)

                if let feedback {
                    Label(feedback.message, systemImage: feedback.isError
                          ? "exclamationmark.triangle" : "checkmark.circle")
                        .hisType(.micro)
                        .foregroundStyle(feedback.isError ? HisingenTheme.semanticCritical : HisingenTheme.semanticGood)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .confirmationDialog(
            L10n.text("Restore this database backup?"), isPresented: $confirmingRestore,
            titleVisibility: .visible
        ) {
            Button(L10n.text("Restore"), role: .destructive) { restoreBackup() }
            Button(L10n.text("Cancel"), role: .cancel) { pendingImport = nil }
        } message: {
            Text(L10n.text("This replaces local vehicle history, including saved locations. Accounts and credentials stay on this Mac."))
        }
    }

    private func exportBackup() {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [Self.contentType]
        panel.nameFieldStringValue = "Hisingen-history.sqlite"
        panel.begin { result in
            guard result == .OK, let destination = panel.url else { return }
            runTransfer(
                success: L10n.text("Database backup exported."),
                failure: L10n.text("Export failed"),
                url: destination,
                operation: { [database] in try database.exportSQLiteBackup(to: destination) }
            )
        }
    }

    private func chooseBackup() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [Self.contentType]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.begin { result in
            guard result == .OK, let source = panel.url else { return }
            pendingImport = source
            confirmingRestore = true
        }
    }

    private func restoreBackup() {
        guard let source = pendingImport else { return }
        pendingImport = nil
        runTransfer(
            success: L10n.text("Database restored. Reopen Hisingen to reload cached vehicle readings."),
            failure: L10n.text("The backup could not be restored."),
            url: source,
            operation: { [database] in try database.restoreSQLiteBackup(from: source) }
        ) {
            VehicleMemoryCacheRegistry.shared.dropSnapshots(.all)
            WidgetSnapshotWriter.remove()
            onRestore()
        }
    }

    private func runTransfer(success: String, failure: String, url: URL,
                             operation: @escaping @Sendable () throws -> Void, completed: @escaping @MainActor () -> Void = {}) {
        isWorking = true
        feedback = nil
        Task { @MainActor in
            let succeeded = await Task.detached(priority: .utility) {
                let accessed = url.startAccessingSecurityScopedResource()
                defer { if accessed { url.stopAccessingSecurityScopedResource() } }
                do {
                    try operation()
                    return true
                } catch { return false }
            }.value
            isWorking = false
            feedback = succeeded ? (success, false) : (failure, true)
            if succeeded { completed() }
        }
    }
}
