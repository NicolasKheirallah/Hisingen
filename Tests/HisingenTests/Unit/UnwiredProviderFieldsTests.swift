import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct UnwiredProviderFieldsTests {
    private let vin = "YSMVSEDE6PL147228"

    @Test("Polestar Data Portal maps metaEventId into SnapshotFreshness and preserves it across merges")
    func portalMapsAndMergesMetaEventIDs() throws {
        let battery = try JSONDecoder().decode(
            PolestarDataPortalBatteryDTO.self,
            from: Data("""
            {"vin": "\(vin)", "timestamp": {"seconds": "1716300100", "nanos": 0},
             "batteryChargeLevelPercentage": 80.0,
             "chargingStatusV2": "CHARGING_STATUS_V2_IDLE",
             "metaReceivedAt": "2024-05-21T14:01:40Z",
             "metaEventId": "evt-battery-101"}
            """.utf8)
        )
        let location = try JSONDecoder().decode(
            PolestarDataPortalLocationDTO.self,
            from: Data("""
            {"vin": "\(vin)", "timestamp": {"seconds": "1716300090", "nanos": 0},
             "latitude": 57.7089, "longitude": 11.9746,
             "metaReceivedAt": "2024-05-21T14:01:35Z",
             "metaEventId": "evt-location-202"}
            """.utf8)
        )
        let now = Date(timeIntervalSince1970: 1_716_300_200)
        let bundle = PolestarPortalTelemetryBundle(
            battery: battery, exterior: nil, health: nil, availability: nil,
            odometer: nil, location: location, parkingClimatization: nil, preCleaning: nil,
            targetSoc: nil, ampLimit: nil, chargeLocations: nil, globalChargeTimer: nil,
            parkingClimateTimer: nil, chargeNow: nil
        )

        let first = PolestarPortalSnapshotAssembler.assembleVehicleState(
            vin: vin, bundle: bundle, weather: nil, now: now, timeZone: .gmt
        )
        #expect(first.freshness.metaEventIDs?[.battery] == "evt-battery-101")
        #expect(first.freshness.metaEventIDs?[.charging] == "evt-battery-101")
        #expect(first.freshness.metaEventIDs?[.location] == "evt-location-202")
        #expect(first.freshness.metaEventIDs?[.odometer] == nil)

        let updatedBattery = try JSONDecoder().decode(
            PolestarDataPortalBatteryDTO.self,
            from: Data("""
            {"vin": "\(vin)", "timestamp": {"seconds": "1716300300", "nanos": 0},
             "batteryChargeLevelPercentage": 81.0,
             "chargingStatusV2": "CHARGING_STATUS_V2_CHARGING",
             "metaEventId": "evt-battery-303"}
            """.utf8)
        )
        let secondBundle = PolestarPortalTelemetryBundle(
            battery: updatedBattery, exterior: nil, health: nil, availability: nil,
            odometer: nil, location: nil, parkingClimatization: nil, preCleaning: nil,
            targetSoc: nil, ampLimit: nil, chargeLocations: nil, globalChargeTimer: nil,
            parkingClimateTimer: nil, chargeNow: nil
        )
        let second = PolestarPortalSnapshotAssembler.assembleVehicleState(
            vin: vin, bundle: secondBundle, weather: nil,
            now: now.addingTimeInterval(200), timeZone: .gmt
        )

        let merged = second.mergingLastKnown(from: first, features: FeatureSelection(enabled: Set(AppFeature.allCases)))
        #expect(merged.freshness.metaEventIDs?[.battery] == "evt-battery-303")
        #expect(merged.freshness.metaEventIDs?[.location] == "evt-location-202")
    }

    @Test("APIDiagnosticLogStore extracts error.requestId and APIDiagnosticInspectorFilter matches it")
    func diagnosticLogExtractsProviderRequestID() async {
        let store = APIDiagnosticLogStore(persistsToDisk: false)
        let url = URL(string: "https://pc-api.polestar.com/v1/vehicles/\(vin)/telemetry/battery")!
        let request = URLRequest(url: url)
        let errorPayload = Data("""
        {"error": {"code": "DATA_NOT_AVAILABLE", "message": "No telemetry", "httpStatus": 404, "requestId": "req-portal-98765"}}
        """.utf8)

        await store.record(
            provider: .polestar, request: request, operation: "Data Portal: /telemetry/battery",
            scope: .vehicle(vin), statusCode: 404, responseBytes: errorPayload.count,
            responseData: errorPayload, startedAt: Date()
        )

        let entries = await store.snapshot()
        #expect(entries.count == 1)
        #expect(entries.first?.providerRequestID == "req-portal-98765")
        #expect(entries.first?.omittingPayload().providerRequestID == "req-portal-98765")

        var filter = APIDiagnosticInspectorFilter()
        filter.query = "req-portal-98765"
        #expect(filter.apply(to: entries).count == 1)

        // Sensitive OAuth responses must never extract or retain providerRequestID from the body.
        let tokenURL = URL(string: "https://pc-api.polestar.com/oauth/token")!
        await store.record(
            provider: .polestar, request: URLRequest(url: tokenURL), operation: "Data Portal: /oauth/token",
            scope: .account, statusCode: 401, responseBytes: errorPayload.count,
            responseData: errorPayload, startedAt: Date()
        )
        let allEntries = await store.snapshot()
        #expect(allEntries.last?.providerRequestID == nil)
    }

    @Test("VolvoVehicleDetailsDTO decodes numberOfDoors from top level or specifications and merges cleanly")
    func volvoDecodesAndMergesNumberOfDoors() throws {
        let topLevelJSON = Data("""
        {"vin": "YV1TEST1234567890", "modelYear": 2025, "fuelType": "ELECTRIC", "numberOfDoors": 5}
        """.utf8)
        let topLevel = try JSONDecoder().decode(VolvoVehicleDetailsDTO.self, from: topLevelJSON)
        #expect(topLevel.numberOfDoors == 5)

        let nestedJSON = Data("""
        {"vin": "YV1TEST1234567890", "specifications": {"numberOfSeats": 5, "numberOfDoors": 4}}
        """.utf8)
        let nested = try JSONDecoder().decode(VolvoVehicleDetailsDTO.self, from: nestedJSON)
        #expect(nested.numberOfDoors == 4)
        #expect(nested.specifications?.numberOfSeats == 5)

        let previous = VehicleIdentitySnapshot(availability: .available, vin: "YV1TEST1234567890", numberOfDoors: 5)
        let incoming = VehicleIdentitySnapshot(availability: .available, vin: "YV1TEST1234567890", numberOfDoors: nil)
        let allFeatures = FeatureSelection(enabled: Set(AppFeature.allCases))
        let merged = incoming.merging(
            previous: previous,
            policy: SnapshotMergePolicy(
                features: allFeatures,
                refreshedFeatures: nil,
                failedFeatures: [],
                isCommandLocked: false,
                fetchedAt: Date()
            ),
            imageBackfill: .empty
        )
        #expect(merged.numberOfDoors == 5)
        #expect(incoming.overlayingGaps(from: previous).numberOfDoors == 5)
    }
}
