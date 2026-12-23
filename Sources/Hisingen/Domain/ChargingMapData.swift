import Foundation

/// Charging places to draw and list. A place the reader marked private appears in neither.
struct ChargingMapData: Equatable {
    struct Place: Equatable, Identifiable {
        let name: String
        /// `nil` when nothing says where the place is, so it is listed but not pinned.
        let latitude: Double?
        let longitude: Double?
        /// One row per currency, so amounts are never added across currencies.
        let rows: [HistoryInsights.LocationCostRow]
        var id: String { name }
        var sessionCount: Int { rows.reduce(0) { $0 + $1.sessionCount } }
        var energyKwh: Double { rows.reduce(0) { $0 + $1.energyKwh } }
    }

    let places: [Place]
    let privateNames: [String]

    init(rows: [HistoryInsights.LocationCostRow], savedLocations: [ChargeLocationSnapshot],
         namedPlaces: [NamedPlace], privatePlaces: Set<String>) {
        var known: [String: (Double, Double)] = [:]
        for location in savedLocations {
            guard let latitude = location.latitude, let longitude = location.longitude else { continue }
            known[location.alias.lowercased()] = (latitude, longitude)
        }
        for place in namedPlaces { known[place.name.lowercased()] = (place.latitude, place.longitude) }

        let grouped = Dictionary(grouping: rows, by: \.name)
        privateNames = grouped.keys.filter { privatePlaces.contains($0.lowercased()) }.sorted()
        places = grouped.compactMap { name, rows -> Place? in
            guard !privatePlaces.contains(name.lowercased()) else { return nil }
            let position = known[name.lowercased()] ?? Self.coordinate(fromLabel: name)
            return Place(name: name, latitude: position?.0, longitude: position?.1,
                         rows: rows.sorted { ($0.currency ?? "") < ($1.currency ?? "") })
        }.sorted { ($0.sessionCount, $1.name) > ($1.sessionCount, $0.name) }
    }

    /// Unnamed places are recorded as "57.70000°, 11.90000°".
    static func coordinate(fromLabel label: String) -> (Double, Double)? {
        let parts = label.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }
        guard parts.count == 2, parts.allSatisfy({ $0.hasSuffix("°") }),
              let latitude = Double(parts[0].dropLast()), (-90...90).contains(latitude),
              let longitude = Double(parts[1].dropLast()), (-180...180).contains(longitude) else { return nil }
        return (latitude, longitude)
    }
}
