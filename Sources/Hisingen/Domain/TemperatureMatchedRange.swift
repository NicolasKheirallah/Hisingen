import Foundation

/// The car's distance-to-empty estimate at full charge, paired with the contemporaneous
/// outside temperature. Both values can move without any change in the pack's capacity.
struct FullChargeRangeObservation: Equatable, Identifiable, Sendable {
    let sessionID: String
    let timestamp: Date
    let rangeKm: Double
    let ambientCelsius: Double
    var id: String { sessionID }

    init?(sessionID: String, timestamp: Date, rangeKm: Double?, ambientCelsius: Double?) {
        guard !sessionID.isEmpty, let rangeKm, rangeKm.isFinite, rangeKm > 0,
              let ambientCelsius, (-90...65).contains(ambientCelsius) else { return nil }
        self.sessionID = sessionID
        self.timestamp = timestamp
        self.rangeKm = rangeKm
        self.ambientCelsius = ambientCelsius
    }

    init?(state: VehicleState, sessionID: String) {
        let now = state.freshness.fetchedAt
        let retained = state.freshness.retainedDataCategories
        guard state.powertrain.hasElectricRange, state.energy.batteryPercentage == 100,
              state.hasFreshReading(.battery, now: now), state.hasFreshReading(.range, now: now),
              !retained.contains(.chargingDetails), !retained.contains(.vehicleWeather),
              let rangeAt = state.reportedDate(for: .range), let weatherAt = state.weather?.timestamp,
              abs(weatherAt.timeIntervalSince(rangeAt)) <= 45 * 60 else { return nil }
        self.init(sessionID: sessionID, timestamp: rangeAt, rangeKm: state.energy.rangeKm.map(Double.init),
                  ambientCelsius: state.weather?.temperatureCelsius)
    }
}

struct TemperatureMatchedRange: Equatable, Sendable {
    struct HealthPoint: Equatable, Identifiable, Sendable {
        let observation: FullChargeRangeObservation
        let percent: Double
        var id: String { observation.id }
    }

    private static let bandWidthCelsius = 5.0
    private static let minimumObservations = 3
    private static let minimumSpan: TimeInterval = 30 * 86_400

    let lowerCelsius: Double
    let observations: [FullChargeRangeObservation]
    var upperCelsius: Double { lowerCelsius + Self.bandWidthCelsius }

    func estimatedStateOfHealth(referenceRangeKm: Double) -> [HealthPoint] {
        observations.compactMap { reading in
            BatteryHealthEstimator.rangeSoH(rangeKm: reading.rangeKm, referenceKm: referenceRangeKm)
                .map { HealthPoint(observation: reading, percent: $0.capped) }
        }
    }

    static func make(from observations: [FullChargeRangeObservation]) -> Self? {
        let ordered = observations.sorted {
            $0.timestamp == $1.timestamp ? $0.sessionID < $1.sessionID : $0.timestamp < $1.timestamp
        }
        var seen: Set<String> = []
        let distinct = ordered.filter { seen.insert($0.sessionID).inserted }
        let bands = Dictionary(grouping: distinct) {
            floor($0.ambientCelsius / bandWidthCelsius) * bandWidthCelsius
        }
        let eligible = bands.filter { _, readings in
            guard readings.count >= minimumObservations, let first = readings.first, let last = readings.last else {
                return false
            }
            return last.timestamp.timeIntervalSince(first.timestamp) >= minimumSpan
        }
        // Prefer the most observations. At the same count, use the band with the latest reading.
        guard let band = eligible.max(by: { lhs, rhs in
            if lhs.value.count != rhs.value.count { return lhs.value.count < rhs.value.count }
            let left = lhs.value.last?.timestamp ?? .distantPast
            let right = rhs.value.last?.timestamp ?? .distantPast
            return left == right ? lhs.key > rhs.key : left < right
        }) else { return nil }
        return Self(lowerCelsius: band.key, observations: band.value)
    }
}
