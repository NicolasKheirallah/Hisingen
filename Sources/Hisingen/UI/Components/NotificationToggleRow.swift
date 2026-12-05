import SwiftUI
@testable import HisingenSupport

/// Shared settings row scaffolding: icon, title, detail and a trailing switch.
/// Generalized from SettingsNotificationsCard's notificationRow so other
/// settings cards reuse one layout and one accessibility treatment
/// (label + hint on the toggle) instead of hand-rolling rows.
struct NotificationToggleRow: View {
    @State private var hovered = false

    let symbol: String
    let title: String
    let detail: String
    let isOn: Binding<Bool>

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: symbol)
                .hisType(.body)
                .foregroundStyle(.secondary)
                .frame(width: 16)

            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text(title))
                    .hisType(.label, weight: .medium)
                Text(L10n.text(detail))
                    .hisType(.micro, weight: HisingenTheme.captionWeight)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: isOn)
                .toggleStyle(.switch)
                .controlSize(.mini)
                .labelsHidden()
                .accessibilityLabel(L10n.text(title))
                .accessibilityHint(L10n.text(detail))
        }
        .padding(.vertical, 3)
        .background(
            RoundedRectangle(cornerRadius: 0, style: .continuous)
                .fill(Color.primary.opacity(hovered ? 0.05 : 0))
        )
        .hisAnimation(Motion.interaction, value: hovered)
        // The row reads as one control and it is the row a reader aims at, but only the mini
        // switch was clickable: everything left of it was a dead zone that looked live.
        .contentShape(Rectangle())
        .onTapGesture { isOn.wrappedValue.toggle() } // row hosts a nested switch, so no Button
        // The switch stays the focusable control (it keeps keyboard focus and its own label);
        // this gives the row's pointer target the same activation VoiceOver users get on the switch.
        .accessibilityAction { isOn.wrappedValue.toggle() }
        .onHover { hovered = $0 }
        .onChange(of: isOn.wrappedValue) { _, _ in
            NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
        }
    }
}
