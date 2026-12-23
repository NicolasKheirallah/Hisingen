import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The Polestar browser grant is verified against an active Polestar ID session.
@MainActor
struct RemoteCommandAuthorizationRow: View {
    let binder: PreferenceBinder

    /// True when the account session is gone and only a fresh sign-in can hold the grant.
    var needsSignIn: Bool = false

    private var prefs: PreferencesStore { binder.preferences }

    var body: some View {
        if needsSignIn {
            signInRow(offersAction: true)
        } else if !prefs.hasPolestarIDCredentials {
            signInRow(offersAction: false)
        } else {
            authorizationRow
        }
    }

    private func signInRow(offersAction: Bool) -> some View {
        SettingsNotice(
            symbol: "person.badge.key", title: L10n.text("Sign in to Polestar first"),
            detail: L10n.text("Connect your Polestar account before authorizing remote commands."),
            button: offersAction ? L10n.text("Re-sign In") : nil
        ) { binder.notify(.reauthenticate(.polestar)) }
    }

    private var authorizationRow: some View {
        let authorized = prefs.hasPolestarCommandAuthorization
        return SettingsRow(
            authorized ? L10n.text("Remote commands authorized") : L10n.text("Authorize Remote Commands"),
            detail: authorized
                ? L10n.text("Locks, climate, windows, cabin cleaning and locate are authorized. Re-authorize here if these commands start failing.")
                : L10n.text("Opens your browser to sign in for remote commands. Hisingen never sees your Polestar password for this step, and this is separate from the account sign-in above.")
        ) {
            SettingsMenu(authorized ? L10n.text("Re-authorize…") : L10n.text("Authorize…")) {
                Button(authorized ? L10n.text("Re-authorize…") : L10n.text("Authorize…")) {
                    binder.notify(.polestarCommandAuthorization)
                }
                Button(L10n.text("Sign in with a different account…")) {
                    binder.notify(.polestarCommandAuthorizationForceLogin)
                }
            }
        }
    }
}

@MainActor
struct SettingsRemoteAuthorizationCard: View {
    let binder: PreferenceBinder

    private var prefs: PreferencesStore { binder.preferences }

    var body: some View {
        SettingsCard(L10n.text("Remote Command Permissions")) {
            if prefs.activeBrand == .volvo {
                volvoPermissions
            } else {
                RemoteCommandAuthorizationRow(
                    binder: binder,
                    needsSignIn: prefs.hasPolestarIDCredentials && !prefs.hasSessionToken(for: .polestar)
                )
            }
        }
    }

    /// Per-scope status for the current session: what the token echo actually granted.
    /// Empty recorded set (a session from before grants were recorded) shows nothing, so
    /// the row keeps its pre-per-scope look instead of reporting an unknown as "none".
    private var grantedPermissionsSummary: String? {
        let granted = Set(prefs.volvoGrantedScopes)
        guard !granted.isEmpty else { return nil }
        let labels: [(scope: String, label: String)] = [
            ("conve:lock", L10n.text("Lock")),
            ("conve:unlock", L10n.text("Unlock")),
            ("conve:engine_start_stop", L10n.text("Engine start")),
            ("conve:honk_flash", L10n.text("Honk & Flash")),
            ("location:read", L10n.text("Location"))
        ]
        let grantedLabels = labels.filter { granted.contains($0.scope) }.map { $0.label }
        guard !grantedLabels.isEmpty else {
            return L10n.text("None of the approved permissions are granted on the current session.")
        }
        return L10n.format("Granted on the current session: %@", grantedLabels.joined(separator: ", "))
    }

    private var volvoPermissions: some View {
        SettingsToggleRow(
            L10n.text("Approved Volvo permissions"),
            detail: [L10n.text("Request restricted lock, unlock, engine, locate, and location scopes on the next sign-in."),
                     grantedPermissionsSummary].compactMap { $0 }.joined(separator: " "),
            isOn: binder(\.volvoRestrictedScopesEnabled, .features))
    }
}
