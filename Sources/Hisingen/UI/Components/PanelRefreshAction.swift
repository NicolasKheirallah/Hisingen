import SwiftUI
@testable import HisingenSupport

/// The panel's refresh, reachable from the place that says a refresh is needed. Carries the same
/// blocking reason the footer button shows, so both are off for the same reason at the same time.
struct PanelRefreshAction {
    let blockedReason: String?
    let isRefreshing: Bool
    let perform: () -> Void
}

extension EnvironmentValues {
    @Entry var panelRefresh: PanelRefreshAction? = nil
}

/// The Refresh button beside an offline or out-of-date line. Draws nothing on a surface that has
/// no refresh of its own, such as a detached card.
struct InlineRefreshButton: View {
    @Environment(\.panelRefresh) private var refresh

    var body: some View {
        if let refresh {
            Button {
                refresh.perform()
            } label: {
                if refresh.isRefreshing {
                    ProgressView().controlSize(.mini)
                        .accessibilityLabel(L10n.text("Refreshing…"))
                } else {
                    Text(L10n.text("Refresh"))
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .disabled(refresh.blockedReason != nil)
            .help(refresh.blockedReason ?? L10n.text("Refresh Telemetry (⌘R)"))
            .accessibilityHint(refresh.blockedReason ?? "")
        }
    }
}
