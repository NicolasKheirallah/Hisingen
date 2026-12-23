import Foundation

/// The first loadpoint of an evcc instance, as `GET /api/state` reports it. Read only: Hisingen
/// sends evcc nothing, so evcc stays the only controller of its charger.
struct EvccLoadpoint: Equatable, Sendable {
    var title: String
    var connected: Bool
    var charging: Bool
    var chargePowerW: Double
    /// Energy of the current session.
    var chargedEnergyWh: Double
    /// `nil` when evcc does not know the car's charge level.
    var vehicleSoc: Double?
    /// evcc's own word: `off`, `smart` or `now`, or an older release's name.
    var mode: String

    private struct Payload: Decodable {
        struct Loadpoint: Decodable {
            let title: String?
            let connected: Bool
            let charging: Bool
            let chargePower: Double
            let chargedEnergy: Double?
            let vehicleSoc: Double?
            let mode: String?
        }
        let loadpoints: [Loadpoint]
    }

    private struct Wrapped: Decodable { let result: Payload }

    /// Releases differ on whether the state sits under `result`, so both shapes are read.
    static func first(in data: Data) -> EvccLoadpoint? {
        let decoder = JSONDecoder()
        guard data.count <= 2_000_000,
              let payload = (try? decoder.decode(Wrapped.self, from: data))?.result
                ?? (try? decoder.decode(Payload.self, from: data)),
              let point = payload.loadpoints.first,
              point.chargePower.isFinite else { return nil }
        return EvccLoadpoint(
            title: point.title ?? "",
            connected: point.connected,
            charging: point.charging,
            chargePowerW: max(0, point.chargePower),
            chargedEnergyWh: max(0, point.chargedEnergy ?? 0),
            vehicleSoc: point.vehicleSoc.flatMap { $0 > 0 && $0 <= 100 ? $0 : nil },
            mode: point.mode ?? "")
    }
}
