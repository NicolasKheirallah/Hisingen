import Foundation

/// One hour of whole-home consumption from the grid meter, as Tibber reports it.
struct TibberConsumptionHour: Codable, Equatable, Sendable {
    var start: Date
    var end: Date
    var kwh: Double
    /// What Tibber billed for the hour's energy, taxes included and the grid fee not. `nil` when Tibber gave none.
    var cost: Double? = nil
    var currency: String? = nil
}

/// One hour of production from the home's production metering point, as Tibber reports it. A home
/// without one answers with no hours at all, which stays an empty answer and never becomes zeros.
struct TibberProductionHour: Equatable, Sendable {
    var start: Date
    var end: Date
    var kwh: Double
}

/// One frame of the live stream, reduced to what the card reads. `power` is the grid meter's
/// momentary import in watts and `powerProduction` the production metering point's momentary net
/// production in watts; both are documented on `liveMeasurement` (developer.tibber.com).
struct TibberLiveMeasurement: Equatable, Sendable {
    /// A reading older than this is shown as last known, the same rule the Perific lines use.
    static let staleAfter: TimeInterval = 180

    /// When the meter took the reading, from the frame and not from arrival.
    var observedAt: Date
    var powerW: Double
    /// Net production at the moment, in watts. `nil` when the frame carried none.
    var productionW: Double?
    /// A single-phase home can report on L2 or L3. Keep the meter's phase numbers.
    var phaseCurrentsAmps: [Int: Double] = [:]
    var phaseVoltages: [Int: Double] = [:]
    var accumulatedConsumptionKwh: Double?
    var accumulatedCost: Double?
    var currency: String?

    var importKw: Double { max(0, powerW) / 1_000 }
    var productionKw: Double? { productionW.map { max(0, $0) / 1_000 } }

    func age(now: Date) -> TimeInterval { max(0, now.timeIntervalSince(observedAt)) }
    func isCurrent(now: Date) -> Bool { age(now: now) <= Self.staleAfter }
}
