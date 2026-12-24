import AppKit
import ApplicationServices
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → General → Keyboard Shortcuts.
@MainActor
struct SettingsHotkeysSection: View {
    let binder: PreferenceBinder

    @State private var accessibilityTrusted = AXIsProcessTrusted()
    @State private var problem: (path: Path, message: String)?

    typealias Path = WritableKeyPath<GlobalHotkeySet, GlobalHotkeyBinding>

    private var hotkeys: GlobalHotkeySet { binder.preferences.globalHotkeys }

    static func title(_ path: Path) -> String {
        switch path {
        case \.togglePanel: L10n.text("Toggle Panel")
        case \.detachDashboard: L10n.text("Open Dashboard Window")
        case \.commandPalette: L10n.text("Command Palette")
        case \.previousVehicle: L10n.text("Previous Vehicle")
        default: L10n.text("Next Vehicle")
        }
    }

    /// Why these keys cannot be used for `path`, or nil when they can.
    static func objection(to binding: GlobalHotkeyBinding, for path: Path, in set: GlobalHotkeySet) -> String? {
        if binding.isOff { return nil }
        let isLocal = path == \.commandPalette
        guard isLocal ? binding.isValidLocal : binding.isValidGlobal else {
            return isLocal
                ? L10n.text("Add Command, Control or Option.")
                : L10n.text("Use Command or Control together with another modifier, so it does not clash with typing in other apps.")
        }
        if let digit = binding.key.first?.wholeNumberValue, (1...9).contains(digit),
           binding.modifiers.isSuperset(of: [.control, .option]) {
            return L10n.text("Control-Option and a number already picks a vehicle.")
        }
        return set.conflict(with: binding, excluding: path).map {
            L10n.format("%@ already uses these keys.", title($0))
        }
    }

    var body: some View {
        SettingsCard(L10n.text("Keyboard Shortcuts"),
                     note: L10n.text("Press a shortcut to record new keys. Delete turns it off, Escape keeps it."),
                     accessory: {
            if hotkeys != .default {
                Button(L10n.text("Reset")) { save(.default) }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Reset keyboard shortcuts"))
            }
        }, content: {
            // Global monitors only work once macOS trusts Hisingen for Accessibility. Without it the
            // shortcuts below do nothing in other apps, and nothing else would say why.
            if !accessibilityTrusted {
                SettingsNotice(
                    symbol: "exclamationmark.triangle", title: L10n.text("Accessibility permission not granted"),
                    detail: L10n.text("Global shortcuts only work while Hisingen is active until macOS grants Accessibility permission in System Settings."),
                    button: L10n.text("Open Accessibility Settings"), action: openAccessibilitySettings)
                    .padding(.bottom, 6)
            }
            ForEach(GlobalHotkeySet.all, id: \.self) { path in
                let title = Self.title(path)
                SettingsRow(title, detail: path == \.commandPalette ? L10n.text("Works while Hisingen is in front.") : nil) {
                    HotkeyRecorder(title: title, binding: hotkeys[keyPath: path]) { record($0, for: path) }
                }
                if let problem, problem.path == path {
                    InlineValidationLabel(message: problem.message).padding(.vertical, 4)
                }
            }
        })
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            accessibilityTrusted = AXIsProcessTrusted()
        }
    }

    private func record(_ binding: GlobalHotkeyBinding, for path: Path) {
        if let message = Self.objection(to: binding, for: path, in: hotkeys) {
            problem = (path, message)
            return
        }
        problem = nil
        var updated = hotkeys
        updated[keyPath: path] = binding
        save(updated)
    }

    private func save(_ updated: GlobalHotkeySet) {
        binder.preferences.globalHotkeys = updated
        problem = nil
        binder.bump()
    }

    private func openAccessibilitySettings() {
        guard let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") else { return }
        NSWorkspace.shared.open(url)
    }
}

/// Shows a shortcut and, once pressed, takes the next key combination as the new one.
@MainActor
struct HotkeyRecorder: View {
    /// True while any recorder listens. The app's own shortcut monitor stands back meanwhile, or
    /// recording the keys already in use would trigger them.
    static private(set) var isRecording = false

    let title: String
    let binding: GlobalHotkeyBinding
    let onRecord: (GlobalHotkeyBinding) -> Void

    @State private var monitor: Any?

    var body: some View {
        Button { monitor == nil ? start() : stop() } label: {
            Text(monitor != nil ? L10n.text("Press keys…") : binding.isOff ? L10n.text("Off") : binding.displayLabel)
                .monospacedDigit()
                .frame(minWidth: 74)
        }
        .buttonStyle(.hisSecondary(monitor != nil ? HisingenTheme.accent : nil))
        .controlSize(.small)
        .fixedSize()
        .accessibilityLabel(title)
        .accessibilityValue(monitor != nil ? L10n.text("Press keys…") : binding.isOff ? L10n.text("Off") : binding.displayLabel)
        .accessibilityHint(L10n.text("Press a shortcut to record new keys. Delete turns it off, Escape keeps it."))
        .onDisappear(perform: stop)
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didResignKeyNotification)) { _ in stop() }
    }

    private func start() {
        guard !Self.isRecording else { return }
        Self.isRecording = true
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            handle(event)
            return nil
        }
    }

    private func stop() {
        guard let monitor else { return }
        NSEvent.removeMonitor(monitor)
        self.monitor = nil
        Self.isRecording = false
    }

    private func handle(_ event: NSEvent) {
        let modifiers = Self.modifiers(event.modifierFlags)
        defer { stop() }
        switch (event.keyCode, modifiers.isEmpty) {
        case (53, true): return
        case (51, true), (117, true): onRecord(.off)
        default:
            guard let key = event.charactersIgnoringModifiers?.lowercased(), key.count == 1,
                  let scalar = key.unicodeScalars.first,
                  !CharacterSet.controlCharacters.contains(scalar), !(0xF700...0xF8FF).contains(scalar.value),
                  !CharacterSet.whitespacesAndNewlines.contains(scalar) else {
                NSSound.beep()
                return
            }
            onRecord(GlobalHotkeyBinding(key: key, modifiers: modifiers))
        }
    }

    static func modifiers(_ flags: NSEvent.ModifierFlags) -> GlobalHotkeyBinding.Modifiers {
        var result: GlobalHotkeyBinding.Modifiers = []
        if flags.contains(.control) { result.insert(.control) }
        if flags.contains(.option) { result.insert(.option) }
        if flags.contains(.shift) { result.insert(.shift) }
        if flags.contains(.command) { result.insert(.command) }
        return result
    }
}
