import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The optional feeds' fetch: the body is capped while it streams, and the carbon answer is
/// reused for a while instead of being requested on every redraw.
@Suite("Third-party HTTP and grid carbon cache", .serialized)
struct ThirdPartyHTTPTests {
    private func http(_ responder: @escaping @Sendable (URLRequest) -> (Int, [String: String], Data)) -> ThirdPartyHTTP {
        StubFeedProtocol.responder.withLock { $0 = responder }
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [StubFeedProtocol.self]
        return ThirdPartyHTTP(session: URLSession(configuration: configuration), diagnosticLog: APIDiagnosticLogStore())
    }

    private let url = URL(string: "https://feed.example.test/data")!

    @Test("A small JSON answer is returned")
    func smallAnswerIsReturned() async {
        let client = http { _ in (200, [:], Data(#"{"carbonIntensity": 42}"#.utf8)) }
        let json = await client.json(url, operation: "test feed")
        #expect(json?["carbonIntensity"] as? Int == 42)
    }

    @Test("A body over the limit is dropped while it streams")
    func oversizeBodyIsDropped() async {
        let big = Data(repeating: UInt8(ascii: "a"), count: 20_000)
        let client = http { _ in (200, [:], big) }
        let json = await client.json(url, operation: "test feed", limit: 1_000)
        #expect(json == nil)
    }

    @Test("A host that declares an oversize body is refused before reading it")
    func declaredOversizeIsRefused() async {
        let client = http { _ in (200, ["Content-Length": "9999999"], Data(#"{"a":1}"#.utf8)) }
        let json = await client.json(url, operation: "test feed", limit: 1_000)
        #expect(json == nil)
    }

    @Test("A non-200 answer is nil")
    func errorStatusIsNil() async {
        let client = http { _ in (401, [:], Data(#"{"error":"nope"}"#.utf8)) }
        #expect(await client.json(url, operation: "test feed") == nil)
    }

    private func reading() -> GridCarbonReading {
        GridCarbonReading(zone: "SE-SE3", gramsCO2PerKwh: 42, observedAt: nil,
                          source: GridCarbonReading.electricityMapsSource)
    }

    @Test("A cached reading is reused for 45 minutes and then expires")
    func cacheExpiresAfterTheHitWindow() async {
        let cache = GridCarbonCache()
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        await cache.store(reading(), zone: .se3, fingerprint: 1, now: start)

        #expect(await cache.entry(zone: .se3, fingerprint: 1, now: start.addingTimeInterval(44 * 60))?.reading?.gramsCO2PerKwh == 42)
        #expect(await cache.entry(zone: .se3, fingerprint: 1, now: start.addingTimeInterval(45 * 60)) == nil)
    }

    @Test("A failure is remembered for two minutes only, and another key never sees it")
    func failureIsShortLivedAndKeyScoped() async {
        let cache = GridCarbonCache()
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        await cache.store(nil, zone: .se3, fingerprint: 1, now: start)

        #expect(await cache.entry(zone: .se3, fingerprint: 1, now: start.addingTimeInterval(60)) != nil)
        #expect(await cache.entry(zone: .se3, fingerprint: 1, now: start.addingTimeInterval(180)) == nil)
        #expect(await cache.entry(zone: .se3, fingerprint: 2, now: start.addingTimeInterval(60)) == nil)
        #expect(await cache.entry(zone: .se1, fingerprint: 1, now: start.addingTimeInterval(60)) == nil)
    }

    @Test("Key refusals and rate limits apply across zones and expire independently")
    func keyBackoff() async {
        for (status, seconds) in [(401, 3600), (429, 1200)] {
            let counter = RequestCounter()
            StubFeedProtocol.responder.withLock { $0 = { _ in
                counter.increment()
                return (status, ["Retry-After": "1200"], Data())
            } }
            let configuration = URLSessionConfiguration.ephemeral
            configuration.protocolClasses = [StubFeedProtocol.self]
            let session = URLSession(configuration: configuration)
            let cache = GridCarbonCache()
            for offset in [0, seconds - 1, seconds] {
                let client = ElectricityMapsClient(session: session, diagnosticLog: APIDiagnosticLogStore(),
                                                   cache: cache, now: { Date(timeIntervalSince1970: Double(offset)) })
                _ = await client.carbonIntensity(zone: offset == 0 ? .se1 : .se3, apiKey: "token")
            }
            #expect(counter.count == 2)
        }
    }

    @Test("The client asks the network once while the answer is fresh")
    func clientRequestsOncePerWindow() async {
        let counter = RequestCounter()
        let body = Data(#"{"zone":"SE-SE3","carbonIntensity":42}"#.utf8)
        StubFeedProtocol.responder.withLock { $0 = { _ in counter.increment(); return (200, [:], body) } }
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [StubFeedProtocol.self]
        let client = ElectricityMapsClient(
            session: URLSession(configuration: configuration), diagnosticLog: APIDiagnosticLogStore(),
            cache: GridCarbonCache())

        async let first = client.carbonIntensity(zone: .se3, apiKey: "token")
        let second = await client.carbonIntensity(zone: .se3, apiKey: "token")

        let initial = await first
        #expect(initial?.gramsCO2PerKwh == 42)
        #expect(second?.gramsCO2PerKwh == 42)
        #expect(counter.count == 1)
    }
}

private final class RequestCounter: @unchecked Sendable {
    private let lock = NSLock()
    private var value = 0
    var count: Int { lock.lock(); defer { lock.unlock() }; return value }
    func increment() { lock.lock(); value += 1; lock.unlock() }
}

private final class StubFeedProtocol: URLProtocol {
    typealias Responder = @Sendable (URLRequest) -> (Int, [String: String], Data)
    static let responder = LockedBox<Responder?>(nil)

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let responder = Self.responder.withLock({ $0 }), let url = request.url else {
            client?.urlProtocol(self, didFailWithError: URLError(.badServerResponse))
            return
        }
        let (status, headers, data) = responder(request)
        var fields = headers
        if fields["Content-Length"] == nil { fields["Content-Length"] = String(data.count) }
        let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: "HTTP/1.1", headerFields: fields)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: data)
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}

private final class LockedBox<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var value: Value
    init(_ value: Value) { self.value = value }
    func withLock<T>(_ body: (inout Value) -> T) -> T { lock.lock(); defer { lock.unlock() }; return body(&value) }
}
