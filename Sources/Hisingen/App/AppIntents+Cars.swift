import AppIntents
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// A car as Siri and Shortcuts see it. The identifier is the VIN, which never leaves this Mac,
/// so picking a car cannot be confused by two that share a nickname.
///
/// Intents take this beside their older free-text `vehicle` parameter, which stays so saved
/// shortcuts keep working. A picked car wins over the text.
struct CarEntity: AppEntity {
    static let typeDisplayRepresentation: TypeDisplayRepresentation = "Car"
    static let defaultQuery = CarEntityQuery()

    let id: String
    let name: String
    let detail: String

    var displayRepresentation: DisplayRepresentation {
        DisplayRepresentation(title: "\(name)", subtitle: "\(detail)")
    }
}

struct CarEntityQuery: EntityStringQuery {
    @MainActor
    func entities(for identifiers: [CarEntity.ID]) async throws -> [CarEntity] {
        CarCatalog.cars().filter { identifiers.contains($0.id) }
    }

    @MainActor
    func entities(matching string: String) async throws -> [CarEntity] {
        CarCatalog.matching(string, in: CarCatalog.cars())
    }

    @MainActor
    func suggestedEntities() async throws -> [CarEntity] {
        CarCatalog.cars()
    }
}

@MainActor
enum CarCatalog {
    static func cars(preferences: PreferencesStore = .shared,
                     stateStore: VehicleStateStore = AutomationHandoff.sharedStateStore) -> [CarEntity] {
        let vins = CommandLineSession.configuredVehicles(preferences: preferences)
            .filter { !preferences.isVehicleDetached($0) }
        let named = vins.map { vin -> (vin: String, name: String, model: String) in
            let snapshot = stateStore.snapshot(for: vin)
            let brand = VehicleBrandResolver.brand(for: vin, snapshotBrand: snapshot?.model.brand, preferences: preferences)
            let model = snapshot?.identity.modelName ?? brand.displayName
            // Privacy Mode: a nickname can be a plate or a person's name.
            let nickname = preferences.privacyRedactionEnabled ? "" : preferences.vehicleNickname(for: vin)
            return (vin, nickname.isEmpty ? model : nickname, model)
        }
        let counts = Dictionary(named.map { ($0.name.lowercased(), 1) }, uniquingKeysWith: +)
        return named.enumerated().map { index, car in
            let ending = preferences.privacyRedactionEnabled ? String(index + 1) : String(car.vin.suffix(4))
            // Two cars with one name would be read out identically, so both say how to tell them apart.
            let shared = (counts[car.name.lowercased()] ?? 0) > 1
            return CarEntity(id: car.vin, name: shared ? "\(car.name) (\(ending))" : car.name,
                             detail: preferences.privacyRedactionEnabled ? car.model : "\(car.model) · \(ending)")
        }
    }

    static func matching(_ text: String, in cars: [CarEntity]) -> [CarEntity] {
        let query = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !query.isEmpty else { return cars }
        return cars.filter {
            $0.name.localizedCaseInsensitiveContains(query) || $0.detail.localizedCaseInsensitiveContains(query)
                || $0.id.localizedCaseInsensitiveCompare(query) == .orderedSame
        }
    }
}
