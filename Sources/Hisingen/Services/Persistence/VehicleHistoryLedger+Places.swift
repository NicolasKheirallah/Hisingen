import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// `named_places`: the reader's own places, shared by every car.
extension VehicleHistoryLedger {
    func namedPlaces() -> [NamedPlace] {
        let query = "SELECT id, name, latitude, longitude, radius_m FROM named_places ORDER BY name COLLATE NOCASE, id;"
        return (try? self.sql.readQuery(sql: query) { _ in } process: { stmt -> [NamedPlace] in
            var result: [NamedPlace] = []
            while try stmt.stepOrThrow() {
                guard let id = stmt.columnText(at: 0), let name = stmt.columnText(at: 1),
                      let latitude = stmt.columnDouble(at: 2), let longitude = stmt.columnDouble(at: 3),
                      let radius = stmt.columnDouble(at: 4) else { continue }
                result.append(NamedPlace(id: id, name: name, latitude: latitude, longitude: longitude,
                                         radiusMeters: radius))
            }
            return result
        }) ?? []
    }

    /// Adds the place, or renames and resizes the one with its id.
    func savePlace(_ place: NamedPlace) -> Bool {
        let name = place.name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, place.radiusMeters > 0 else { return false }
        return (try? self.sql.query(sql: """
        INSERT INTO named_places (id, name, latitude, longitude, radius_m) VALUES (?,?,?,?,?)
        ON CONFLICT(id) DO UPDATE SET name=excluded.name, radius_m=excluded.radius_m;
        """) { stmt in
            try stmt.bindText(place.id, at: 1)
            try stmt.bindText(name, at: 2)
            try stmt.bindDouble(place.latitude, at: 3)
            try stmt.bindDouble(place.longitude, at: 4)
            try stmt.bindDouble(place.radiusMeters, at: 5)
            try stmt.executeUpdate()
        } process: { _ in }) != nil
    }

    func deletePlace(id: String) -> Bool {
        (try? self.sql.query(sql: "DELETE FROM named_places WHERE id = ?;") { stmt in
            try stmt.bindText(id, at: 1)
            try stmt.executeUpdate()
        } process: { _ in }) != nil
    }
}
