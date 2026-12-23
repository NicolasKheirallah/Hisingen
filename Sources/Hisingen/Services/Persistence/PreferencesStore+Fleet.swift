import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    static let vehicleGroupsKey = "vehicle_groups_v1"
    static let fleetRunsKey = "fleet_runs_v1"
    static let retainedFleetRuns = 5

    var vehicleGroups: [VehicleGroup] {
        get { decoded(Self.vehicleGroupsKey) ?? [] }
        set { d.set(try? JSONEncoder().encode(newValue), forKey: Self.vehicleGroupsKey) }
    }

    /// Newest first.
    var fleetRuns: [FleetRun] {
        get { decoded(Self.fleetRunsKey) ?? [] }
        set {
            d.set(try? JSONEncoder().encode(Array(newValue.prefix(Self.retainedFleetRuns))),
                  forKey: Self.fleetRunsKey)
        }
    }

    /// Drops one car from every group and run, or all of both when `vin` is nil.
    func removeFleetData(vin: String?) {
        guard let vin else {
            d.removeObject(forKey: Self.vehicleGroupsKey)
            d.removeObject(forKey: Self.fleetRunsKey)
            return
        }
        let key = vin.normalizedVIN
        guard !key.isEmpty else { return }
        vehicleGroups = vehicleGroups.map { group in
            var group = group
            group.vins.removeAll { $0.normalizedVIN == key }
            return group
        }
        fleetRuns = fleetRuns.compactMap { run in
            var run = run
            run.entries.removeAll { $0.vin.normalizedVIN == key }
            return run.entries.isEmpty ? nil : run
        }
    }

    private func decoded<Value: Decodable>(_ key: String) -> Value? {
        d.data(forKey: key).flatMap { try? JSONDecoder().decode(Value.self, from: $0) }
    }

    /// Off until the reader turns it on.
    var tripPurposeSuggestionsEnabled: Bool {
        get { d.bool(forKey: "trip_purpose_suggestions_enabled") }
        set { d.set(newValue, forKey: "trip_purpose_suggestions_enabled") }
    }

    /// Named places whose trips are never suggested.
    var tripSuggestionExcludedPlaces: Set<String> {
        get { Set(d.stringArray(forKey: "trip_suggestion_excluded_places") ?? []) }
        set { d.set(newValue.sorted(), forKey: "trip_suggestion_excluded_places") }
    }
}
