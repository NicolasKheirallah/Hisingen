import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// A switch bound to one `AppFeature`, with the reason when the car or its account cannot offer it
/// and, in its info button, what stops working when it is off.
@MainActor
struct SettingsFeatureToggleRow: View {
    let binder: PreferenceBinder
    let feature: AppFeature
    let title: String
    let detail: String
    var isSupported: Bool = true
    var badgeText: String? = nil

    var body: some View {
        SettingsToggleRow(
            L10n.text(title), detail: L10n.text(detail), badge: badgeText.map(L10n.text),
            info: SettingsFeatureImpact.message(for: feature), isAvailable: isSupported,
            isOn: Binding(
                get: { isSupported && binder.preferences.features.contains(feature) },
                set: { enabled in
                    guard isSupported else { return }
                    var updated = binder.preferences.features
                    updated.set(feature, enabled: enabled)
                    binder.preferences.features = updated
                    binder.bump()
                    binder.notify(.features)
                }
            ))
    }
}
