import Foundation
@testable import HisingenDomain

extension HistoryWorkspace {
    func chargingSpeeds(vin: String, capacityKwh: Double) async -> ChargingSpeedHistory {
        let database = database
        return await Task.detached(priority: .utility) {
            database.charging.chargingSpeeds(vin: vin, capacityKwh: capacityKwh)
        }.value
    }
}

extension ChargingSessionLedger {
    /// How many recent sessions the speed estimate reads.
    static let speedSessionLimit = 30

    func chargingSpeeds(vin: String, capacityKwh: Double) -> ChargingSpeedHistory {
        ChargingSpeedHistory.measure(
            recentChargingSessions(for: vin, limit: Self.speedSessionLimit)
                .filter { $0.place == .home }
                .map { (session: $0, samples: chargingSamples(for: $0.id)) },
            capacityKwh: capacityKwh)
    }
}
