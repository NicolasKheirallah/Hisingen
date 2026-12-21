import Foundation
import GRPCCore
import GRPCNIOTransportHTTP2Posix

struct PolestarHTTP2Transport: PolestarGRPCTransport {
    let supportsTrailers = true
    private let allowLoopbackPlaintext: Bool
    private let timeout: Duration?
    private let pool: PolestarConnectionPool?

    /// `pool` keeps the HTTP/2 connection to a host open between calls, so a refresh that makes
    /// several reads pays for one TCP and TLS handshake. Without it each call connects and tears
    /// the connection down, which tests that use a throwaway loopback server rely on.
    init(allowLoopbackPlaintext: Bool = false, timeout: Duration? = nil, pool: PolestarConnectionPool? = nil) {
        self.allowLoopbackPlaintext = allowLoopbackPlaintext
        self.timeout = timeout
        self.pool = pool
    }

    private struct RawCodec: MessageSerializer, MessageDeserializer {
        func serialize<Bytes: GRPCContiguousBytes>(_ message: [UInt8]) throws -> Bytes { Bytes(message) }
        func deserialize<Bytes: GRPCContiguousBytes>(_ bytes: Bytes) throws -> [UInt8] {
            bytes.withUnsafeBytes { Array($0) }
        }
    }

    fileprivate struct CallbackError: Error {
        let underlying: any Error
    }
    fileprivate struct Stopped: Error {}

    func execute(
        for request: URLRequest, live: Bool,
        onPart: @escaping @Sendable (PolestarGRPCResponsePart) async throws -> Bool
    ) async throws {
        guard let url = request.url, let host = url.host, let scheme = url.scheme,
              let body = request.httpBody, body.count >= 5 else {
            throw PolestarError.invalidResponse(operation: "invalid gRPC request")
        }
        let plain = scheme == "http" && allowLoopbackPlaintext && (host == "127.0.0.1" || host == "localhost" || host == "::1")
        guard scheme == "https" || plain else { throw PolestarError.invalidResponse(operation: "invalid gRPC transport security") }
        let path = url.path.split(separator: "/", omittingEmptySubsequences: true)
        guard path.count == 2 else { throw PolestarError.invalidResponse(operation: "invalid gRPC method") }
        let bytes = [UInt8](body)
        let length = (Int(bytes[1]) << 24) | (Int(bytes[2]) << 16) | (Int(bytes[3]) << 8) | Int(bytes[4])
        guard bytes[0] == 0, length == bytes.count - 5, length <= 2 * 1024 * 1024 else {
            throw PolestarError.invalidResponse(operation: "invalid gRPC request frame")
        }
        var metadata = Metadata()
        for (name, value) in request.allHTTPHeaderFields ?? [:] {
            let key = name.lowercased()
            guard !["content-type", "te", "host", "content-length"].contains(key), !key.hasPrefix("grpc-") else { continue }
            metadata.addString(value, forKey: key)
        }
        var options = CallOptions.defaults
        options.timeout = timeout ?? (live ? .seconds(20 * 60) : .seconds(max(1, Int(request.timeoutInterval))))
        options.waitForReady = false
        options.maxResponseMessageBytes = 2 * 1024 * 1024
        let descriptor = MethodDescriptor(service: ServiceDescriptor(fullyQualifiedService: String(path[0])), method: String(path[1]))
        let callMetadata = metadata
        let callOptions = options
        let target = PolestarConnectionPool.Key(host: host, port: url.port ?? (plain ? 80 : 443), plaintext: plain)
        let call: @Sendable (GRPCClient<HTTP2ClientTransport.Posix>) async throws -> Void = { client in
            try await client.serverStreaming(
                request: ClientRequest(message: Array(bytes.dropFirst(5)), metadata: callMetadata),
                descriptor: descriptor, serializer: RawCodec(), deserializer: RawCodec(), options: callOptions
            ) { response in
                func emit(_ part: PolestarGRPCResponsePart) async throws {
                    do { if try await !onPart(part) { throw Stopped() } }
                    catch is Stopped { throw Stopped() }
                    catch { throw CallbackError(underlying: error) }
                }
                do {
                    let contents = try response.accepted.get()
                    try await emit(.headers(.init(httpStatus: nil, metadata: Self.dictionary(contents.metadata))))
                    for try await part in contents.bodyParts {
                        switch part {
                        case .message(let message): try await emit(.message(Data(message)))
                        case .trailingMetadata(let metadata):
                            try await emit(.status(.init(code: 0, message: nil, metadata: Self.dictionary(metadata))))
                        }
                    }
                } catch let error as RPCError {
                    try Task.checkCancellation()
                    try await emit(.status(.init(code: error.code.rawValue, message: error.message, metadata: Self.dictionary(error.metadata))))
                }
            }
        }
        do {
            if let pool {
                try await pool.withClient(for: target, call)
            } else {
                let transport = try HTTP2ClientTransport.Posix(
                    target: .dns(host: target.host, port: target.port),
                    transportSecurity: plain ? .plaintext : .tls
                )
                try await withGRPCClient(transport: transport, handleClient: call)
            }
        } catch is Stopped {
            return
        } catch let error as CallbackError {
            throw error.underlying
        } catch is CancellationError {
            // grpc-swift enforces the call deadline by cancelling the call from inside, so it
            // surfaces here as a bare CancellationError. Only a cancelled caller is a real
            // cancellation; otherwise report the deadline as the status it is, so callers can
            // tell "the stream never closed" from "the user cancelled".
            try Task.checkCancellation()
            _ = try await onPart(.status(.init(code: PolestarGRPC.deadlineExceededStatus, message: "deadline exceeded", metadata: [:])))
        } catch let error as RPCError where error.code == .deadlineExceeded {
            // grpc-swift-nio-transport 2.10 throws the expired deadline as an RPCError from the
            // client instead of a CancellationError. Report it as the same status.
            try Task.checkCancellation()
            _ = try await onPart(.status(.init(code: PolestarGRPC.deadlineExceededStatus, message: "deadline exceeded", metadata: [:])))
        }
    }

