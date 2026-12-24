import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The exact text a diagnostic export will write, before it is written. What is saved is the same
/// data that is shown, so nothing can be added between the look and the file.
@MainActor
struct DiagnosticReportPreview: View {
    let build: @Sendable (TimeInterval, Bool) async throws -> Data
    let onSave: (Data, Bool) -> Void

    private struct Request: Equatable {
        var hours = 24
        var fieldsOnly = false
    }

    @State private var request = Request()
    @State private var data: Data?
    @State private var text = ""
    @State private var failure: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("This is everything the file will contain. Hisingen does not send it anywhere."))
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 16) {
                Picker(L10n.text("Time range"), selection: $request.hours) {
                    Text(L10n.text("Last hour")).tag(1)
                    Text(L10n.text("Last 6 hours")).tag(6)
                    Text(L10n.text("Last 24 hours")).tag(24)
                }
                .fixedSize()
                Picker(L10n.text("Contents"), selection: $request.fieldsOnly) {
                    Text(L10n.text("Full log")).tag(false)
                    Text(L10n.text("Field names only")).tag(true)
                }
                .fixedSize()
            }
            if request.fieldsOnly {
                Text(L10n.text("Lists which fields each service sent and their type, without any values."))
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Group {
                if let failure {
                    Text(failure).foregroundStyle(HisingenTheme.semanticWarning)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else if data == nil {
                    ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    ReadOnlyTextView(text: text)
                }
            }
            HStack {
                Spacer()
                Button(L10n.text("Save…")) {
                    if let data { onSave(data, request.fieldsOnly) }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(data == nil)
            }
        }
        .padding(16)
        .frame(minWidth: 520, minHeight: 420)
        .background(HisingenTheme.canvas)
        .task(id: request) { await load() }
    }

    private func load() async {
        data = nil
        failure = nil
        do {
            let built = try await build(TimeInterval(request.hours) * 3_600, request.fieldsOnly)
            guard !Task.isCancelled else { return }
            text = String(decoding: built, as: UTF8.self)
            data = built
        } catch {
            guard !Task.isCancelled else { return }
            failure = L10n.text("The diagnostic report could not be created.")
        }
    }
}

/// A report can be megabytes of text, which `Text` and `TextEditor` lay out in full.
private struct ReadOnlyTextView: NSViewRepresentable {
    let text: String

    func makeNSView(context: Context) -> NSScrollView {
        let scroll = NSTextView.scrollableTextView()
        if let view = scroll.documentView as? NSTextView {
            view.isEditable = false
            view.isRichText = false
            view.usesFindBar = true
            view.font = .monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular)
            view.layoutManager?.allowsNonContiguousLayout = true
            view.setAccessibilityLabel(L10n.text("Diagnostic Report"))
        }
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        guard let view = scroll.documentView as? NSTextView, view.string != text else { return }
        view.string = text
    }
}
