import Foundation

extension VolvoAPI {
    func fetchEnergyCapabilitiesImplementation(vin: String) async throws -> VolvoEnergyCapabilitiesDTO? {
        try await optional(enabled: true, key: "energy-capabilities", vin: vin) {
            try await self.get("/energy/v2/vehicles/\(Self.encodePathComponent(vin))/capabilities", scope: .vehicle(vin))
        }
    }

    func fetchEnergyCapabilities(vin: String) async throws -> VolvoEnergyCapabilitiesDTO? {
        try await fetchEnergyCapabilitiesImplementation(vin: vin)
    }
}
