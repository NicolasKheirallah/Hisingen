import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsConnectedServiceCard<Content: View>: View {
    let title: String
    let detail: String
    @ViewBuilder var content: () -> Content

    var body: some View {
        SettingsCard(L10n.text(title), note: L10n.text(detail)) {
            VStack(alignment: .leading, spacing: 10) { content() }
        }
    }
}
