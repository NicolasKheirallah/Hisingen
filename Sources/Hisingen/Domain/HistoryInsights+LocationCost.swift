import Foundation

// MARK: - Charging cost by location

extension HistoryInsights {
    /// Reuse the charge-location radius for legacy coordinate labels as well as new recordings.
    /// Saved locations are seeded first so a place keeps the name the reader gave it: once the
    /// car has a saved place, the coordinate labels recorded before it was named fold into it
    /// instead of showing the same place twice.
    static func groupedChargingLocationNames(
        _ sessions: [HistoricalChargingSession],
        savedLocations: [ChargeLocationSnapshot] = []
    ) -> [String: String] {
        struct Coordinate {
            let latitude: Double
            let longitude: Double

            init(latitude: Double, longitude: Double) {
                self.latitude = latitude
                self.longitude = longitude
            }

            init?(_ label: String) {
                let parts = label.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }
                guard parts.count == 2, parts.allSatisfy({ $0.hasSuffix("°") }),
                      let latitude = Double(parts[0].dropLast()), (-90...90).contains(latitude),
                      let longitude = Double(parts[1].dropLast()), (-180...180).contains(longitude) else { return nil }
                self.latitude = latitude
                self.longitude = longitude
            }
        }

        var groupByLabel: [String: String] = [:]
        var anchors: [(name: String, coordinate: Coordinate)] = []
        var coordinateByAlias: [String: Coordinate] = [:]

        for location in savedLocations.sorted(by: { ($0.alias.lowercased(), $0.id) < ($1.alias.lowercased(), $1.id) }) {
            let alias = location.alias.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !alias.isEmpty, let latitude = location.latitude, let longitude = location.longitude,
                  latitude.isFinite, longitude.isFinite,
                  (-90...90).contains(latitude), (-180...180).contains(longitude) else { continue }
            let coordinate = Coordinate(latitude: latitude, longitude: longitude)
            anchors.append((alias, coordinate))
            coordinateByAlias[alias.lowercased()] = coordinate
        }

        func closestAnchor(to coordinate: Coordinate) -> String? {
            let radius = ChargeLocationPresence.matchRadiusMeters
            return anchors.compactMap { anchor -> (name: String, distance: Double)? in
                guard abs(anchor.coordinate.latitude - coordinate.latitude) <= radius / 110_000 else { return nil }
                let distance = ChargeLocationPresence.distanceMeters(
                    anchor.coordinate.latitude, anchor.coordinate.longitude, coordinate.latitude, coordinate.longitude)
                return distance <= radius ? (anchor.name, distance) : nil
            }.min { $0.distance < $1.distance }?.name
        }

        var namesBySession: [String: String] = [:]
        for session in sessions.sorted(by: { ($0.startedAt, $0.id) < ($1.startedAt, $1.id) }) {
            guard let name = session.locationName?.trimmingCharacters(in: .whitespacesAndNewlines),
                  !name.isEmpty else { continue }
            let key = name.lowercased()
            if let group = groupByLabel[key] {
                namesBySession[session.id] = group
                continue
            }
            var group = name
            if let coordinate = Coordinate(name) {
                if let anchor = closestAnchor(to: coordinate) {
                    group = anchor
                } else {
                    anchors.append((name, coordinate))
                }
            } else if let coordinate = coordinateByAlias[key], let anchor = closestAnchor(to: coordinate) {
                // A recorded alias carries no coordinate of its own, but its saved location does,
                // so the alias shares the group its coordinate-only sessions already formed.
                group = anchor
            }
            groupByLabel[key] = group
            namesBySession[session.id] = group
        }
        return namesBySession
    }

    /// Sessions at one place, in one currency. Currencies are never added together, so a place
    /// that was charged in two currencies yields two rows. A session with no currency keeps its
    /// count and energy in a row of its own; only its cost is left out.
    struct LocationCostRow: Identifiable, Equatable {
        var id: String { "\(name)\u{1F}\(currency ?? "")" }
        let name: String
        /// `nil` for the unknown-currency row, which has no price identity to compare.
        let currency: String?
        let sessionCount: Int
        let energyKwh: Double
        /// `nil` when `currency` is `nil`: an amount without a currency cannot be added to anything.
        let totalCost: Double?

        /// `nil` when no energy was recorded, and for the unknown-currency row, which has no
        /// cost to divide.
        var averageCostPerKwh: Double? {
            guard let totalCost, energyKwh > 0 else { return nil }
            return totalCost / energyKwh
        }
    }

    /// Groups sessions by place name and currency, most-used place first. Each session's own
    /// cost is honoured the same way the other charging totals honour it; a session with no
    /// saved price falls back to `fallbackPricePerKwh`. Sessions without a place name collapse
    /// into one `unknownLabel` bucket. Costs without a currency keep their count and energy in
    /// an unknown-currency row and leave the cost out, matching the other charging totals.
    static func locationCostRows(from sessions: [HistoricalChargingSession],
                                 fallbackPricePerKwh: Double,
                                 fallbackCurrency: String,
                                 ratePolicy: ElectricityRatePolicy = .fixed,
                                 savedLocations: [ChargeLocationSnapshot] = [],
                                 unknownLabel: String) -> [LocationCostRow] {
        struct Accumulator { var count = 0; var energy = 0.0; var cost = 0.0 }
        var byKey: [String: (name: String, currency: String?, acc: Accumulator)] = [:]
        let names = groupedChargingLocationNames(sessions, savedLocations: savedLocations)
        for session in sessions {
            let name = names[session.id] ?? unknownLabel
            let price = session.resolvedCostAndCurrency(
                policy: ratePolicy, fallbackPricePerKwh: fallbackPricePerKwh, fallbackCurrency: fallbackCurrency)
            let currency = price.currency
            let key = "\(name)\u{1F}\(currency ?? "")"
            var entry = byKey[key] ?? (name, currency, Accumulator())
            entry.acc.count += 1
            entry.acc.energy += session.energyDeliveredKwh
            if currency != nil { entry.acc.cost += price.amount }
            byKey[key] = entry
        }
        return byKey.values
            .map { entry in
                LocationCostRow(name: entry.name, currency: entry.currency, sessionCount: entry.acc.count,
                                energyKwh: entry.acc.energy,
                                totalCost: entry.currency == nil ? nil : entry.acc.cost)
            }
            .sorted {
                if $0.sessionCount != $1.sessionCount { return $0.sessionCount > $1.sessionCount }
                if $0.name != $1.name { return $0.name < $1.name }
                if let left = $0.currency, let right = $1.currency { return left < right }
                return $0.currency != nil && $1.currency == nil
            }
    }
}
