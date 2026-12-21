import SwiftUI
@testable import HisingenSupport

@MainActor
struct SettingsPrivacyCard: View {
    let binder: PreferenceBinder

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "hand.raised", title: L10n.text("Privacy"), color: HisingenTheme.chartInfo)
                Text(L10n.text("Hisingen keeps account secrets in the macOS Keychain and vehicle history in a local SQLite database."))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)

                privacyToggle(
                    "Screenshot Privacy Mode",
                    detail: "Blurs VIN, plate and coordinates across the app for safe sharing.",
                    isOn: binder.toggle(\.privacyRedactionEnabled, .presentation)
                )
                privacyToggle(
                    "Require device-owner authentication",
                    detail: "Authenticate before running remote commands",
                    isOn: ownerRequirement
                )
            }
        }
    }

    /// Turning the requirement off is what someone else at an unlocked Mac would do first, so it
    /// asks for the same proof it is about to stop asking for.
    private var ownerRequirement: Binding<Bool> {
        let toggle = binder.toggle(\.requireBiometricsForRemoteControls)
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

    private func privacyToggle(_ title: String, detail: String, isOn: Binding<Bool>) -> some View {
        Toggle(isOn: isOn) {
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.text(title)).hisType(.label, weight: .semibold)
                Text(L10n.text(detail))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .toggleStyle(.switch)
        .controlSize(.small)
    }
}
