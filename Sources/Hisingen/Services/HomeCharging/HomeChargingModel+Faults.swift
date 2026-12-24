import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension HomeChargingModel {
    /// Keeps the fault log current from one charger's reading. Phases are remembered between
    /// readings because a charger stops drawing current as it faults.
    func noteFaults(_ telemetry: HomeChargerTelemetry, pairing: HomeChargingPairing) {
        let chargerID = pairing.chargerID
        if let reading = telemetry.phases {
            let drawing = reading.value.enumerated()
                .filter { $0.element.volts >= HomeChargerPhase.energisedVolts && $0.element.amps >= 1 }
                .map { $0.offset + 1 }
            if !drawing.isEmpty { drawnPhases[chargerID] = (drawing, reading.timestamp) }
        }
        guard let status = telemetry.status else { return }
        let phases = drawnPhases[chargerID].flatMap { drawn in
            abs(status.timestamp.timeIntervalSince(drawn.at)) <= HomeChargerTelemetry.defaultStaleAfter
                ? drawn.phases : nil
        }
        var log = faultLog
        if log.observe(chargerID: chargerID, chargerName: pairing.chargerName, status: status.value,
                       phases: phases, at: status.timestamp) {
            faultLog = log
            store.faultLog = log
        }
    }
}
