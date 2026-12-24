import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenSupport

extension AppDelegate {
    /// Opens a preview of the redacted diagnostic bundle. Nothing is written until the reader saves
    /// it, and Hisingen never uploads it.
    /// Reached from Settings → Privacy & Data and from the sign-in failure card, where
    /// attaching the failed exchanges to a bug report is the whole point.
    func exportDiagnosticLogs() {
        if let window = diagnosticReportWindow {
            window.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }
        let database = vehicleDatabase
        let view = DiagnosticReportPreview(
            build: { lookback, fieldsOnly in
                try await Task.detached(priority: .userInitiated) {
                    try await DiagnosticLogExporter.buildReport(
                        database: database, lookback: lookback, fieldsOnly: fieldsOnly)
                }.value
            },
            onSave: { [weak self] data, fieldsOnly in
                let kind = fieldsOnly ? "fields" : "diagnostics"
                FileExport.save(data, type: .json,
                                filename: "hisingen_\(kind)_\(Int(Date().timeIntervalSince1970)).json",
                                modal: true) { _, error in
                    if let error { self?.presentExportFailure(error) }
                }
            })
            .environment(\.preferencesStore, preferences)
        let window = NSWindow(contentViewController: NSHostingController(rootView: view))
        window.title = L10n.text("Diagnostic Report")
        window.styleMask = [.titled, .closable, .resizable]
        window.setContentSize(NSSize(width: 640, height: 560))
        window.isReleasedWhenClosed = false
        window.center()
        diagnosticReportWindow = window
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    /// A silently missing export file reads as lost data; surface the underlying cause
    /// (permissions, disk full) instead of swallowing it after the user picked a target.
    private func presentExportFailure(_ error: Error) {
        let alert = NSAlert()
        alert.alertStyle = .critical
        alert.messageText = L10n.text("Export failed")
        alert.informativeText = "\(L10n.text("The diagnostic report could not be created."))\n\n\(error.localizedDescription)"
        alert.addButton(withTitle: L10n.text("OK"))
        alert.runModal()
    }
}
