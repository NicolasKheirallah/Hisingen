import SwiftUI
@testable import HisingenSupport

extension SettingsDestination {
    var controlLabels: [String] {
        switch self {
        case .account:
            [L10n.text("Connected Services")]
        case .menuBar:
            [L10n.text("Menu bar display")]
        case .vehicleAppearance:
            [L10n.text("First reading")]
        case .panel:
            [L10n.text("Panel auto-close"), L10n.text("Floating Charging Panel"),
             L10n.text("Panel Size"), L10n.text("Text Size"), L10n.text("Content Density"),
             L10n.text("Charge level chart")]
        case .general:
            [L10n.text("Language"), L10n.text("Time Format"), L10n.text("Distance unit"),
             L10n.text("Temperature unit"), L10n.text("Tyre pressure unit"), L10n.text("Fuel volume unit"),
             L10n.text("Fuel economy unit"), L10n.text("Electric consumption unit"),
             L10n.text("Launch at login"), L10n.text("Keyboard Shortcuts")]
        case .nowControls:
            [L10n.text("Compact summary"), L10n.text("First control"), L10n.text("Customize controls for this vehicle"), L10n.text("Limit step")]
        case .privacy:
            [L10n.text("System permissions")]
        case .tabLayout:
            [L10n.text("Saved layouts")]
        default: []
        }
    }

    func matchedLabel(_ text: String) -> String? {
        let terms = Self.searchTerms(text)
        guard !terms.isEmpty else { return nil }
        return controlLabels.first { label in
            let words = Self.searchTerms(label)
            return terms.allSatisfy { term in words.contains { $0.hasPrefix(term) } }
        }
    }
}

extension PreferencesStore {
    private static let recentKey = "recent_settings_destinations_v1"

    var recentSettings: [SettingsDestination] {
        (d.stringArray(forKey: Self.recentKey) ?? []).compactMap(SettingsDestination.init(rawValue:))
    }

    func recordSettingsChange(_ target: SettingsDestination) {
        guard recentSettings.first != target else { return }
        let updated = [target] + recentSettings.filter { $0 != target }.prefix(4)
        d.set(updated.map(\.rawValue), forKey: Self.recentKey)
    }

    func clearRecentSettings() { d.removeObject(forKey: Self.recentKey) }
}

struct SettingsShortcuts {
    let recent: [SettingsDestination]
    let results: [SettingsDestination]
    let open: (SettingsDestination) -> Void
    let clear: () -> Void
}

extension EnvironmentValues {
    @Entry var matchedSettingLabel: String? = nil
}

struct VisibleSettingLabel: PreferenceKey {
    static let defaultValue: String? = nil

    static func reduce(value: inout String?, nextValue: () -> String?) {
        if value == nil { value = nextValue() }
    }
}

private struct SettingsMatch: ViewModifier {
    @Environment(\.matchedSettingLabel) private var match
    let label: String

    func body(content: Content) -> some View {
        content
            .id(label)
            .preference(key: VisibleSettingLabel.self, value: label == match ? label : nil)
            .overlay(alignment: .leading) {
                if label == match {
                    Image(systemName: "chevron.right")
                        .foregroundStyle(HisingenTheme.accent)
                        .offset(x: -13)
                        .accessibilityHidden(true)
                        .allowsHitTesting(false)
                }
            }
    }
}

extension View {
    func settingsMatch(_ label: String) -> some View {
        modifier(SettingsMatch(label: label))
    }
}
