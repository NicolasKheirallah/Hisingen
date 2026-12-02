import Foundation

// MARK: - Charging cost by location

extension HistoryInsights {
    /// Reuse the charge-location radius for legacy coordinate labels as well as new recordings.
    static func groupedChargingLocationNames(_ sessions: [HistoricalChargingSession]) -> [String: String] {
        struct Coordinate {
            let latitude: Double
            let longitude: Double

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
                let radius = ChargeLocationPresence.matchRadiusMeters
                let closest = anchors.compactMap { anchor -> (name: String, distance: Double)? in
                    guard abs(anchor.coordinate.latitude - coordinate.latitude) <= radius / 110_000 else { return nil }
                    let distance = ChargeLocationPresence.distanceMeters(
                        anchor.coordinate.latitude, anchor.coordinate.longitude, coordinate.latitude, coordinate.longitude)
                    return distance <= radius ? (anchor.name, distance) : nil
                }.min { $0.distance < $1.distance }
                if let closest {
                    group = closest.name
                } else {
                    anchors.append((name, coordinate))
                }
            }
            groupByLabel[key] = group
            namesBySession[session.id] = group
        }
        return namesBySession
    }

    /// Sessions at one place, in one currency. Currencies are never added together, so a place
    /// that was charged in two currencies yields two rows.
    struct LocationCostRow: Identifiable, Equatable {
        var id: String { "\(name)\u{1F}\(currency)" }
        let name: String
        let currency: String
        let sessionCount: Int
        let energyKwh: Double
        let totalCost: Double

        /// `nil` when no energy was recorded, so there is nothing to average over.
        var averageCostPerKwh: Double? {
            energyKwh > 0 ? totalCost / energyKwh : nil
        }
    }

    /// Groups sessions by place name and currency, most-used place first. Each session's own
    /// cost is honoured the same way the other charging totals honour it; a session with no
    /// saved price falls back to `fallbackPricePerKwh`. Sessions without a place name collapse
    /// into one `unknownLabel` bucket. Costs without a currency stay out of the cost rows.
    static func locationCostRows(from sessions: [HistoricalChargingSession],
                                 fallbackPricePerKwh: Double,
                                 fallbackCurrency: String,
                                 ratePolicy: ElectricityRatePolicy = .fixed,
                                 unknownLabel: String) -> [LocationCostRow] {
        struct Accumulator { var count = 0; var energy = 0.0; var cost = 0.0 }
        var byKey: [String: (name: String, currency: String, acc: Accumulator)] = [:]
        let names = groupedChargingLocationNames(sessions)
        for session in sessions {
            let name = names[session.id] ?? unknownLabel
            let price = session.resolvedCostAndCurrency(
                policy: ratePolicy, fallbackPricePerKwh: fallbackPricePerKwh, fallbackCurrency: fallbackCurrency)
            guard let currency = price.currency else { continue }
            let key = "\(name)\u{1F}\(currency)"
            var entry = byKey[key] ?? (name, currency, Accumulator())
            entry.acc.count += 1
            entry.acc.energy += session.energyDeliveredKwh
            entry.acc.cost += price.amount
            byKey[key] = entry
        }
        return byKey.values
            .map { entry in
                LocationCostRow(name: entry.name, currency: entry.currency, sessionCount: entry.acc.count,
                                energyKwh: entry.acc.energy, totalCost: entry.acc.cost)
            }
            .sorted {
                if $0.sessionCount != $1.sessionCount { return $0.sessionCount > $1.sessionCount }
                if $0.name != $1.name { return $0.name < $1.name }
                return $0.currency < $1.currency
            }
    }
}
