import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport


@MainActor
struct WelcomeSignInView: View {
    let error: String?
    let onSettingsChanged: (SettingsChange) -> Void
    let accountConnection: AccountConnectionModel
    var onTestConnection: (VehicleBrand) async -> ConnectionCheck = { _ in
        ConnectionCheck(success: false, message: L10n.text("Connection testing is not available."), failureKind: nil)
    }


    var body: some View {
        ScrollView(.vertical) {
            VStack(alignment: .leading, spacing: 16) {
                header
                // The form sits on the canvas. It was wrapped in a section that drew nothing
                // but an Increase Contrast outline, one more box around a form that is already
                // ruled.
                AccountCredentialsForm(style: .welcoming, onSettingsChanged: onSettingsChanged,
                                        onTestConnection: onTestConnection,
                                        model: accountConnection, signInError: error)
                    .padding(.horizontal, HisingenTheme.cardPadding)
                VStack(alignment: .leading, spacing: 4) {
                    Button(L10n.text("Try with sample data")) { onSettingsChanged(.demoMode(true)) }
                        .buttonStyle(.hisSecondary)
                    Text(L10n.text("No sign-in needed. Hisingen restarts and shows an invented car."))
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(.horizontal, HisingenTheme.cardPadding)
            }
            .padding(HisingenTheme.sectionSpacing)
            .overlaysScrollBar()
            .hisAnimation(Motion.stateChange, value: error)
        }
        .frame(width: HisingenTheme.layoutWidth)
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 9) {
            Text(L10n.text("Hisingen"))
                .hisType(.displayLarge)
                .foregroundStyle(HisingenTheme.ink)
                .accessibilityAddTraits(.isHeader)
            Text(L10n.text("Monitor your Polestar or Volvo from the menu bar. Pick your vehicle's brand and sign in below."))
                .hisType(.body)
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
            PanelRule()
                .padding(.top, 7)
        }
        .padding(.horizontal, HisingenTheme.cardPadding)
        .padding(.top, 24)
    }
}
