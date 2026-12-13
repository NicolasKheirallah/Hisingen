import AppKit
import ApplicationServices
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings section for customizing Hisingen's global and in-app keyboard shortcuts.
@MainActor
struct SettingsHotkeysSection: View {
    let binder: PreferenceBinder

    @State private var hotkeys: GlobalHotkeySet = .default
    @State private var accessibilityTrusted: Bool = AXIsProcessTrusted()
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
            trustStatusRow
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
            accessibilityTrusted = AXIsProcessTrusted()
        }
    }

    /// Global monitors install only when macOS trusts this process for Accessibility.
    /// Without the grant the bindings below silently do nothing outside the panel, so
    /// the section states the trust up front and links to the setting that grants it.
    private var trustStatusRow: some View {
        HStack(alignment: .top, spacing: 6) {
            Image(systemName: accessibilityTrusted ? "checkmark.circle" : "exclamationmark.triangle")
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text(accessibilityTrusted
                    ? "Accessibility permission granted"
                    : "Accessibility permission not granted"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text(accessibilityTrusted
                    ? "Global shortcuts work in other apps."
                    : "Global shortcuts only work while Hisingen is active until macOS grants Accessibility permission in System Settings."))
                    .hisType(.caption)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if !accessibilityTrusted {
                Button(L10n.text("Open Accessibility Settings")) {
                    openAccessibilitySettings()
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
        }
    }

    private func openAccessibilitySettings() {
        accessibilityTrusted = AXIsProcessTrusted()
        guard let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") else { return }
        NSWorkspace.shared.open(url)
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
