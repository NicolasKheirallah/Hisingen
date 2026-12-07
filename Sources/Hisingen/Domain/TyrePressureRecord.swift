import Foundation

/// One numeric tyre-pressure reading. Warning levels without a pressure value are never
/// stored here: a row only exists when the vehicle reported kilopascals.
struct TyrePressureRecord: Codable, Equatable, Identifiable, Sendable {
    let id: Int64
    let vin: String
    let timestamp: Date
    let position: TyrePosition
    let kilopascals: Double
    let referenceKilopascals: Double?
}
