import CoreSpotlight
import Foundation
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// One trip or charge as Spotlight holds it: a date and a figure. No place, coordinate, note or
/// VIN, and no identifier a VIN could be read out of.
struct SpotlightHistoryEntry: Equatable, Sendable {
    let id: String
    let title: String
    let summary: String
    let date: Date
}

extension PreferencesStore {
    /// Off until the reader asks: search results are visible to anyone using this Mac.
    var indexHistoryInSpotlight: Bool {
        get { d.bool(forKey: "spotlight_history") }
        set { d.set(newValue, forKey: "spotlight_history") }
    }

    var indexPrivateTripsInSpotlight: Bool {
        get { d.bool(forKey: "spotlight_private_trips") }
        set { d.set(newValue, forKey: "spotlight_private_trips") }
    }
}

/// Keeps the Spotlight copy of trips and charges equal to the history: every pass removes the
/// whole domain and writes what exists now, so a deleted record cannot linger.
@MainActor
enum SpotlightHistoryIndexer {
    nonisolated static let domain = "io.kheirallah.hisingen.history"
    private static let recordLimit = 500
    /// Refreshes arrive every few minutes; history rarely changes that often.
    private static let minimumInterval: TimeInterval = 10 * 60
    private static var lastPass: Date?

    static func entries(vin: String, carName: String, trips: [TripHistoryEntry],
                        purposes: [String: TripPurpose], sessions: [HistoricalChargingSession],
                        includesPrivateTrips: Bool, unit: DistanceUnit) -> [SpotlightHistoryEntry] {
        func identifier(_ record: String) -> String {
            VehicleOpaqueIdentifier.value(for: "\(vin)|\(record)", byteCount: 16)
        }
        let drives = trips.filter { includesPrivateTrips || purposes[$0.id] != .privateTrip }.map { trip in
            SpotlightHistoryEntry(
                id: identifier(trip.id),
                title: L10n.format("Trip %@", Format.dateTimeFormatter.string(from: trip.startedAt)),
                summary: "\(carName) · \(Format.distance(km: trip.distanceKm, decimals: 1, unit: unit))",
                date: trip.startedAt)
        }
        let charges = sessions.map { session in
            SpotlightHistoryEntry(
                id: identifier(session.id),
                title: L10n.format("Charge %@", Format.dateTimeFormatter.string(from: session.startedAt)),
                summary: "\(carName) · \(Format.energyKwh(session.energyDeliveredKwh))",
                date: session.startedAt)
        }
        return drives + charges
    }

    /// Call after history may have changed. `force` skips the interval, for a removal or a
    /// changed setting.
    static func refresh(preferences: PreferencesStore = .shared, database: VehicleDatabase = .shared,
                        force: Bool = false, now: Date = Date()) {
        guard CSSearchableIndex.isIndexingAvailable() else { return }
        if !force, let lastPass, now.timeIntervalSince(lastPass) < minimumInterval { return }
        // Nothing was ever written, so there is nothing to remove either.
        guard preferences.indexHistoryInSpotlight || force else { return }
        lastPass = now
        var perCar: [(domain: String, entries: [SpotlightHistoryEntry])] = []
        if preferences.indexHistoryInSpotlight, !preferences.isDemoMode {
            let vins = VehicleBrand.allCases.flatMap { preferences.knownVINs(for: $0) }
            for vin in Set(vins) where !preferences.isVehicleDetached(vin) {
                let nickname = preferences.privacyRedactionEnabled ? "" : preferences.vehicleNickname(for: vin)
                let name = nickname.isEmpty ? L10n.text("Vehicle") : nickname
                perCar.append((carDomain(vin), entries(
                    vin: vin, carName: name,
                    trips: database.history.derivedTrips(for: vin, limit: recordLimit),
                    purposes: database.history.tripPurposes(for: vin),
                    sessions: database.charging.recentChargingSessions(for: vin, limit: recordLimit),
                    includesPrivateTrips: preferences.indexPrivateTripsInSpotlight,
                    unit: preferences.distanceUnit)))
            }
        }
        let items = perCar.flatMap { car in car.entries.map { item($0, domain: car.domain) } }
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: [domain]) { _ in
            guard !items.isEmpty else { return }
            CSSearchableIndex.default().indexSearchableItems(items) { _ in }
        }
    }

    /// Removes one car's records, for a sign-out.
    static func remove(vins: [String]) {
        guard CSSearchableIndex.isIndexingAvailable(), !vins.isEmpty else { return }
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: vins.map(carDomain)) { _ in }
    }

    static func removeAll() {
        guard CSSearchableIndex.isIndexingAvailable() else { return }
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: [domain]) { _ in }
    }

    nonisolated static func carDomain(_ vin: String) -> String {
        "\(domain).\(VehicleOpaqueIdentifier.value(for: vin, byteCount: 8))"
    }

    private static func item(_ entry: SpotlightHistoryEntry, domain: String) -> CSSearchableItem {
        let attributes = CSSearchableItemAttributeSet(contentType: .item)
        attributes.title = entry.title
        attributes.contentDescription = entry.summary
        attributes.contentCreationDate = entry.date
        attributes.keywords = ["Hisingen"]
        return CSSearchableItem(uniqueIdentifier: entry.id, domainIdentifier: domain, attributeSet: attributes)
    }
}
