import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – the receipt a reader keeps with a charging session.

extension HistoryDashboardView {
    @ViewBuilder
    func receiptRow(_ session: HistoricalChargingSession) -> some View {
        if session.endedAt != nil, let store = ReceiptStore.standard {
            // Read again after each change to the file, which the view cannot observe.
            let file = receiptRevision >= 0 ? store.receipt(sessionID: session.id, vin: session.vin) : nil
            HStack(spacing: 8) {
                if let file {
                    Button(L10n.text("Open Receipt")) { NSWorkspace.shared.open(file) }
                    Button(L10n.text("Remove Receipt")) { receiptPendingRemoval = session }
                } else {
                    Button(L10n.text("Attach Receipt…")) { chooseReceipt(for: session, in: store) }
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }

    private func chooseReceipt(for session: HistoricalChargingSession, in store: ReceiptStore) {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.pdf, .png, .jpeg, .heic]
        panel.allowsMultipleSelection = false
        panel.message = L10n.text("Choose a PDF or picture of the receipt. A copy is kept on this Mac.")
        panel.begin { result in
            guard result == .OK, let url = panel.url else { return }
            MainActor.assumeIsolated {
                do {
                    try store.attach(url, sessionID: session.id, vin: session.vin)
                    receiptRevision += 1
                } catch {
                    exportError = L10n.text("The receipt could not be saved. It can be a PDF or picture of up to 20 MB.")
                }
            }
        }
    }

    func removeReceipt(of session: HistoricalChargingSession) {
        do {
            try ReceiptStore.standard?.remove(sessionID: session.id, vin: session.vin)
            receiptRevision += 1
        } catch {
            exportError = L10n.text("The receipt could not be removed.")
        }
    }
}
