import Foundation

/// A single keyboard shortcut binding that can be configured by the user and persisted in
/// `PreferencesStore`. Uses portable modifier bitflags so domain tests run without AppKit.
struct GlobalHotkeyBinding: Codable, Equatable, Sendable {
    struct Modifiers: OptionSet, Codable, Equatable, Sendable {
        let rawValue: UInt

        static let control = Modifiers(rawValue: 1 << 0)
        static let option  = Modifiers(rawValue: 1 << 1)
        static let shift   = Modifiers(rawValue: 1 << 2)
        static let command = Modifiers(rawValue: 1 << 3)

        var count: Int {
            [Modifiers.control, .option, .shift, .command].filter { contains($0) }.count
        }

        /// Global monitors cannot swallow keystrokes in other apps, so a global shortcut must
        /// require at least two modifiers (or Command + another modifier) to avoid colliding with
        /// ordinary typing or Option-accent characters.
        var isSafeForGlobalMonitor: Bool {
            count >= 2 && (contains(.control) || contains(.command))
        }

        var symbolString: String {
            var out = ""
            if contains(.control) { out += "⌃" }
            if contains(.option)  { out += "⌥" }
            if contains(.shift)   { out += "⇧" }
            if contains(.command) { out += "⌘" }
            return out
        }
    }

    /// Lowercased unmodified key character (e.g. `"p"`, `"k"`, `"d"`, `"["`, `"]"`). Empty turns the
    /// shortcut off.
    var key: String
    var modifiers: Modifiers

    init(key: String, modifiers: Modifiers) {
        self.key = key.lowercased()
        self.modifiers = modifiers
    }

    static let off = GlobalHotkeyBinding(key: "", modifiers: [])

    var isOff: Bool { key.isEmpty }

    var isValidGlobal: Bool {
        key.count == 1 && modifiers.isSafeForGlobalMonitor
    }

    var isValidLocal: Bool {
        key.count == 1 && !modifiers.isEmpty
    }

    var displayLabel: String {
        isOff ? "" : "\(modifiers.symbolString)\(key.uppercased())"
    }

    func matches(key incomingKey: String?, modifiers incomingModifiers: Modifiers) -> Bool {
        guard let first = incomingKey?.lowercased().first,
              key.count == 1,
              key.first == first else { return false }
        return incomingModifiers.isSuperset(of: modifiers)
    }
}

/// All user-configurable keyboard shortcuts in Hisingen. Defaults match the historical
/// `⌃⌥P`, `⌃⌥[`, `⌃⌥]`, plus `⌃⌥D` (detach dashboard) and `⌘K` (command palette).
struct GlobalHotkeySet: Codable, Equatable, Sendable {
    var togglePanel: GlobalHotkeyBinding
    var previousVehicle: GlobalHotkeyBinding
    var nextVehicle: GlobalHotkeyBinding
    var detachDashboard: GlobalHotkeyBinding
    var commandPalette: GlobalHotkeyBinding

    static let `default` = GlobalHotkeySet(
        togglePanel: GlobalHotkeyBinding(key: "p", modifiers: [.control, .option]),
        previousVehicle: GlobalHotkeyBinding(key: "[", modifiers: [.control, .option]),
        nextVehicle: GlobalHotkeyBinding(key: "]", modifiers: [.control, .option]),
        detachDashboard: GlobalHotkeyBinding(key: "d", modifiers: [.control, .option]),
        commandPalette: GlobalHotkeyBinding(key: "k", modifiers: [.command])
    )

    /// The other shortcut these keys would also trigger, or be taken by. Matching accepts extra
    /// modifiers, so ⌃⌥P and ⌃⌥⇧P collide as well.
    func conflict(with binding: GlobalHotkeyBinding,
                  excluding path: WritableKeyPath<GlobalHotkeySet, GlobalHotkeyBinding>)
    -> WritableKeyPath<GlobalHotkeySet, GlobalHotkeyBinding>? {
        guard !binding.isOff else { return nil }
        return Self.all.first {
            let other = self[keyPath: $0]
            return $0 != path && other.key == binding.key
                && (other.modifiers.isSuperset(of: binding.modifiers) || binding.modifiers.isSuperset(of: other.modifiers))
        }
    }

    nonisolated(unsafe) static let all: [WritableKeyPath<GlobalHotkeySet, GlobalHotkeyBinding>] = [
        \.togglePanel, \.detachDashboard, \.commandPalette, \.previousVehicle, \.nextVehicle
    ]
}
