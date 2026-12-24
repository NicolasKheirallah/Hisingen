import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsPrivacyCard: View {
    let binder: PreferenceBinder

    var body: some View {
        SettingsCard(L10n.text("Privacy"), note: L10n.text("Hisingen keeps account secrets in the macOS Keychain and vehicle history in a local SQLite database.")) {
            SettingsToggleRow(L10n.text("Screenshot privacy mode"),
                              detail: L10n.text("Blurs VIN, plate and coordinates across the app for safe sharing."),
                              isOn: spotlightBinding(\.privacyRedactionEnabled))
            SettingsToggleRow(L10n.text("Require device-owner authentication"),
                              detail: L10n.text("Authenticate before running remote commands"),
                              isOn: ownerRequirement)
            SettingsToggleRow(L10n.text("Allow AI tools to read history"),
                              detail: L10n.text("Trips, charging and totals without names, places or VINs. They cannot send commands."),
                              isOn: binder(\.allowAIToolReads, .presentation))
            SettingsToggleRow(L10n.text("Find trips and charges in Spotlight"),
                              detail: L10n.text("Lists their dates and figures in search on this Mac. No places or notes."),
                              isOn: spotlightBinding(\.indexHistoryInSpotlight))
            if binder.preferences.indexHistoryInSpotlight {
                SettingsToggleRow(L10n.text("Include private trips"),
                                  detail: L10n.text("Trips you marked Private are left out unless you turn this on."),
                                  isDependent: true, isOn: spotlightBinding(\.indexPrivateTripsInSpotlight))
            }
        }
    }

    private func spotlightBinding(_ setting: ReferenceWritableKeyPath<PreferencesStore, Bool>) -> Binding<Bool> {
        let toggle = binder(setting, .presentation)
        return Binding(get: { toggle.wrappedValue }, set: { value in
            toggle.wrappedValue = value
            SpotlightHistoryIndexer.refresh(force: true)
        })
    }

    /// Turning the requirement off is what someone else at an unlocked Mac would do first, so it
    /// asks for the same proof it is about to stop asking for.
    private var ownerRequirement: Binding<Bool> {
        let toggle = binder(\.requireBiometricsForRemoteControls)
        return Binding(get: { toggle.wrappedValue }, set: { isRequired in
            guard !isRequired else {
                toggle.wrappedValue = true
                return
            }
            Task {
                if await RemoteActionAuthorizer.authorizeRemovingRequirement() { toggle.wrappedValue = false }
                binder.bump()
            }
        })
    }
}
