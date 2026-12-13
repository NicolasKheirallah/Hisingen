import Foundation

extension VolvoAPI {
    func fetchEnergyCapabilitiesImplementation(vin: String) async throws -> VolvoEnergyCapabilitiesDTO? {
        if let cached = capabilityCache[vin], cached.expiresAt > Date() { return cached.value }
        let subject = Self.endpointBackoffSubject("energy-capabilities", vin: vin)
        if let until = backoffs.blockedUntil(subject), until > Date() { return nil }
        do {
            let caps: VolvoEnergyCapabilitiesDTO = try await get("/energy/v2/vehicles/\(Self.encodePathComponent(vin))/capabilities",
                                                                 scope: .vehicle(vin))
            capabilityCache[vin] = (caps, Date().addingTimeInterval(3_600))
            backoffs.unblock(subject)
            return caps
        } catch {
            guard let standDown = Self.optionalStandDown(for: error) else { throw error }
            backoffs.block(subject, until: Date().addingTimeInterval(standDown.duration), reason: nil)
            logger.warning("Volvo energy capabilities unavailable: \(String(describing: error), privacy: .public)")
            return nil
        }
    }


    func fetchEnergyCapabilities(vin: String) async throws -> VolvoEnergyCapabilitiesDTO? {
        try await fetchEnergyCapabilitiesImplementation(vin: vin)
    }
}
