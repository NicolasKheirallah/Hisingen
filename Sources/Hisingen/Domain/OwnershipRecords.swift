import Foundation

/// An odometer reading and when it was taken.
struct OdometerReading: Equatable, Sendable {
    let date: Date
    let km: Double
}

/// A lease allowance the reader typed in from their contract.
struct LeaseTerms: Codable, Equatable, Sendable {
    struct Extension: Codable, Equatable, Sendable {
        var newEnd: Date
        var extraKm: Double
    }

    /// Projecting from less driving than this would mostly extrapolate noise.
    static let minimumDays = 14.0

    var start: Date
    var end: Date
    var startOdometerKm: Double
    var allowanceKm: Double
    var excessRatePerKm: Double
    var currencyCode: String
    var extensions: [Extension] = []

    var effectiveEnd: Date { extensions.map(\.newEnd).max().map { max($0, end) } ?? end }
    var effectiveAllowanceKm: Double { allowanceKm + extensions.reduce(0) { $0 + $1.extraKm } }

    struct Status: Equatable, Sendable {
        let readingDate: Date
        let usedKm: Double
        let projectedKm: Double?
        let projectedExcessKm: Double?
        let projectedExcessCost: Double?
    }

    func status(latest: OdometerReading?) -> Status? {
        guard let latest, latest.date >= start, latest.km >= startOdometerKm else { return nil }
        let used = latest.km - startOdometerKm
        let elapsed = latest.date.timeIntervalSince(start) / 86_400
        let total = effectiveEnd.timeIntervalSince(start) / 86_400
        let projected = elapsed >= Self.minimumDays && total > 0 ? used * max(1, total / elapsed) : nil
        let excess = projected.map { max(0, $0 - effectiveAllowanceKm) }
        return Status(readingDate: latest.date, usedKm: used, projectedKm: projected,
                      projectedExcessKm: excess, projectedExcessCost: excess.map { $0 * excessRatePerKm })
    }
}

/// One set of tyres and the stretches it was on the car.
struct TyreSet: Codable, Equatable, Identifiable, Sendable {
    enum Season: String, Codable, CaseIterable, Identifiable, Sendable {
        case summer, winter, allSeason
        var id: String { rawValue }
    }

    struct Fitting: Codable, Equatable, Sendable {
        var fittedAt: Date
        var fittedKm: Double
        var removedAt: Date?
        var removedKm: Double?
    }

    struct Reading: Codable, Equatable, Sendable {
        var date: Date
        var km: Double
        /// Shallowest tread the reader measured, in millimetres.
        var treadMm: Double
    }

    var id = UUID().uuidString
    var name: String
    var season: Season
    var storage = ""
    var rotationIntervalKm: Double?
    var fittings: [Fitting] = []
    var rotations: [Date] = []
    var rotationKm: [Double] = []
    var readings: [Reading] = []

    var isFitted: Bool { fittings.contains { $0.removedAt == nil } }

    mutating func fit(at date: Date, km: Double) {
        guard !isFitted else { return }
        fittings.append(Fitting(fittedAt: date, fittedKm: km))
    }

    mutating func remove(at date: Date, km: Double) {
        guard let index = fittings.firstIndex(where: { $0.removedAt == nil }) else { return }
        fittings[index].removedAt = date
        fittings[index].removedKm = max(km, fittings[index].fittedKm)
    }

    mutating func rotate(at date: Date, km: Double) {
        rotations.append(date)
        rotationKm.append(km)
    }

    /// Distance while this set was on the car, from the odometer reading `since` onwards.
    func distanceKm(currentKm: Double?, since: Double = 0) -> Double {
        fittings.reduce(0) { total, fitting in
            guard let end = fitting.removedKm ?? currentKm else { return total }
            return total + max(0, end - max(fitting.fittedKm, since))
        }
    }

    func kmSinceRotation(currentKm: Double?) -> Double {
        distanceKm(currentKm: currentKm, since: rotationKm.max() ?? 0)
    }

    func rotationIsDue(currentKm: Double?) -> Bool {
        rotationIntervalKm.map { $0 > 0 && kmSinceRotation(currentKm: currentKm) >= $0 } ?? false
    }

    /// Tread lost per 10,000 km between the first and last reading.
    func wearMmPer10000Km(currentKm: Double?) -> Double? {
        let ordered = readings.sorted { $0.date < $1.date }
        guard let first = ordered.first, let last = ordered.last else { return nil }
        let driven = distanceKm(currentKm: last.km, since: first.km)
        guard driven >= 1_000, first.treadMm >= last.treadMm else { return nil }
        return (first.treadMm - last.treadMm) / driven * 10_000
    }

    /// Distance-weighted consumption of the trips driven entirely on this set.
    func consumption(trips: [TripHistoryEntry]) -> (kwhPer100Km: Double, trips: Int)? {
        let driven = trips.filter { trip in
            (trip.averageConsumption ?? 0) > 0 && fittings.contains {
                trip.startedAt >= $0.fittedAt && trip.endedAt <= ($0.removedAt ?? .distantFuture)
            }
        }
        let distance = driven.reduce(0) { $0 + $1.distanceKm }
        guard distance > 0 else { return nil }
        let weighted = driven.reduce(0) { $0 + ($1.averageConsumption ?? 0) * $1.distanceKm }
        return (weighted / distance, driven.count)
    }
}

/// A warranty limit the reader recorded. Unless they say they checked it against the contract it
/// stays their own note, not confirmed coverage.
struct WarrantyTerm: Codable, Equatable, Identifiable, Sendable {
    enum Component: String, Codable, CaseIterable, Identifiable, Sendable {
        case vehicle, battery, drivetrain, corrosion, other
        var id: String { rawValue }
    }

    var id = UUID().uuidString
    var component: Component
    var start: Date
    var months: Int?
    /// Odometer reading the coverage ends at.
    var odometerLimitKm: Double?
    /// The battery capacity share the contract promises, when it states one.
    var capacityThresholdPercent: Double?
    var verified = false

    enum Limit: Equatable, Sendable { case time, distance }

    struct Deadline: Equatable, Sendable {
        let date: Date
        let limit: Limit
    }

    var dateLimit: Date? {
        months.flatMap { Calendar.current.date(byAdding: .month, value: $0, to: start) }
    }

    /// The earlier of the time limit and the day the odometer is expected to reach the distance.
    func deadline(latest: OdometerReading?, kmPerDay: Double?) -> Deadline? {
        var candidates: [Deadline] = []
        if let dateLimit { candidates.append(Deadline(date: dateLimit, limit: .time)) }
        if let odometerLimitKm, let latest {
            if latest.km >= odometerLimitKm {
                candidates.append(Deadline(date: latest.date, limit: .distance))
            } else if let kmPerDay, kmPerDay > 0 {
                let days = (odometerLimitKm - latest.km) / kmPerDay
                candidates.append(Deadline(date: latest.date.addingTimeInterval(days * 86_400), limit: .distance))
            }
        }
        return candidates.min { $0.date < $1.date }
    }

    /// The estimated health against the promised capacity, only for terms checked against the
    /// contract. It says nothing about whether a claim would be accepted.
    func healthMarginPercent(estimatedHealth: Double?) -> Double? {
        guard verified, component == .battery, let capacityThresholdPercent, let estimatedHealth else { return nil }
        return estimatedHealth - capacityThresholdPercent
    }
}
