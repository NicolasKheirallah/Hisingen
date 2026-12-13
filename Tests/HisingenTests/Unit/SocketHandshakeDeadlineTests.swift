import Foundation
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
}
