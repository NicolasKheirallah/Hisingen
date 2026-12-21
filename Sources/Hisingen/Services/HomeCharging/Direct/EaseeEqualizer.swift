import Foundation
@testable import HisingenDomain

extension EaseeProvider {
    func equalizers() async throws -> [HouseMeter] {
        let data = try await session.data("GET", path: "/api/accounts/products")
        return try Self.equalizers(from: data)
    }

    static func equalizers(from data: Data) throws -> [HouseMeter] {
        struct Product: Decodable {
            let id: String
            let name: String?
        }
        struct Site: Decodable {
            let equalizers: [Product]?
        }
        guard let sites = try? JSONDecoder().decode([Site].self, from: data) else {
            throw DirectChargerError.malformedResponse
        }
        var seen = Set<String>()
        return sites.flatMap { $0.equalizers ?? [] }.compactMap { product in
            let id = product.id.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !id.isEmpty, seen.insert(id).inserted else { return nil }
            let name = product.name?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return HouseMeter(id: id, name: name.isEmpty || name == id ? id : "\(name) (\(id))",
                              timeZoneIdentifier: nil, equalizer: true)
        }
    }

    func equalizerReading(id: String) async throws -> HouseMeterReading {
        let data = try await session.data("GET", path: "/state/\(Self.pathComponent(id))/observations",
                                          query: [URLQueryItem(name: "ids", value: "31,32,33,34,35,36,40,41")])
        return try Self.equalizerReading(from: data)
    }

    static func equalizerReading(from data: Data) throws -> HouseMeterReading {
        let json = try? JSONSerialization.jsonObject(with: data)
        let wrapped = (json as? [String: Any])?["observations"]
        guard let rows = (wrapped ?? json) as? [[String: Any]] else { throw DirectChargerError.malformedResponse }
        var values: [Int: Double] = [:]
        var timestamps: [Date] = []
        for row in rows {
            guard let raw = LooseJSON.double(row["id"]), let id = Int(exactly: raw),
                  let value = LooseJSON.double(row["value"]), value.isFinite else { continue }
            values[id] = value
            if (id == 40 || id == 41), let stamp = row["timestamp"] as? String,
               let date = DirectChargerDates.parse(stamp) {
                timestamps.append(date)
            }
        }
        guard let date = timestamps.max(), let imported = values[40], let exported = values[41],
              imported >= 0, exported >= 0 else { throw DirectChargerError.malformedResponse }
        let phases = (31...33).compactMap { id -> HouseMeterPhase? in
            guard let amps = values[id], let volts = values[id + 3], volts > 0 else { return nil }
            return HouseMeterPhase(amps: amps, volts: volts)
        }
        return HouseMeterReading(observedAt: date, phases: phases, activeWatts: (imported - exported) * 1_000)
    }
}
