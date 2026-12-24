import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Features → "Remote Controls": one feature toggle per
/// remote command, greyed out where the vehicle's capability profile or the provider API
/// does not permit it. Extracted from `SettingsView`.
@MainActor
struct SettingsRemoteControlsCard: View {
    let state: VehicleState?
    let binder: PreferenceBinder
    var onOpenAuthorization: (() -> Void)? = nil

    private var prefs: PreferencesStore { binder.preferences }

    /// Before the first reading nothing is known against a control, so its switch stays usable.
    private func supportsCapability(_ capability: VehicleCapability) -> Bool {
        guard let state else { return true }
        return state.capabilityProfile.support(for: capability).permitsRequest
    }

    /// `apiReason` is why the brand's service cannot do this at all, which beats anything known
    /// about the car. `accountReason` is what the reader can still fix.
    private func row(_ feature: AppFeature, title: String, detail: String, carSupports: Bool,
                     apiReason: String? = nil, accountReason: String? = nil,
                     needsApproval: Bool = false) -> SettingsFeatureToggleRow {
        let badge: String? = if let apiReason { apiReason }
            else if state == nil { "No reading yet" }
            else if !carSupports { "Not supported by vehicle" }
            else { accountReason }
        return SettingsFeatureToggleRow(
            binder: binder, feature: feature, title: title, detail: detail,
            isSupported: apiReason == nil && carSupports && !needsApproval, badgeText: badge)
    }

    /// Raw (unlocalized – `SettingsFeatureToggleRow` localizes) badge for a command whose
    /// dispatch needs the Polestar command-client authorization the user has not granted yet.
    private func commandAuthBadge(_ needsCommandClientAuth: Bool) -> String? {
        guard needsCommandClientAuth,
              prefs.activeBrand == .polestar,
              !prefs.hasPolestarCommandAuthorization else { return nil }
        return "Needs authorization"
    }

    /// Whether the recorded grant set covers every scope in `scopes`. An empty set (a
    /// session from before the token echo was recorded) falls back to the opt-in flag,
    /// which is all those sessions ever answered. Per scope, because a car whose
    /// application lacks `location:read` approval can still carry `conve:lock`: the old
    /// whole-flag read dimmed both rows over one missing scope.
    private func volvoGrants(_ scopes: [String]) -> Bool {
        guard !prefs.volvoGrantedScopes.isEmpty else { return prefs.volvoRestrictedScopesEnabled }
        let granted = Set(prefs.volvoGrantedScopes)
        return scopes.allSatisfy { granted.contains($0) }
    }

    var body: some View {
        let isVolvo = prefs.activeBrand == .volvo
        let locksGranted = volvoGrants([VolvoAPI.requiredScope(for: .lock),
                                        VolvoAPI.requiredScope(for: .unlock)].compactMap { $0 })
        let honkFlashGranted = volvoGrants([VolvoAPI.requiredScope(for: .honkAndFlash)].compactMap { $0 })
        SettingsCard(
            L10n.text("Remote Controls"),
            note: isVolvo
                ? L10n.text("Climate is available with the standard API subscription. Lock, locate, engine-start, and location permissions require approval for your Volvo developer application and a new sign-in.")
                : L10n.text("Locks, climate, windows, cabin cleaning and locate need the one-time browser authorization in Connections. Charging, timers and software installation work with the account sign-in alone.")
        ) {
            if let onOpenAuthorization {
                NavigationRow(title: L10n.text("Remote Command Permissions"), action: onOpenAuthorization)
                    .padding(.vertical, SettingsMetrics.rowPadding)
            }
            row(.remoteClimate, title: "Remote Climate", detail: "Start & stop cabin preconditioning",
                carSupports: supportsCapability(.climateStartStop), accountReason: commandAuthBadge(true))
            row(.remoteLocks, title: "Remote Locks", detail: "Lock and unlock",
                carSupports: supportsCapability(.locks),
                accountReason: isVolvo ? (locksGranted ? nil : "Requires Approval") : commandAuthBadge(true),
                needsApproval: isVolvo && !locksGranted)
            row(.remoteCharging, title: "Remote Charging", detail: "Set the charge limit and current limit, and charge now",
                carSupports: supportsCapability(.chargeTarget), apiReason: isVolvo ? "Read-Only in API" : nil)
            row(.remoteSchedules, title: "Charging & Climate Timers", detail: "Create and edit charge windows and departure timers",
                carSupports: supportsCapability(.chargingSchedule) || supportsCapability(.climateTimers),
                apiReason: isVolvo ? "Not in API" : nil)
            row(.remoteWindows, title: "Window Controls", detail: "Vent or close vehicle windows",
                carSupports: supportsCapability(.windows), apiReason: isVolvo ? "Not in API" : nil,
                accountReason: commandAuthBadge(true))
            row(.remoteHonkFlash, title: "Locate vehicle", detail: "Flash headlights and honk horn",
                carSupports: supportsCapability(.honkAndFlash),
                accountReason: isVolvo ? (honkFlashGranted ? nil : "Requires Approval") : commandAuthBadge(true),
                needsApproval: isVolvo && !honkFlashGranted)
            row(.remotePreCleaning, title: "Cabin Air Cleaning", detail: "PM2.5 pre-cleaning filtration",
                carSupports: supportsCapability(.preCleaning), apiReason: isVolvo ? "In-Car Only" : nil,
                accountReason: commandAuthBadge(true))
            row(.remoteOTA, title: "Vehicle software controls", detail: "Install or cancel a pending software update",
                carSupports: supportsCapability(.softwareInstallControl), apiReason: isVolvo ? "Not in API" : nil)
        }
    }
}
