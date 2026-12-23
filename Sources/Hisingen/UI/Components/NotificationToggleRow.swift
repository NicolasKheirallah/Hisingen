import SwiftUI
@testable import HisingenSupport

/// A settings switch whose title and detail are still localization keys. ``SettingsToggleRow``
/// draws it.
struct NotificationToggleRow: View {
    let title: String
    let detail: String
    let isOn: Binding<Bool>

    var body: some View {
        SettingsToggleRow(L10n.text(title), detail: L10n.text(detail), isOn: isOn)
    }
}
