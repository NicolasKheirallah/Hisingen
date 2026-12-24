import Foundation
@testable import HisingenSupport

/// One fixed price for part of every day, in the home's local time.
struct HomePriceBand: Codable, Equatable, Sendable {
    var start: String
    var end: String
    var price: Double
}

/// Where a Home Assistant plan reads prices when it is not Tibber. The Home Assistant component
/// does the reading and refuses a currency that differs from its own.
struct HomePriceSchedule: Codable, Equatable, Sendable {
    enum Kind: String, Codable, Sendable { case sensor, bands }

    var kind: Kind
    var entityID: String?
    var bands: [HomePriceBand] = []
    /// The currency the bands were typed in: Home Assistant's when they were saved.
    var currency: String?

    enum Problem: Equatable, Sendable {
        case noSensor, noBands, badTime, overlap, badPrice

        var explanation: String {
            switch self {
            case .noSensor: return L10n.text("Choose a price sensor.")
            case .noBands: return L10n.text("Add at least one time band.")
            case .badTime: return L10n.text("Write each time on a quarter hour, such as 06:00 or 22:15.")
            case .overlap: return L10n.text("Two time bands overlap.")
            case .badPrice: return L10n.text("Write a price for every time band.")
            }
        }
    }

    var problem: Problem? {
        switch kind {
        case .sensor:
            return entityID?.isEmpty == false ? nil : .noSensor
        case .bands:
            guard !bands.isEmpty else { return .noBands }
            var covered = Set<Int>()
            for band in bands {
                guard let start = Self.quarter(band.start), let end = Self.quarter(band.end) else { return .badTime }
                guard band.price.isFinite else { return .badPrice }
                // An end at or before the start runs past midnight; the same time means all day.
                let length = end > start ? end - start : 96 - start + end
                for offset in 0..<length where !covered.insert((start + offset) % 96).inserted { return .overlap }
            }
            return nil
        }
    }

    /// The quarter hour of the day, or `nil` for anything else.
    static func quarter(_ text: String) -> Int? {
        let parts = text.trimmingCharacters(in: .whitespaces).split(separator: ":", omittingEmptySubsequences: false)
        guard parts.count == 2, parts[1].count == 2, let hour = Int(parts[0]), let minute = Int(parts[1]),
              (0...24).contains(hour), minute % 15 == 0, (0..<60).contains(minute), hour < 24 || minute == 0
        else { return nil }
        return (hour % 24) * 4 + minute / 15
    }

    /// Added to the `price` object of `submit_plan` and `preview_plan`.
    var actionFields: [String: HAJSONValue] {
        var fields: [String: HAJSONValue] = ["source": .string(kind.rawValue)]
        switch kind {
        case .sensor:
            fields["entity_id"] = .string(entityID ?? "")
        case .bands:
            fields["bands"] = .array(bands.map {
                .object(["start": .string($0.start), "end": .string($0.end), "price": .number($0.price)])
            })
            if let currency { fields["currency"] = .string(currency) }
        }
        return fields
    }

    /// The component version that first reads these fields. An older one ignores them and
    /// would plan from Tibber instead.
    static let minimumComponentVersion = "1.2.0"

    static func componentSupports(version: String) -> Bool {
        version.compare(minimumComponentVersion, options: .numeric) != .orderedAscending
    }

    static func isPriceSensor(_ state: HAEntityState) -> Bool {
        let unit = state.unit?.lowercased() ?? ""
        return state.domain == "sensor" && (unit.hasSuffix("/kwh") || unit.hasSuffix("/mwh"))
    }
}
