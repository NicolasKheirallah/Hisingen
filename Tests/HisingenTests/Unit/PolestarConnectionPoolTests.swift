import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private actor PooledParts {
    private(set) var statuses: [PolestarGRPCFinalStatus] = []
    func add(_ part: PolestarGRPCResponsePart) -> Bool {
        if case .status(let status) = part { statuses.append(status) }
        return true
    }
}

struct PolestarConnectionPoolTests {
    private func request(port: Int) -> URLRequest {
        var request = URLRequest(url: URL(string: "http://127.0.0.1:\(port)/test.Service/Method")!)
        request.httpMethod = "POST"
        request.httpBody = Data([0, 0, 0, 0, 1, 1])
        return request
    }

    @Test func twoCallsShareOneConnectionAndTheIdlePoolClosesIt() async throws {
        let server = PolestarHTTP2TestServer(reply: .success)
        let port = try server.start()
        defer { try? server.stop() }
        let pool = PolestarConnectionPool(idleTimeout: .milliseconds(300))
        let transport = PolestarHTTP2Transport(allowLoopbackPlaintext: true, timeout: .seconds(2), pool: pool)
        let parts = PooledParts()

        try await transport.execute(for: request(port: port), live: false) { await parts.add($0) }
        #expect(await pool.openConnectionCount == 1)
        try await transport.execute(for: request(port: port), live: false) { await parts.add($0) }

        #expect(await parts.statuses.map(\.code) == [0, 0])
        #expect(server.requestCount == 2)
        #expect(await pool.openConnectionCount == 1)

        try await Task.sleep(for: .milliseconds(900))
        #expect(await pool.openConnectionCount == 0)
    }

    @Test func callbackFailureAndFirstSnapshotKeepTheConnection() async throws {
        let server = PolestarHTTP2TestServer(reply: .success)
        let port = try server.start()
        defer { try? server.stop() }
        let pool = PolestarConnectionPool(idleTimeout: .seconds(30))
        let transport = PolestarHTTP2Transport(allowLoopbackPlaintext: true, timeout: .seconds(2), pool: pool)
        let parts = PooledParts()

        struct Boom: Error {}
        await #expect(throws: Boom.self) {
            try await transport.execute(for: request(port: port), live: false) { _ in throw Boom() }
        }
        #expect(await pool.openConnectionCount == 1)
        try await transport.execute(for: request(port: port), live: false) { _ in false }
        #expect(await pool.openConnectionCount == 1)


        try await transport.execute(for: request(port: port), live: false) { await parts.add($0) }
        #expect(await parts.statuses.map(\.code) == [0])
        await pool.closeAll()
        #expect(await pool.openConnectionCount == 0)
    }
}
