import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
@Suite("Volvo cars outside the API's markets")
struct VolvoMarketTests {
    @Test("A car whose every resource answers 404 is an error, not an empty reading")
    func unservedVehicle() async throws {
        let api = try await makeAPI()
        do {
            _ = try await api.fetchVehicleState(vin: "LPSVSEDEEMT000001", features: FeatureSelection(enabled: Set(AppFeature.allCases)))
            Issue.record("expected vehicleNotServed")
        } catch let error as VolvoError {
            guard case .vehicleNotServed = error else { Issue.record("\(error)"); return }
            #expect(error.asVehicleServiceError.allowsAutomaticRetry)
            #expect(error.localizedDescription.contains("Volvo"))
        }
    }

    @Test("A partly served car without a name still reads as a Volvo")
    func partlyServedVehicle() async throws {
        let api = try await makeAPI()
        let state = try await api.fetchVehicleState(vin: "PARTLYSERVED00001", features: FeatureSelection(enabled: [.vehicleHealth]))
        #expect(state.model.brand == .volvo)
        #expect(state.maintenance.odometerKm == 1200)
        // The services that answered 404 are named, and the market is not blamed for it.
        let failures = try #require(state.providerReport?.serviceFailures)
        #expect(failures.first { $0.service == "diagnostics" }?.cause == .notFound)
        #expect(!failures.contains { $0.service == "odometer" || $0.cause == .region })
    }

    @Test("Only an answer that names the market is a market limit")
    func explicitRegion() async throws {
        let api = try await makeAPI()
        do {
            _ = try await api.fetchVehicleState(vin: "REGIONREFUSED0001", features: FeatureSelection(enabled: [.vehicleHealth]))
            Issue.record("expected marketNotSupported")
        } catch let error as VolvoError {
            guard case .marketNotSupported = error else { Issue.record("\(error)"); return }
        }
    }

    @Test("A refused permission is named for its own service and the others keep their data")
    func missingPermission() async throws {
        let api = try await makeAPI()
        let state = try await api.fetchVehicleState(vin: "NOTYREACCESS00001", features: FeatureSelection(enabled: [.vehicleHealth, .tyreAndWarnings]))
        #expect(state.maintenance.odometerKm == 1200)
        #expect(state.providerReport?.serviceFailures?.first { $0.service == "tyres" }?.cause == .missingPermission)
    }

    private func makeAPI() async throws -> VolvoAPI {
        let defaults = try #require(UserDefaults(suiteName: "VolvoMarketTests.\(UUID().uuidString)"))
        let api = VolvoAPI(
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)"),
            preferences: PreferencesStore(defaults: defaults),
            backoffs: ProviderBackoffStore(database: VehicleDatabase.inMemory()))
        await api.configure(clientID: "test-client", clientSecret: "test-secret", vccApiKey: "test-key")
        await api.useMarketTransport()
        return api
    }
}

private extension VolvoAPI {
    func useMarketTransport() {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [MarketTransport.self]
        session.invalidateAndCancel()
        session = URLSession(configuration: configuration)
        refreshToken = "fake-stored-refresh-token"
    }
}

private final class MarketTransport: URLProtocol {
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}

    override func startLoading() {
        guard let url = request.url else { return }
        var status = 404
        var body = "{}"
        if url.path.hasSuffix("token.oauth2") {
            status = 200
            body = #"{"access_token":"fake","refresh_token":"fake","expires_in":3600,"token_type":"Bearer"}"#
        } else if url.path.contains("REGIONREFUSED0001") {
            status = 403
            body = #"{"error":{"message":"FORBIDDEN","description":"Not available in this market"}}"#
        } else if url.path.hasSuffix("NOTYREACCESS00001/tyres") {
            status = 403
        } else if url.path.hasSuffix("PARTLYSERVED00001/odometer") || url.path.hasSuffix("NOTYREACCESS00001/odometer") {
            status = 200
            body = #"{"data":{"odometer":{"value":1200,"unit":"km","timestamp":"2026-12-01T10:00:00Z"}}}"#
        }
        let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(body.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }
}
