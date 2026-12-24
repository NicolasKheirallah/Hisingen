import PDFKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Receipt files kept with one charging session: add, look at, remove. Everything stays on this Mac.
@MainActor
struct SessionReceiptsSection: View {
    let history: HistoryWorkspace
    let vin: String
    let sessionID: String

    @State private var attachments: [SessionAttachment] = []
    @State private var viewing: SessionAttachment?
    @State private var removing: SessionAttachment?
    @State private var message: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            ForEach(attachments) { attachment in
                HStack(spacing: 8) {
                    Text(attachment.fileName).hisType(.label).lineLimit(1).truncationMode(.middle)
                    Spacer(minLength: 8)
                    Button(L10n.text("View")) { viewing = attachment }
                        .accessibilityLabel(L10n.format("View the receipt %@", attachment.fileName))
                    Button(L10n.text("Remove")) { removing = attachment }
                        .accessibilityLabel(L10n.format("Remove the receipt %@", attachment.fileName))
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
            Button(L10n.text("Attach receipt…")) { choose() }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            if let message {
                Text(message).hisType(.micro, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .onAppear { reload() }
        .sheet(item: $viewing) { AttachmentPreview(attachment: $0, data: history.attachmentData(id: $0.id)) }
        .confirmationDialog(L10n.text("Remove this receipt?"),
                            isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }),
                            presenting: removing) { attachment in
            Button(L10n.text("Remove"), role: .destructive) {
                if !history.removeAttachment(id: attachment.id) {
                    message = L10n.text("The receipt could not be removed.")
                }
                reload()
            }
        } message: { _ in
            Text(L10n.text("The copy kept by Hisingen is deleted. Your original file and earlier backups are not touched."))
        }
    }

    private func reload() {
        attachments = history.attachments(sessionID: sessionID)
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.pdf, .image]
        panel.allowsMultipleSelection = false
        panel.message = L10n.text("A PDF or image up to 10 MB. A copy is kept in Hisingen's history and its full backups.")
        guard panel.runModal() == .OK, let url = panel.url else { return }
        message = nil
        let size = (try? url.resourceValues(forKeys: [.fileSizeKey]))?.fileSize ?? .max
        guard size <= CostAccountingLedger.attachmentLimit, let data = try? Data(contentsOf: url),
              history.addAttachment(vin: vin, sessionID: sessionID, fileName: url.lastPathComponent, data: data) else {
            message = L10n.text("The file could not be attached. It must be a readable PDF or image up to 10 MB.")
            return
        }
        reload()
    }
}

/// The stored bytes drawn in place, without writing them out again.
private struct AttachmentPreview: View {
    let attachment: SessionAttachment
    let data: Data?
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(attachment.fileName).hisType(.heading, weight: .semibold).lineLimit(1).truncationMode(.middle)
            Group {
                if let data, let document = PDFDocument(data: data) {
                    PDFPreview(document: document)
                } else if let data, let image = NSImage(data: data) {
                    Image(nsImage: image).resizable().scaledToFit()
                        .accessibilityLabel(attachment.fileName)
                } else {
                    Text(L10n.text("This file cannot be shown.")).hisType(.label)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            HStack {
                Spacer()
                Button(L10n.text("Close")) { dismiss() }.keyboardShortcut(.cancelAction)
            }
        }
        .padding(16)
        .frame(width: 440, height: 540)
    }
}

private struct PDFPreview: NSViewRepresentable {
    let document: PDFDocument

    func makeNSView(context: Context) -> PDFView {
        let view = PDFView()
        view.autoScales = true
        view.document = document
        return view
    }

    func updateNSView(_ view: PDFView, context: Context) {}
}
