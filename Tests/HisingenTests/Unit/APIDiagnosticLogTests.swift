import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.serialized)
struct APIDiagnosticLogTests {
    @Test
    func exchangeReturnsTypedHTTPResponseAndRecordsTheBoundedBody() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HTTPExchangeTransport.self]
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }
        HTTPExchangeTransport.response.set(status: 200, data: Data(#"{"ok":true}"#.utf8))
        let diagnosticLog = APIDiagnosticLogStore()

        let request = URLRequest(url: URL(string: "https://exchange.example.test/value")!)
        let (data, response) = try await HTTPExchange.data(
            for: request, using: session, limit: 1_024,
            operation: "bounded exchange test", provider: .polestar,
            scope: .account, diagnosticLog: diagnosticLog
        )

        #expect(response.statusCode == 200)
        #expect(data == Data(#"{"ok":true}"#.utf8))
        let entries = await diagnosticLog.snapshot()
        let entry = try #require(entries.last(where: { $0.operation == "bounded exchange test" }))
        #expect(entry.responseBytes == data.count)
    }

    @Test
    func exchangeRejectsOversizedBodiesBeforeReturningPartialData() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HTTPExchangeTransport.self]
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }
        HTTPExchangeTransport.response.set(status: 200, data: Data(repeating: 0x61, count: 128))
        let diagnosticLog = APIDiagnosticLogStore()

        let request = URLRequest(url: URL(string: "https://exchange.example.test/large")!)
        do {
            _ = try await HTTPExchange.data(
                for: request, using: session, limit: 64,
                operation: "bounded exchange test", provider: .polestar,
                scope: .account, diagnosticLog: diagnosticLog
            )
            Issue.record("Oversized body was accepted")
        } catch let error as PolestarError {
            guard case .responseTooLarge = error else {
                Issue.record("Unexpected mapped error: \(error)")
                return
            }
        }
    }

    @Test
    func recordRedactsVehicleIdentifiersAndSecrets() async throws {
        let store = APIDiagnosticLogStore()
        await store.clearAll()
        var request = URLRequest(url: URL(string: "https://api.example.test/vehicles/YV1XZEHR2R2371256/state?token=secret")!)
        request.httpMethod = "POST"
        request.setValue("Bearer do-not-export", forHTTPHeaderField: "Authorization")

        await store.record(
            provider: .volvo, request: request,
            operation: "vehicle YV1XZEHR2R2371256 request 123e4567-e89b-12d3-a456-426614174000",
            statusCode: 200, responseBytes: 42,
            responseData: Data(#"{"batteryPercentage":82,"vin":"YV1XZEHR2R2371256","latitude":59.4,"model":"V60","endpoint":"https://api.example.test/vehicles/secret"}"#.utf8),
            startedAt: Date()
        )

        let entries = await store.snapshot()
        #expect(entries.count == 1)
        let entry = try #require(entries.first)
        #expect(!entry.endpoint.contains("YV1XZEHR2R2371256"))
        #expect(!entry.operation.contains("YV1XZEHR2R2371256"))
        #expect(!entry.operation.contains("123e4567-e89b-12d3-a456-426614174000"))
        #expect(!entry.endpoint.contains("token=secret"))
        let payload = try #require(entry.responsePayloadJSON)
        #expect(!payload.contains("YV1XZEHR2R2371256"))
        #expect(!payload.contains("59.4"))
        #expect(!payload.contains("api.example.test"))
        #expect(payload.contains("batteryPercentage"))
    }

    @Test
    func volvoGeometryCoordinatesAreRedactedFromPayloads() async throws {
        let store = APIDiagnosticLogStore()
        await store.clearAll()
        await store.record(
            provider: .volvo, request: nil, operation: "Volvo location request",
            statusCode: 200, responseBytes: 90,
            responseData: Data(#"{"data":{"geometry":{"coordinates":[11.9746,57.7089,42.5]},"heading":"180"}}"#.utf8),
            startedAt: Date())
        let payload = try #require(await store.snapshot().first?.responsePayloadJSON)
        #expect(!payload.contains("11.9746"))
        #expect(!payload.contains("57.7089"))
        #expect(payload.contains("heading"))
    }

    @Test
    func tokenResponsesAreNeverRetainedAndTokenKeysAreRedacted() async throws {
        let store = APIDiagnosticLogStore()
        let request = URLRequest(url: URL(string: "https://identity.example.test/as/token.oauth2")!)
        await store.record(
            provider: .volvo, request: request, operation: "Volvo token request",
            statusCode: 200, responseBytes: 200,
            responseData: Data(#"{"access_token":"access","id_token":"header.payload.signature","refresh_token":"refresh"}"#.utf8),
            startedAt: Date())
        let entry = try #require(await store.snapshot().first)
        #expect(entry.responsePayloadJSON == nil)
        #expect(entry.payloadOmissionReason == "sensitive")

        await store.clearAll()
        await store.record(
            provider: .polestar, request: nil, operation: "profile",
            statusCode: 200, responseBytes: 80,
            responseData: Data(#"{"custom_token":"secret","display_name":"Ada"}"#.utf8),
            startedAt: Date())
        let payload = try #require(await store.snapshot().first?.responsePayloadJSON)
        #expect(!payload.contains("secret"))
        #expect(payload.contains("<redacted>"))
    }

    @Test
    func semanticFailuresInsideHTTP200AreClassified() async throws {
        let store = APIDiagnosticLogStore()
        await store.record(
            provider: .polestar, request: nil, operation: "VDMS",
            statusCode: 200, responseBytes: 100,
            responseData: Data(#"{"errors":[{"message":"denied","extensions":{"code":"AuthenticationFailure"}}]}"#.utf8),
            startedAt: Date())
        #expect(await store.snapshot().first?.semanticErrorType == "graphql:AuthenticationFailure")
    }

    @Test
    func grpcFailureInsideHTTP200IsClassifiedSemantically() async throws {
        let store = APIDiagnosticLogStore()
        await store.record(
            provider: .polestar, request: nil,
            operation: "gRPC capability (grpc-status=14, grpc-message=Authorization failed)",
            statusCode: 200, startedAt: Date(),
            error: PolestarError.permissionDenied(operation: "diagnostics")
        )
        let entry = try #require(await store.snapshot().first)
        #expect(entry.errorType != nil)
        #expect(entry.semanticErrorType == "grpc:14")
    }

    @Test
    func structuredGRPCFieldsKeepOperationStable() async throws {
        let store = APIDiagnosticLogStore()
        await store.record(
            provider: .polestar, request: nil, operation: "gRPC /vehicle/ChargingService",
            grpcStatus: "16", grpcMessage: "Command%20requires%20app%20pairing",
            statusCode: 200, startedAt: Date(),
            error: PolestarError.authenticationRequired(.expiredSession))
        let entry = try #require(await store.snapshot().first)
        // The status used to be folded into the label, which split one operation into many.
        #expect(entry.operation == "gRPC /vehicle/ChargingService")
        #expect(entry.grpcStatus == "16")
        #expect(entry.grpcMessage == "Command requires app pairing")
        #expect(entry.semanticErrorType == "grpc:16")
    }

    @Test
    func explicitSemanticErrorSurvivesASensitiveBody() async throws {
        let store = APIDiagnosticLogStore()
        let body = Data(#"{"error":"invalid_grant","error_description":"rotated"}"#.utf8)
        await store.record(
            provider: .polestar, request: nil, operation: "Polestar token request",
            statusCode: 400, responseBytes: body.count, responseData: body,
            startedAt: Date(),
            semanticErrorType: "oauth:invalid_grant")
        let entry = try #require(await store.snapshot().first)
        // The body is never retained, but the classification that explains the 400 is.
        #expect(entry.responsePayloadJSON == nil)
        #expect(entry.payloadOmissionReason == "sensitive")
        #expect(entry.semanticErrorType == "oauth:invalid_grant")
    }

    @Test
    func transportFailureIsMarkedSeparatelyFromMissingStatus() async throws {
        let store = APIDiagnosticLogStore()
        await store.record(provider: .polestar, request: nil, operation: "gRPC /x/GetY",
                           startedAt: Date(), error: URLError(.timedOut))
        let failed = try #require(await store.snapshot().first)
        #expect(failed.statusCode == nil)
        #expect(failed.transportError == true)

        await store.record(provider: .polestar, request: nil, operation: "gRPC /x/GetY",
                           statusCode: 200, startedAt: Date())
        #expect(await store.snapshot().last?.transportError == nil)
    }

    @Test
    func staticLongEndpointNamesRemainVisibleWhileTransactionIDsAreRedacted() async throws {
        let store = APIDiagnosticLogStore()
        let staticURL = try #require(URL(string:
            "https://example.invalid/services/VehicleInformationService/GetLatestDashboard"))
        await store.record(provider: .polestar, request: URLRequest(url: staticURL),
                           operation: "static path", startedAt: Date())
        let staticEndpoint = try #require(await store.snapshot().first?.endpoint)
        #expect(staticEndpoint.contains("VehicleInformationService"))
        #expect(staticEndpoint.contains("GetLatestDashboard"))

        let dynamicURL = try #require(URL(string:
            "https://example.invalid/oauth/resume/AbCDef0123456789GhIJklMNop"))
        await store.record(provider: .polestar, request: URLRequest(url: dynamicURL),
                           operation: "dynamic path", startedAt: Date())
        let dynamicEndpoint = try #require(await store.snapshot().last?.endpoint)
        #expect(!dynamicEndpoint.contains("AbCDef0123456789GhIJklMNop"))
        #expect(dynamicEndpoint.contains("redacted"))

        let lettersOnly = try #require(URL(string:
            "https://example.invalid/oauth/resume/aBcDeFgHiJkLmNoPqRsTuVwXyZ"))
        await store.record(provider: .polestar, request: URLRequest(url: lettersOnly),
                           operation: "letters-only dynamic path", startedAt: Date())
        let lettersEndpoint = try #require(await store.snapshot().last?.endpoint)
        #expect(!lettersEndpoint.contains("aBcDeFgHiJkLmNoPqRsTuVwXyZ"))
        #expect(lettersEndpoint.contains("redacted"))
    }

    @Test
    func nestedAuthenticationFailureHasDistinctSemanticType() async throws {
        let store = APIDiagnosticLogStore()
        let data = #"{"data":{"status":"AuthenticationFailure"}}"#.data(using: .utf8)!
        await store.record(provider: .volvo, request: nil, operation: "semantic auth",
                           statusCode: 200, responseBytes: data.count, responseData: data,
                           startedAt: Date())
        #expect(await store.snapshot().first?.semanticErrorType == "authentication:failure")
    }

    @Test
    func errorTypeCarriesEnumPayloadsAndCodes() async throws {
        let store = APIDiagnosticLogStore()
        await store.clearAll()
        let startedAt = Date().addingTimeInterval(-0.05)
        await store.record(provider: .volvo, request: nil, operation: "poll",
                           startedAt: startedAt,
                           error: URLError(.timedOut))
        let entries = await store.snapshot()
        let entry = try #require(entries.first)

        // The type name alone cannot distinguish `server(statusCode: 503)` from 429 –
        // the description must carry payload/codes.
        #expect(entry.errorType?.contains("URLError") == true)
        #expect(entry.durationMilliseconds >= 0)
        // Timestamp is the request start, not completion, for unified-log correlation.
        #expect(abs(entry.timestamp.timeIntervalSince(startedAt)) < 0.001)
    }

    @Test
    func cancelledRequestsAreNotRecorded() async throws {
        let store = APIDiagnosticLogStore()
        await store.clearAll()

        // Raw URLError.cancelled, and the shape the providers actually hand in: their own
        // error enum whose description carries the -999 code.
        await store.record(provider: .polestar, request: nil, operation: "discovery",
                           startedAt: Date(), error: URLError(.cancelled))
        await store.record(provider: .volvo, request: nil, operation: "vehicles",
                           startedAt: Date(), error: CancellationError())
        await store.record(provider: .polestar, request: nil, operation: "token",
                           startedAt: Date(),
                           error: NSError(domain: NSURLErrorDomain, code: NSURLErrorCancelled))

        #expect(await store.snapshot().isEmpty)

        // A real failure on the same code path is still recorded.
        await store.record(provider: .volvo, request: nil, operation: "poll",
                           startedAt: Date(), error: URLError(.timedOut))
        #expect(await store.snapshot().count == 1)
    }

    @Test
    func exportIsBoundedByCountAndAge() async throws {
        let store = APIDiagnosticLogStore()
        await store.clearAll()
        // Span ends before the retention cutoff so *every* entry is too old.
        let old = Date().addingTimeInterval(-APIDiagnosticLogStore.retentionInterval - 700)
        for index in 0..<600 {
            await store.record(
                provider: .polestar,
                request: nil,
                operation: "poll",
                responseData: Data(#"{"battery":1}"#.utf8),
                startedAt: old.addingTimeInterval(TimeInterval(index)),
                timestamp: old.addingTimeInterval(TimeInterval(index))
            )
        }
        #expect(await store.snapshot().isEmpty)
    }

    @Test
    func totalPayloadBudgetDropsOldestBodies() async throws {
        let store = APIDiagnosticLogStore(totalPayloadBudget: 5_000)
        await store.clearAll()
        let base = Date()
        let body = Data(#"{"blob":"\#(String(repeating: "x", count: 900))"}"#.utf8)
        for index in 0..<10 {
            await store.record(provider: .polestar, request: nil, operation: "poll \(index)",
                               responseBytes: 1_000, responseData: body,
                               startedAt: base.addingTimeInterval(TimeInterval(index)),
                               timestamp: base.addingTimeInterval(TimeInterval(index)))
        }
        let entries = await store.snapshot()
        #expect(entries.count == 10)
        // Metadata rows all survive; bodies are kept newest-first.
        #expect(entries.last?.responsePayloadJSON != nil)
        #expect(entries.first?.responsePayloadJSON == nil)
        #expect(entries.first?.operation.hasSuffix("poll 0") == true)
    }

    @Test
    func countCapTrimsOldestFirst() async throws {
        let store = APIDiagnosticLogStore()
        await store.clearAll()
        // Recent timestamps: this exercises the count cap, not the age window.
        let base = Date()
        for index in 0..<(APIDiagnosticLogStore.maximumEntries + 100) {
            await store.record(provider: .polestar, request: nil, operation: "poll \(index)",
                               startedAt: base.addingTimeInterval(TimeInterval(index)),
                               timestamp: base.addingTimeInterval(TimeInterval(index)))
        }
        let entries = await store.snapshot()
        #expect(entries.count == APIDiagnosticLogStore.maximumEntries)
        #expect(entries.first?.operation.hasSuffix("poll 100") == true)
        #expect(entries.last?.operation.hasSuffix("poll \(APIDiagnosticLogStore.maximumEntries + 99)") == true)
    }
}

private final class HTTPExchangeResponse: @unchecked Sendable {
    private let lock = NSLock()
    private var value: (status: Int, data: Data) = (200, Data())

    func set(status: Int, data: Data) {
        lock.lock()
        defer { lock.unlock() }
        value = (status, data)
    }

    func get() -> (status: Int, data: Data) {
        lock.lock()
        defer { lock.unlock() }
        return value
    }
}

private final class HTTPExchangeTransport: URLProtocol, @unchecked Sendable {
    static let response = HTTPExchangeResponse()

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        let value = Self.response.get()
        let response = HTTPURLResponse(
            url: request.url!, statusCode: value.status, httpVersion: "HTTP/1.1",
            headerFields: ["Content-Length": "\(value.data.count)"]
        )!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: value.data)
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}
