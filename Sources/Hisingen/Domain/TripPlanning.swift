import Foundation

/// The charge a return journey needs, from distances the owner typed. No address is used, and
/// neither the route nor its elevation is known.
struct RoundTripEstimate: Equatable, Sendable {
    enum Basis: Equatable, Sendable {
        /// The median of the car's own recorded trips.
        case trips(kwhPer100Km: Double, count: Int)
        /// The range the car reports for its current battery level.
        case carRange
    }

    /// Fewer trips with a consumption figure than this and the car's range is used instead.
    static let minimumTrips = 10

    let basis: Basis
    /// Battery percentage points the driving uses.
    let tripPercent: Double
    /// The battery level to leave with, reserve included. Rounded up to 5 when the basis is thin.
    let requiredPercent: Int
    /// Grid energy to add before leaving, charging losses included.
    let addKwh: Double
    /// A full battery does not cover it, so charging on the way is needed.
    var needsStop: Bool { requiredPercent > 100 }

    static func calculate(outwardKm: Double, returnKm: Double, reserveKm: Double, battery: Double?,
                          rangeKm: Int?, capacityKwh: Double, consumptions: [Double]) -> RoundTripEstimate? {
        let distances = [outwardKm, returnKm, reserveKm]
        guard distances.allSatisfy({ $0.isFinite && $0 >= 0 }), outwardKm + returnKm > 0, capacityKwh > 0,
              let battery, (0...100).contains(battery) else { return nil }
        let usable = consumptions.filter { $0.isFinite && $0 > 5 && $0 < 60 }.sorted()
        let percentPerKm: Double
        let basis: Basis
        if usable.count >= minimumTrips {
            let median = usable[usable.count / 2]
            percentPerKm = median / capacityKwh
            basis = .trips(kwhPer100Km: median, count: usable.count)
        } else if let rangeKm, rangeKm > 0, battery >= 10 {
            percentPerKm = battery / Double(rangeKm)
            basis = .carRange
        } else {
            return nil
        }
        let trip = (outwardKm + returnKm) * percentPerKm
        var required = (trip + reserveKm * percentPerKm - 1e-6).rounded(.up)
        if basis == .carRange { required = (required / 5).rounded(.up) * 5 }
        guard required.isFinite, required < 10_000 else { return nil }
        let add = max(0, min(100, required) - battery) / 100 * capacityKwh * ChargingPlannerSupport.chargingLossFactor
        return RoundTripEstimate(basis: basis, tripPercent: trip, requiredPercent: Int(required), addKwh: add)
    }
}

/// A distance the owner wrote into a calendar event.
enum CalendarTrip {
    struct Event: Equatable, Sendable {
        var title: String
        var start: Date
        var text: [String]
    }

    struct Proposal: Equatable, Sendable {
        var title: String
        var start: Date
        var distanceKm: Double
    }

    /// Kilometres, only when the text names exactly one distance.
    static func distanceKm(in text: [String]) -> Double? {
        guard let pattern = try? NSRegularExpression(
            pattern: #"(?<![\d.,])(\d{1,4}(?:[.,]\d)?) ?(km|mi|miles)(?![\p{L}/])"#, options: .caseInsensitive) else { return nil }
        var found = Set<Double>()
        for line in text {
            for match in pattern.matches(in: line, range: NSRange(line.startIndex..., in: line)) {
                guard let number = Range(match.range(at: 1), in: line), let unit = Range(match.range(at: 2), in: line),
                      let value = Double(line[number].replacingOccurrences(of: ",", with: ".")) else { continue }
                found.insert(line[unit].lowercased() == "km" ? value : value * 1.609344)
            }
        }
        guard found.count == 1, let only = found.first, only >= 1, only <= 2_000 else { return nil }
        return only
    }

    /// The next event that states one clear distance.
    static func next(_ events: [Event], after now: Date) -> Proposal? {
        events.filter { $0.start > now }.sorted { $0.start < $1.start }.lazy.compactMap { event in
            distanceKm(in: [event.title] + event.text).map {
                Proposal(title: event.title, start: event.start, distanceKm: $0)
            }
        }.first
    }
}