    private static func dictionary(_ metadata: Metadata) -> [String: String] {
        var result: [String: String] = [:]
        for (key, value) in metadata {
            let encoded = value.encoded()
            if let existing = result[key] { result[key] = existing + "," + encoded }
            else { result[key] = encoded }
        }
        return result
    }
}

/// Keeps one HTTP/2 client per Polestar host open between calls.
///
/// A client is dropped as soon as a call on it throws, so a connection in an unknown state is never
/// handed to the next call, and after `idleTimeout` without a call so the app holds no socket while
/// it is not refreshing. Dropping a client is graceful: calls already running on it finish first.
actor PolestarConnectionPool {
    struct Key: Hashable, Sendable {
        let host: String
        let port: Int
        let plaintext: Bool
    }

    private struct Entry {
        let id: UInt64
        let client: GRPCClient<HTTP2ClientTransport.Posix>
        let run: Task<Void, Never>
        var inFlight = 0
        var lastUsed: ContinuousClock.Instant
        var idleTask: Task<Void, Never>?
    }

    static let shared = PolestarConnectionPool()

    private let idleTimeout: Duration
    private var entries: [Key: Entry] = [:]
    private var nextID: UInt64 = 0

    init(idleTimeout: Duration = .seconds(60)) {
        self.idleTimeout = idleTimeout
    }

    var openConnectionCount: Int { entries.count }

    func withClient(
        for key: Key,
        _ body: @Sendable (GRPCClient<HTTP2ClientTransport.Posix>) async throws -> Void
    ) async throws {
        let (id, client) = try lease(key)
        do {
            try await body(client)
            release(key, id: id, failed: false)
        } catch {
            // `Stopped` (normal `.firstSnapshot` completion) and `CallbackError` (caller-side
            // error after healthy HTTP/2 delivery) do not taint the underlying HTTP/2 connection.
            let transportFailed = !(error is PolestarHTTP2Transport.Stopped)
                && !(error is PolestarHTTP2Transport.CallbackError)
            release(key, id: id, failed: transportFailed)
            throw error
        }
    }

    func closeAll() {
        for key in Array(entries.keys) { drop(key) }
    }

    private func lease(_ key: Key) throws -> (UInt64, GRPCClient<HTTP2ClientTransport.Posix>) {
        if var entry = entries[key] {
            entry.idleTask?.cancel()
            entry.idleTask = nil
            entry.inFlight += 1
            entry.lastUsed = .now
            entries[key] = entry
            return (entry.id, entry.client)
        }
        let transport = try HTTP2ClientTransport.Posix(
            target: .dns(host: key.host, port: key.port),
            transportSecurity: key.plaintext ? .plaintext : .tls
        )
        let client = GRPCClient(transport: transport)
        nextID += 1
        let id = nextID
        let run = Task { [weak self] in
            try? await client.runConnections()
            await self?.runEnded(key, id: id)
        }
        entries[key] = Entry(id: id, client: client, run: run, inFlight: 1, lastUsed: .now)
        return (id, client)
    }

    private func release(_ key: Key, id: UInt64, failed: Bool) {
        guard var entry = entries[key], entry.id == id else { return }
        entry.inFlight -= 1
        entry.lastUsed = .now
        entries[key] = entry
        if failed {
            drop(key)
        } else if entry.inFlight == 0 {
            scheduleIdleCheck(key, id: id)
        }
    }

    private func scheduleIdleCheck(_ key: Key, id: UInt64) {
        guard var entry = entries[key], entry.id == id else { return }
        entry.idleTask?.cancel()
        let timeout = idleTimeout
        entry.idleTask = Task { [weak self] in
            try? await Task.sleep(for: timeout)
            guard !Task.isCancelled else { return }
            await self?.dropIfIdle(key, id: id)
        }
        entries[key] = entry
    }

    private func dropIfIdle(_ key: Key, id: UInt64) {
        guard let entry = entries[key], entry.id == id, entry.inFlight == 0 else { return }
        if ContinuousClock.now - entry.lastUsed >= idleTimeout {
            drop(key)
        } else {
            scheduleIdleCheck(key, id: id)
        }
    }

    private func runEnded(_ key: Key, id: UInt64) {
        if let entry = entries[key], entry.id == id { entries[key] = nil }
    }

    private func drop(_ key: Key) {
        guard let entry = entries.removeValue(forKey: key) else { return }
        entry.idleTask?.cancel()
        entry.client.beginGracefulShutdown()
    }
}
