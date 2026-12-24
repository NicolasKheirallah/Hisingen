import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsPrivacyCard: View {
    let binder: PreferenceBinder

    var body: some View {
        SettingsCard(L10n.text("Privacy"), note: L10n.text("Hisingen keeps account secrets in the macOS Keychain and vehicle history in a local SQLite database.")) {
            SettingsToggleRow(L10n.text("Screenshot privacy mode"),
                              detail: L10n.text("Blurs VIN, plate and coordinates across the app for safe sharing."),
                              isOn: binder(\.privacyRedactionEnabled, .presentation))
            SettingsToggleRow(L10n.text("Require device-owner authentication"),
                              detail: L10n.text("Authenticate before running remote commands"),
                              isOn: ownerRequirement)
        }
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
