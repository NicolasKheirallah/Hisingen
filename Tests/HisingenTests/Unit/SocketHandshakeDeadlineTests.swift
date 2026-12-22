import Foundation
import Network
import Testing
@testable import Hisingen
@testable import HisingenDomain

/// A connection that accepts and then never answers: the handshake deadline must
/// turn it into a thrown error (closing the socket) instead of hanging `open`.
private final class NeverReplyingConnection: @unchecked Sendable {
    func sleepForever() async throws -> String {
        try await Task.sleep(for: .seconds(60))
        return "{}"
    }
}

private struct NeverHAConnector: HomeAssistantSocketConnecting {
    let backing = NeverReplyingConnection()
    func connect(to url: URL) -> any HomeAssistantSocketConnection { NeverHAConnection(backing: backing) }
}

private struct NeverHAConnection: HomeAssistantSocketConnection {
    let backing: NeverReplyingConnection
    func send(_ text: String) async throws {}
    func receive() async throws -> String { try await backing.sleepForever() }
    func close() {}
}

private struct NeverTibberConnector: TibberSocketConnecting {
    let backing = NeverReplyingConnection()
    func connect(to url: URL) -> any TibberSocketConnection { NeverTibberConnection(backing: backing) }
}

private struct NeverTibberConnection: TibberSocketConnection {
    let backing: NeverReplyingConnection
    func send(_ text: String) async throws {}
    func receive() async throws -> String { try await backing.sleepForever() }
    func close() {}
}

struct SocketHandshakeDeadlineTests {
    @Test
    func homeAssistantOpenTimesOutWhenServerNeverAnswers() async {
        do {
            _ = try await HomeAssistantSocket.open(
                baseURL: URL(string: "https://ha.example.test")!, token: "t",
                connector: NeverHAConnector(), handshakeTimeout: .milliseconds(200))
            Issue.record("open succeeded against a silent server")
        } catch let error as HomeAssistantError {
            if case .unreachable(_) = error { return }
            Issue.record("unexpected Home Assistant error: \(error)")
        } catch {
            Issue.record("unexpected error type: \(error)")
        }
    }

    @Test
    func tibberOpenTimesOutWhenServerNeverAcks() async {
        do {
            _ = try await TibberLiveSocket.open(
                url: URL(string: "wss://api.tibber.com/v1-beta/gql/subscriptions")!, token: "t",
                homeID: "home-1", connector: NeverTibberConnector(),
                handshakeTimeout: .milliseconds(200))
            Issue.record("open succeeded against a silent server")
        } catch let error as DirectChargerError {
            if case .unreachable = error { return }
            Issue.record("unexpected Tibber error: \(error)")
        } catch {
            Issue.record("unexpected error type: \(error)")
        }
    }

    /// The scripted connections above answer cancellation because `Task.sleep` does.
    /// `URLSessionWebSocketTask` does not, so the real connections need a server that goes quiet.
    @Test(.timeLimit(.minutes(1)))
    func theRealConnectionsTimeOutAgainstAServerThatNeverSpeaks() async throws {
        let server = try SilentWebSocketServer()
        defer { server.stop() }
        let port = try await server.start()

        await #expect(throws: HomeAssistantError.self) {
            _ = try await HomeAssistantSocket.open(
                baseURL: URL(string: "http://127.0.0.1:\(port)")!, token: "t",
                handshakeTimeout: .milliseconds(500))
        }
        await #expect(throws: DirectChargerError.self) {
            _ = try await TibberLiveSocket.open(
                url: URL(string: "ws://127.0.0.1:\(port)")!, token: "t", homeID: "home-1",
                handshakeTimeout: .milliseconds(500))
        }
        #expect(server.upgrades == 2, "both clients must get past the upgrade for this to test the wait")
    }

    @Test(.timeLimit(.minutes(1)))
    func theDeadlineCoversAServerThatNeverUpgrades() async throws {
        let server = try SilentWebSocketServer(upgrading: false)
        defer { server.stop() }
        let port = try await server.start()
        let started = ContinuousClock.now
        await #expect(throws: DirectChargerError.self) {
            _ = try await TibberLiveSocket.open(
                url: URL(string: "ws://127.0.0.1:\(port)")!, token: "t", homeID: "home-1",
                handshakeTimeout: .milliseconds(500))
        }
        await #expect(throws: HomeAssistantError.self) {
            _ = try await HomeAssistantSocket.open(
                baseURL: URL(string: "http://127.0.0.1:\(port)")!, token: "t",
                handshakeTimeout: .milliseconds(500))
        }
        // The request timeout is 20 seconds; the deadline has to act first.
        #expect(ContinuousClock.now - started < .seconds(10))
    }
}

/// Completes the WebSocket upgrade and then says nothing. With `upgrading` off, it accepts the TCP
/// connection and never answers the upgrade request.
private final class SilentWebSocketServer: @unchecked Sendable {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "silent-websocket-server")
    private var connections: [NWConnection] = []
    private final class Counter: @unchecked Sendable { var value = 0 }
    private let counter = Counter()

    var upgrades: Int { queue.sync { counter.value } }

    init(upgrading: Bool = true) throws {
        let options = NWProtocolWebSocket.Options()
        // The listener copies the options, so the handler has to be in place first.
        options.setClientRequestHandler(queue) { [counter] subprotocols, _ in
            counter.value += 1
            return NWProtocolWebSocket.Response(status: .accept, subprotocol: subprotocols.first)
        }
        let parameters = NWParameters.tcp
        parameters.requiredInterfaceType = .loopback
        if upgrading { parameters.defaultProtocolStack.applicationProtocols.insert(options, at: 0) }
        listener = try NWListener(using: parameters)
    }

    func start() async throws -> UInt16 {
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { return }
            connections.append(connection)
            connection.start(queue: queue)
        }
        return try await withCheckedThrowingContinuation { continuation in
            listener.stateUpdateHandler = { [listener] state in
                switch state {
                case .ready:
                    listener.stateUpdateHandler = nil
                    continuation.resume(returning: listener.port?.rawValue ?? 0)
                case .failed(let error):
                    listener.stateUpdateHandler = nil
                    continuation.resume(throwing: error)
                default: break
                }
            }
            listener.start(queue: queue)
        }
    }

    func stop() {
        queue.sync { connections.forEach { $0.cancel() } }
        listener.cancel()
    }
}
