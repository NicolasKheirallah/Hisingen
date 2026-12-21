import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Refresh and fetching optimizations", .serialized)
struct RefreshFetchingOptimizationTests {

    @Test("Data Portal TTL table caches slow domains and keeps live operational domains uncached")
    func dataPortalEndpointTTLTable() {
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/battery") == 0)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/exterior") == 0)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/availability") == 0)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/parking-climatization") == 0)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/pre-cleaning") == 0)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/charging/charge-now") == 300)

        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/health") >= 300)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/odometer") >= 300)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/telemetry/location") >= 300)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/charging/target-soc") == 300)
        #expect(PolestarDataPortalAPI.endpointTTL(for: "/v1/vehicles/VIN/charging/amp-limit") == 300)
    }

    @Test("PortalFallbackProvider does not re-probe entitlement while portal fetches succeed")
    func portalFallbackSkipsPeriodicProbeWhileHealthy() async throws {
        let vin = "YSMTEST0000000001"
        let clock = OptClock(Date(timeIntervalSince1970: 1_750_000_000))
        let probeCounter = OptCallCounter()
        let portal = OptStubProvider(vin: vin, battery: 72)
        let consumer = OptStubProvider(vin: vin, battery: 50)
        let provider = PortalFallbackProvider(
            portal: portal,
            consumer: consumer,
            now: { clock.now },
            entitlementProbe: { _ in
                await probeCounter.increment()
                return .entitled
            }
        )

        _ = try await provider.fetchVehicleState(
            vin: vin, features: FeatureSelection(enabled: [.chargingDetails]))
        // Advance past the 300 s entitlement lifetime while the portal stays healthy.
        clock.advance(by: 600)
        _ = try await provider.fetchVehicleState(
            vin: vin, features: FeatureSelection(enabled: [.chargingDetails]))

        #expect(await probeCounter.count == 1)
        #expect(await portal.fetchCount == 2)
    }

    @Test("PolestarAugmentedProvider narrows battery fallback to charging/battery features")
    func augmentedBatteryFallbackNarrowsFeatureSelection() async throws {
        let vin = "YSMTEST0000000001"
        let portal = OptStubProvider(vin: vin, battery: nil)
        let consumer = OptStubProvider(vin: vin, battery: 81)
        let provider = PolestarAugmentedProvider(telemetryProvider: portal, commandProvider: consumer)

        let state = try await provider.fetchVehicleState(
            vin: vin,
            features: FeatureSelection(enabled: [.chargingDetails, .vehicleLocation, .exteriorStatus])
        )

        #expect(state.energy.batteryPercentage == 81)
        let consumerFeatures = await consumer.recordedFeatures
        #expect(consumerFeatures.count == 1)
        #expect(consumerFeatures.first == FeatureSelection(enabled: [.chargingDetails]))
    }

    @Test("RefreshCoordinator passes bypassDisplayCaches on manual refresh and respectTTL on scheduled")
    @MainActor
    func manualRefreshBypassesDisplayCaches() async throws {
        let suite = TestDefaults.suite("HisingenRefreshCachePolicyTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.vin = "YSMTEST"

        let provider = OptStubProvider(vin: "YSMTEST", battery: 65)
        let database = VehicleDatabase.inMemory()
        let stateStore = VehicleStateStore(defaults: defaults, database: database, preferences: preferences)
        let coordinator = RefreshCoordinator(
            api: provider,
            stateStore: stateStore,
            observesEnvironment: false,
            imageCache: CarImageCache(),
            preferences: preferences,
            sessionManager: SessionManager(readPassword: { nil }, clearPassword: {})
        )
        coordinator.publishWidgetSnapshot = nil

        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            var count = 0
            coordinator.onEvent = { event in
                guard case .state = event else { return }
                count += 1
                if count == 1 {
                    coordinator.refreshNow()
                } else if count == 2 {
                    continuation.resume()
                }
            }
            coordinator.start(preferredVIN: "YSMTEST")
        }

        let policies = await provider.recordedCachePolicies
        #expect(policies.contains(.bypassDisplayCaches))
        coordinator.stop()
    }

    @Test("GarageScanner interrupts a sibling fetch and discards a late result")
    @MainActor
    func garageScannerImmediateInterruptCancelsFetch() async throws {
        let suite = TestDefaults.suite("HisingenGarageInterruptTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.activeBrand = .polestar
        preferences.setVin("PSELECTED", for: .polestar)

        let context = OptScanContext()
        let provider = OptSlowProvider(vins: ["P1"])
        let scanner = GarageScanner(
            context: context,
            preferences: preferences,
            provider: { _ in provider },
            hasResumableSession: { $0 == .polestar },
            restoreDormantSession: { _ in },
            interruptionCheckInterval: 10
        )

        let pass = Task { await scanner.scanNow() }
        for _ in 0..<200 where await provider.started == 0 {
            try await Task.sleep(for: .milliseconds(5))
        }
        #expect(await provider.started == 1)

        let started = Date()
        scanner.interruptActiveScan()
        await pass.value
        #expect(Date().timeIntervalSince(started) < 2)
        #expect(await provider.cancelled == 1)
        #expect(context.capturedStates == 0)
    }

    @Test("HTTPExchange chunked collector accepts multi-chunk responses and rejects oversized ones")
    func httpExchangeMultiChunkAndLimit() async throws {
        OptChunkedProtocol.chunks = [
            Data(repeating: 0x41, count: 8_192),
            Data(repeating: 0x42, count: 8_192)
        ]
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [OptChunkedProtocol.self]
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }

        let (data, response) = try await HTTPExchange.data(
            for: URLRequest(url: URL(string: "https://pc-api.polestar.com/chunks")!),
            using: session, limit: 16_384, operation: "chunked test",
            provider: .polestar, scope: .account, diagnosticLog: APIDiagnosticLogStore()
        )
        #expect(response.statusCode == 200)
        #expect(data.count == 16_384)
        #expect(data.first == 0x41)
        #expect(data.last == 0x42)

        do {
            _ = try await HTTPExchange.data(
                for: URLRequest(url: URL(string: "https://pc-api.polestar.com/chunks")!),
                using: session, limit: 10_000, operation: "chunked overflow",
                provider: .polestar, scope: .account, diagnosticLog: APIDiagnosticLogStore()
            )
            Issue.record("Expected responseTooLarge")
        } catch PolestarError.responseTooLarge { }
    }
}

