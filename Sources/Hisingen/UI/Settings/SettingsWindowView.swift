import Observation
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What the Settings window shows that changes while it is open.
@MainActor
@Observable
final class SettingsWindowModel {
    var notificationPermission: NotificationPermission = .notDetermined
    var state: VehicleState?
    var refreshError: String?
    var fleet = FleetSnapshot()
    var updateVersion: String?
    var accountRevision = 0
    var request: SettingsPageRequest?
}

/// Each request is its own, so asking for the same page twice opens it twice.
struct SettingsPageRequest: Equatable {
    let id = UUID()
    let page: SettingsDestination
}

/// Settings in its own window, following the model in place.
@MainActor
struct SettingsWindowView: View {
    let model: SettingsWindowModel
    let database: VehicleDatabase
    let imageCache: CarImageCache
    let onSettingsChanged: (SettingsChange) -> Void
    let onSignOut: (SignOutSelection) -> Void
    let liveFleet: @MainActor () -> FleetSnapshot
    let accountConnection: AccountConnectionModel
    let onTestConnection: (VehicleBrand) async -> ConnectionCheck

    var body: some View {
        SettingsView(
            notificationPermission: model.notificationPermission,
            state: model.state,
            refreshError: model.refreshError,
            fleet: model.fleet,
            database: database,
            imageCache: imageCache,
            showsHeaderBar: false,
            onSettingsChanged: onSettingsChanged,
            onSignOut: onSignOut,
            liveFleet: liveFleet,
            accountConnection: accountConnection,
            onTestConnection: onTestConnection,
            updateVersion: model.updateVersion,
            accountRevision: model.accountRevision,
            request: model.request
        )
    }
}
