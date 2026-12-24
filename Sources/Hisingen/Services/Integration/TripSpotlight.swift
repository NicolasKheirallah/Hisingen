import CoreSpotlight
import Foundation
import Observation
import OSLog
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Puts a car's trips in Spotlight when the reader asked for it in Log Setup. The index stays on this
/// Mac, holds no VIN and no coordinates, and is emptied when the car or its places are erased.
enum TripSpotlight {
    struct Entry: Equatable, Sendable {
        let identifier: String
        let title: String
        let detail: String
        let endedAt: Date
    }

    private static let logger = AppLog.logger("spotlight")
    private static let domain = "io.kheirallah.hisingen.trip"
    private static let marker = "/trip/"
    /// The newest trips are the ones a reader searches for, and Spotlight's index is shared.
    static let limit = 500

    static func entries(for trips: [TripHistoryEntry], vin: String, unit: DistanceUnit,
                        route: (TripHistoryEntry) -> String?) -> [Entry] {
        trips.filter { !$0.isReconciledGap }.sorted { $0.endedAt > $1.endedAt }.prefix(limit).map { trip in
            Entry(identifier: identifier(vin: vin, endedAt: trip.endedAt),
                  title: L10n.format("Trip, %@", Format.distance(km: trip.distanceKm, decimals: 1, unit: unit)),
                  detail: [Format.dateTimeFormatter.string(from: trip.startedAt), route(trip)].compactMap { $0 }.joined(separator: " · "),
                  endedAt: trip.endedAt)
        }
    }

    static func replace(_ entries: [Entry], vin: String) {
        guard CSSearchableIndex.isIndexingAvailable(), !vin.isEmpty else { return }
        let group = domain(vin)
        // Emptied first, so a trip that was hidden, joined or split does not stay findable.
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: [group]) { _ in
            guard !entries.isEmpty else { return }
            let items = entries.map { entry in
                let attributes = CSSearchableItemAttributeSet(contentType: .item)
                attributes.title = entry.title
                attributes.contentDescription = entry.detail
                attributes.contentCreationDate = entry.endedAt
                return CSSearchableItem(uniqueIdentifier: entry.identifier, domainIdentifier: group, attributeSet: attributes)
            }
            CSSearchableIndex.default().indexSearchableItems(items) { error in
                guard let error else { return }
                logger.warning("Trip indexing failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
            }
        }
    }

    /// Nil clears every car.
    static func remove(vin: String?) {
        guard CSSearchableIndex.isIndexingAvailable() else { return }
        CSSearchableIndex.default().deleteSearchableItems(withDomainIdentifiers: [vin.map(domain) ?? domain]) { _ in }
    }

    static func identifier(vin: String, endedAt: Date) -> String {
        key(vin) + marker + String(Int(endedAt.timeIntervalSince1970))
    }

    /// The car and moment a search result stands for, among the cars this Mac knows.
    static func target(of identifier: String, among knownVINs: [String]) -> LogDayRequest.Target? {
        let parts = identifier.components(separatedBy: marker)
        guard parts.count == 2, let seconds = Int(parts[1]),
              let vin = knownVINs.first(where: { key($0) == parts[0] }) else { return nil }
        return .init(vin: vin.normalizedVIN, date: Date(timeIntervalSince1970: TimeInterval(seconds)))
    }

    private static func key(_ vin: String) -> String { VehicleOpaqueIdentifier.value(for: vin, byteCount: 16) }
    private static func domain(_ vin: String) -> String { domain + "." + key(vin) }
}

/// A day something outside the Log asked it to open. The Log takes the request when it is on screen.
@MainActor
@Observable
final class LogDayRequest {
    struct Target: Equatable, Sendable {
        let vin: String
        let date: Date
    }

    static let shared = LogDayRequest()
    var target: Target?
}
