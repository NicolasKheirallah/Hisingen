import Foundation

struct VehicleMetricRecord: Identifiable, Equatable, Sendable {
    let id: Int64
    let vin: String
    let timestamp: Date
    let metric: String
    let value: Double?
    let text: String?
    let ref: String?
}

/// The split of energy used since a charge, in watt-hours, as stored in the metric log.
struct EnergyBreakdownSample: Codable, Equatable, Sendable {
    var driving: Double
    var climate: Double
    var battery: Double
    var other: Double

    var total: Double { driving + climate + battery + other }
}
