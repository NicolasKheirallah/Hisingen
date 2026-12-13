import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings section for customizing Hisingen's global and in-app keyboard shortcuts.
@MainActor
struct SettingsHotkeysSection: View {
    let binder: PreferenceBinder

    @State private var hotkeys: GlobalHotkeySet = .default
    private var preferences: PreferencesStore { binder.preferences }

    private static let keyOptions: [String] = ["p", "h", "d", "k", "g", "v", "c", "[", "]"]
    private static let modifierPresets: [(label: String, value: GlobalHotkeyBinding.Modifiers)] = [
        ("⌃⌥", [.control, .option]),
        ("⌃⌥⇧", [.control, .option, .shift]),
        ("⌘⇧", [.command, .shift]),
        ("⌘⌥", [.command, .option]),
        ("⌘", [.command])
    ]

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(L10n.text("Keyboard Shortcuts"))
                    .hisType(.label, weight: .semibold)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                if hotkeys != .default {
                    Button(L10n.text("Reset")) {
                        hotkeys = .default
                        save()
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                }
            }
            hotkeyRow(
                title: L10n.text("Toggle Panel"),
                binding: $hotkeys.togglePanel,
                requireGlobalSafe: true
            )
            hotkeyRow(
                title: L10n.text("Open Dashboard Window"),
                binding: $hotkeys.detachDashboard,
                requireGlobalSafe: true
            )
            hotkeyRow(
                title: L10n.text("Command Palette"),
                binding: $hotkeys.commandPalette,
                requireGlobalSafe: false
            )
            hotkeyRow(
                title: L10n.text("Previous Vehicle"),
                binding: $hotkeys.previousVehicle,
                requireGlobalSafe: true
            )
            hotkeyRow(
                title: L10n.text("Next Vehicle"),
                binding: $hotkeys.nextVehicle,
                requireGlobalSafe: true
            )
        }
        .onAppear {
            hotkeys = preferences.globalHotkeys
        }
    }

    private func hotkeyRow(
        title: String,
        binding: Binding<GlobalHotkeyBinding>,
        requireGlobalSafe: Bool
    ) -> some View {
        let presets = requireGlobalSafe
            ? Self.modifierPresets.filter { $0.value.isSafeForGlobalMonitor }
            : Self.modifierPresets
        return HStack(spacing: 6) {
            Text(title)
                .hisType(.body)
                .lineLimit(nil)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            Picker("", selection: Binding(
                get: { binding.wrappedValue.modifiers.rawValue },
                set: { raw in
                    binding.wrappedValue.modifiers = GlobalHotkeyBinding.Modifiers(rawValue: raw)
                    save()
                }
            )) {
                ForEach(presets, id: \.value.rawValue) { preset in
                    Text(preset.label).tag(preset.value.rawValue)
                }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(width: 72)
            .accessibilityLabel(L10n.format("%@, modifier keys", title))

            Picker("", selection: Binding(
                get: { binding.wrappedValue.key },
                set: { key in
                    binding.wrappedValue.key = key
                    save()
                }
            )) {
                ForEach(Self.keyOptions, id: \.self) { key in
                    Text(key.uppercased()).tag(key)
                }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(width: 54)
            .accessibilityLabel(L10n.format("%@, key", title))
        }
    }

    private func save() {
        preferences.globalHotkeys = hotkeys
        binder.bump()
    }
}
