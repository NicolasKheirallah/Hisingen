import Foundation

enum VehicleLiveUpdate: Equatable, Sendable {
    case connected(activeTransportStreams: Int)
    case battery(VehicleBatteryReading)
    case exterior(ExteriorSnapshot, reportedAt: Date?)
}