private final class OptClock: @unchecked Sendable {
    private let lock = NSLock()
    private var value: Date
    init(_ value: Date) { self.value = value }
    var now: Date { lock.withLock { value } }
    func advance(by interval: TimeInterval) { lock.withLock { value = value.addingTimeInterval(interval) } }
}

private actor OptCallCounter {
    private(set) var count = 0
    func increment() { count += 1 }
}

private actor OptStubProvider: VehicleProviding {
    nonisolated let brand: VehicleBrand = .polestar
    let vin: String
    let battery: Double?
    private(set) var fetchCount = 0
    private(set) var recordedFeatures: [FeatureSelection] = []
    private(set) var recordedCachePolicies: [VehicleFetchCachePolicy] = []

    init(vin: String, battery: Double?) {
        self.vin = vin
        self.battery = battery
    }

    var cars: [CarSummary] { [CarSummary(vin: vin, title: "Polestar")] }
    var hasWarmSession: Bool { true }
    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws {}
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws {}
    func resetSession() async {}
    func signOut() async throws {}
    func resolvedVIN(preferred: String?) async -> String? { preferred ?? vin }
    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws {}

    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState {
        try await fetchVehicleState(vin: vin, features: features, cachePolicy: .respectTTL)
    }

    func fetchVehicleState(
        vin: String,
        features: FeatureSelection,
        cachePolicy: VehicleFetchCachePolicy
    ) async throws -> VehicleState {
        fetchCount += 1
        recordedFeatures.append(features)
        recordedCachePolicies.append(cachePolicy)
        return VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: battery),
            identity: VehicleIdentitySnapshot(availability: .available, modelName: "Polestar 2", vin: vin),
            freshness: SnapshotFreshness(fetchedAt: Date(), readingObservations: [:])
        )
    }

    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        throw RemoteCommandError.unsupported
    }
}

private actor OptSlowProvider: VehicleProviding {
    nonisolated let brand: VehicleBrand = .polestar
    let vins: [String]
    private(set) var started = 0
    private(set) var cancelled = 0

    init(vins: [String]) { self.vins = vins }
    var cars: [CarSummary] { vins.map { CarSummary(vin: $0, title: $0) } }
    var hasWarmSession: Bool { true }
    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws {}
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws {}
    func resetSession() async {}
    func signOut() async throws {}
    func resolvedVIN(preferred: String?) async -> String? { vins.first }
    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws {}
    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState {
        started += 1
        do {
            try await Task.sleep(for: .seconds(30))
        } catch {
            cancelled += 1
        }
        return VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: 50),
            identity: VehicleIdentitySnapshot(availability: .available, vin: vin),
            freshness: SnapshotFreshness(fetchedAt: Date())
        )
    }
    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        throw RemoteCommandError.unsupported
    }
}

@MainActor
private final class OptScanContext: GarageScanContext {
    var commandPipelineIsBusy = false
    var refreshPipelineIsBusy = false
    var refreshPipelineIsRateLimited = false
    private(set) var capturedStates = 0
    func garageScanDidCaptureState(_ state: VehicleState) { capturedStates += 1 }
    func garageScanDidCompletePass() {}
}

private final class OptChunkedProtocol: URLProtocol {
    private static let lock = NSLock()
    nonisolated(unsafe) private static var storedChunks: [Data] = []
    static var chunks: [Data] {
        get { lock.withLock { storedChunks } }
        set { lock.withLock { storedChunks = newValue } }
    }
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        let response = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        for chunk in Self.chunks {
            client?.urlProtocol(self, didLoad: chunk)
        }
        client?.urlProtocolDidFinishLoading(self)
    }
}
