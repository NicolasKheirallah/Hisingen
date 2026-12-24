import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension SettingsDestination {
    /// The names of the rows on this page, so a search can point at the row itself.
    @MainActor var controlLabels: [String] {
        SettingsCatalog.items.filter { $0.page == self }.map(\.title)
            + AppFeature.allCases.filter { Self.owner(of: $0) == self }.map(\.title)
            + extraLabels
    }

    /// Rows that hold no stored setting.
    private var extraLabels: [String] {
        switch self {
        case .overview: [L10n.text("Recent Changes"), L10n.text("Connected Services"), L10n.text("Check Connections")]
        case .account: [L10n.text("Add Account"), L10n.text("Sign-in details"), L10n.text("Demo mode")]
        case .vehicleCapabilities: [L10n.text("Copy owner report")]
        case .privacy:
            [L10n.text("System permissions"), L10n.text("Allow AI tools to read history"),
             L10n.text("Find trips and charges in Spotlight"), L10n.text("Include private trips")]
        case .tabLayout: [L10n.text("Saved layouts")]
        case .homeCharging: [L10n.text("Find on this network"), L10n.text("Home Assistant address"), L10n.text("evcc address")]
        case .electricitySupplier: [L10n.text("Grid Prices From Tibber")]
        case .electricity: [L10n.text("Taxes and fees"), L10n.text("Dated electricity contracts")]
        case .plannerSettings: [L10n.text("Planner Controls")]
        case .automation:
            [L10n.text("Pause Automations"), L10n.text("Ready-Made Rules"), L10n.text("Check Your Rules"),
             L10n.text("Send to Several Vehicles")]
        case .notifications: [L10n.text("Send only a generic message")]
        case .backup:
            [L10n.text("Save settings to a file"), L10n.text("Use settings from a file"),
             L10n.text("Share settings between Macs"), L10n.text("Reset Preferences"), L10n.text("Automatic Backup"),
             L10n.text("Check a Backup…"), L10n.text("Combine from Another Mac…")]
        default: []
        }
    }

    @MainActor func matchedLabel(_ text: String) -> String? {
        let terms = Self.searchTerms(text)
        guard !terms.isEmpty else { return nil }
        return controlLabels.first { Self.words(in: $0, satisfy: terms) }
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
