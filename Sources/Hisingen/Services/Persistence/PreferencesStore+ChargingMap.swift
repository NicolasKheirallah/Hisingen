import Foundation

extension PreferencesStore {
    /// Lowercased names of places kept off the charging map.
    var chargingMapPrivatePlaces: Set<String> {
        get { Set(d.stringArray(forKey: "charging_map_private_places") ?? []) }
        set { d.set(newValue.sorted(), forKey: "charging_map_private_places") }
    }
}
