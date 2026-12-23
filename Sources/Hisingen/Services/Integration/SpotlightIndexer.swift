import CoreSpotlight
import Foundation
import OSLog
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Publishes the active vehicle's snapshot to system Spotlight so searching the car's name
/// surfaces its state without opening Hisingen. Entirely local – the index lives on this Mac,
/// contains only what the dashboard already shows, and is wiped on sign-out.
@MainActor
enum SpotlightIndexer {
    // Logger is Sendable, so completion closures outside the actor may use it.
    private nonisolated static let logger = AppLog.logger("spotlight")
    private static let domainIdentifier = "io.kheirallah.hisingen.vehicle"

    /// Set once CoreSpotlight reports indexing is unavailable on this system
    /// (`CSIndexErrorDomain` -1000). Every state update otherwise re-submitted the item and
    /// re-failed, once per refresh, for the life of the session.
    private static var indexingUnavailable = false

    /// Re-indexes (or replaces) the entry for this VIN.
    static func indexVehicle(_ state: VehicleState, nickname: String) {
        guard !indexingUnavailable, !state.identity.vin.isEmpty, CSSearchableIndex.isIndexingAvailable() else { return }
        let item = CSSearchableItem(
            uniqueIdentifier: opaqueVehicleIdentifier(state.identity.vin),
            domainIdentifier: domainIdentifier,
            attributeSet: attributeSet(for: state, nickname: nickname)
        )
        CSSearchableIndex.default().indexSearchableItems([item]) { error in
            guard let error else { return }
            let nsError = error as NSError
            if nsError.domain == CSIndexErrorDomain && nsError.code == -1000 {
                logger.debug("Spotlight indexing unsupported on system; disabling for this session: \(DiagnosticRedaction.describe(error), privacy: .public)")
                Task { @MainActor in SpotlightIndexer.indexingUnavailable = true }
            } else {
                logger.warning("Spotlight indexing failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
            }
        }
    }

    /// Removes every Hisingen entry. Used when an account signs out, so none of its vehicles
    /// keep surfacing stale telemetry in search.
    static func removeAll() {
        guard CSSearchableIndex.isIndexingAvailable() else { return }
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: [domainIdentifier]) { _ in }
        SpotlightHistoryIndexer.removeAll()
    }

    /// Removes one vehicle, for a sign-out that leaves the account connected.
    static func removeVehicle(_ vin: String) {
        removeVehicles([vin])
    }

    /// Removes the signed-out account's vehicles without clearing another brand's entries.
    static func removeVehicles(_ vins: [String]) {
        SpotlightHistoryIndexer.remove(vins: vins.map { $0.normalizedVIN }.filter { !$0.isEmpty })
        let identifiers = vins
            .map { $0.normalizedVIN }
            .filter { !$0.isEmpty }
            .map(opaqueVehicleIdentifier)
        guard CSSearchableIndex.isIndexingAvailable(), !identifiers.isEmpty else { return }
        CSSearchableIndex.default().deleteSearchableItems(
            withIdentifiers: identifiers
        ) { _ in }
    }

    /// True when an incoming user activity is one of ours; lets the app delegate decide to
    /// surface the window without duplicating identifier knowledge there.
    static func isHisingenActivity(_ activity: NSUserActivity) -> Bool {
        activity.activityType == CSSearchableItemActionType
    }

    /// Resolves a Spotlight activation identifier back to the vehicle it indexes. The index
    /// itself never stores the VIN, so the match is computed from the vehicles this Mac
    /// already knows rather than from anything the system holds.
    static func vin(forActivityIdentifier identifier: String, among knownVINs: [String]) -> String? {
        knownVINs.first { opaqueVehicleIdentifier($0) == identifier }
    }

    /// The identifier an index write uses. Internal so the activation round-trip is testable
    /// without exposing the digest itself.
    static func activityIdentifier(for vin: String) -> String {
        opaqueVehicleIdentifier(vin)
    }

    /// Stable, non-reversible index key. The VIN was the `uniqueIdentifier`, which put the
    /// full identifier into the system index despite the README promising it stays out.
    /// The digest rule lives beside the VIN type so the diagnostic log's partition keys use
    /// the same scheme rather than inventing a second one.
    private static func opaqueVehicleIdentifier(_ vin: String) -> String {
        VehicleOpaqueIdentifier.value(for: vin, byteCount: 16)
    }

    private static func attributeSet(for state: VehicleState,
                                     nickname: String) -> CSSearchableItemAttributeSet {
        let attributes = CSSearchableItemAttributeSet(contentType: .item)
        let title = nickname.isEmpty ? (state.identity.modelName ?? L10n.text("Vehicle")) : nickname
        attributes.title = title
        attributes.domainIdentifier = domainIdentifier

        var summary: [String] = []
        if let battery = state.energy.batteryPercentage {
            summary.append(String(format: "%.0f%%", battery))
        }
        if let range = state.primaryRangeKm {
            summary.append("\(range) km")
        }
        if state.isCharging {
            summary.append(L10n.text("charging"))
        }
        attributes.contentDescription = summary.joined(separator: " · ")
        attributes.keywords = [state.model.brand.displayName, title, "Hisingen",
                               state.identity.modelName ?? "", "EV"].filter { !$0.isEmpty }
        // Display names are not identifiers: the VIN stays out of the index entirely.
        attributes.relatedUniqueIdentifier = nil
        return attributes
    }
}
