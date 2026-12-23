import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Offers to take back the last removal from history.
@MainActor
struct RemovalUndoBar: View {
    let history: HistoryWorkspace
    let onRestore: () -> Void

    @State private var removal: HistoryRemoval?
    @State private var failed = false

    var body: some View {
        Group {
            if let removal {
                HStack(spacing: 10) {
                    Text(failed ? L10n.text("The entry could not be saved.") : removal.message)
                        .hisType(.caption, weight: .semibold)
                        .fixedSize(horizontal: false, vertical: true)
                    Button(L10n.text("Undo")) {
                        failed = !history.undoRemoval()
                        if !failed { onRestore() }
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    Button { history.discardRemoval() } label: { Image(systemName: "xmark") }
                        .buttonStyle(.pressable)
                        .help(L10n.text("Dismiss"))
                        .accessibilityLabel(L10n.text("Dismiss"))
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 7)
                .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0))
                .padding(.bottom, 12)
            }
        }
        .onAppear { removal = history.undoableRemoval }
        .onReceive(NotificationCenter.default.publisher(for: .historyRemovalChanged)) { _ in
            removal = history.undoableRemoval
            failed = false
        }
    }
}
