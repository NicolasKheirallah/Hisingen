import Darwin
import Dispatch
import Foundation
@testable import HisingenSupport

struct CommandLineLocalReply: Codable, Sendable {
    /// What one frame means. A host that predates this field sends only replies, so a missing
    /// value reads as `.reply`.
    enum Kind: String, Codable, Sendable {
        /// The request finished; the reply carries the command's output and exit code.
        case reply
        /// The request is still running. The client keeps waiting instead of calling it lost.
        case pending
        /// The host refused before dispatching anything: a request was already in flight.
        case busy
    }

    let standardOutput: String
    let standardError: String
    let exitCode: Int32
    let kind: Kind
    /// The sentence to show for a `.busy` frame, where there is no captured output.
    let message: String?

    private enum CodingKeys: String, CodingKey {
        case standardOutput, standardError, exitCode, kind, message
    }

    init(standardOutput: String, standardError: String, exitCode: Int32,
         kind: Kind = .reply, message: String? = nil) {
        self.standardOutput = standardOutput
        self.standardError = standardError
        self.exitCode = exitCode
        self.kind = kind
        self.message = message
    }

    init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        standardOutput = try container.decode(String.self, forKey: .standardOutput)
        standardError = try container.decode(String.self, forKey: .standardError)
        exitCode = try container.decode(Int32.self, forKey: .exitCode)
        kind = try container.decodeIfPresent(Kind.self, forKey: .kind) ?? .reply
        message = try container.decodeIfPresent(String.self, forKey: .message)
    }

    func encode(to encoder: any Encoder) throws {
        var container = encoder.container(keyedBy: CodingKeys.self)
        try container.encode(standardOutput, forKey: .standardOutput)
        try container.encode(standardError, forKey: .standardError)
        try container.encode(exitCode, forKey: .exitCode)
        if kind != .reply { try container.encode(kind, forKey: .kind) }
        try container.encodeIfPresent(message, forKey: .message)
    }
}

enum CommandLineLocalSocket {
    static var directory: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("Hisingen", isDirectory: true)
            .appendingPathComponent("cli-v1", isDirectory: true)
    }

    enum Attempt: Sendable {
        /// No app is listening, so the caller keeps its own provider path.
        case standalone
        /// The app refused before dispatching: another request was still running.
        case busy(String)
        /// The request never reached the app in one piece, so nothing can have been dispatched.
        case notSent(String)
        case replied(CommandLineLocalReply)
        /// The app accepted the request and the answer did not arrive. The command may have run.
        case interrupted
    }

    struct Request: Codable {
        let version: Int
        let arguments: [String]
        /// A command may wait on the device-owner prompt, which is paced by a person. A host
        /// that understands this sends `.pending` frames so the client can keep waiting.
        let awaitsPending: Bool?
    }

    /// How long one frame may take before the app counts as gone. A slow request arrives as
    /// `.pending` frames, so this only expires when the app stops answering at all.
    static let frameWindow: TimeInterval = 45
    /// The longest a `send` waits: the app's answer may depend on a person completing the
    /// device-owner prompt, which has no timeout of its own.
    static let authorizationWindow: TimeInterval = 300

    static func request(
        _ arguments: [String], directory: URL,
        window: TimeInterval = frameWindow,
        onPending: (@Sendable () -> Void)? = nil
    ) -> Attempt {
        guard privateDirectory(directory),
              let request = try? JSONEncoder().encode(
                Request(version: 1, arguments: arguments, awaitsPending: onPending != nil)),
              request.count <= 32_768,
              let fd = newSocket() else { return .standalone }
        defer { Darwin.close(fd) }

        let path = directory.appendingPathComponent("rpc").path
        let connected = withAddress(path) { address, length in Darwin.connect(fd, address, length) == 0 }
        guard connected == true, sameUser(fd) else { return .standalone }

        guard writeFrame(request, to: fd, deadline: deadline(after: 5)) else {
            // A frame the app never finished reading cannot have been dispatched.
            return .notSent(L10n.text(
                "The Hisingen app did not accept the request, so nothing was sent. Try again."))
        }

        let limit = deadline(after: window)
        var frameDeadline = deadline(after: window)
        while DispatchTime.now() < limit {
            guard let bytes = readFrame(from: fd, limit: 1_048_576,
                                        deadline: min(frameDeadline, limit)),
                  let reply = try? JSONDecoder().decode(CommandLineLocalReply.self, from: bytes) else {
                return .interrupted
            }
            switch reply.kind {
            case .reply:
                return .replied(reply)
            case .busy:
                return .busy(reply.message ?? reply.standardError)
            case .pending:
                onPending?()
                frameDeadline = deadline(after: window)
            }
        }
        return .interrupted
    }

    static func privateDirectory(_ url: URL) -> Bool {
        var stat = Darwin.stat()
        return lstat(url.path, &stat) == 0 && (stat.st_mode & mode_t(S_IFMT)) == mode_t(S_IFDIR)
            && stat.st_uid == geteuid() && stat.st_mode & 0o077 == 0
    }

    static func newSocket() -> Int32? {
        let fd = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { return nil }
        guard configure(fd) else { Darwin.close(fd); return nil }
        return fd
    }

    static func configure(_ fd: Int32) -> Bool {
        var yes: Int32 = 1
        return fcntl(fd, F_SETFD, FD_CLOEXEC) == 0
            && fcntl(fd, F_SETFL, O_NONBLOCK) == 0
            && setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size)) == 0
    }

    static func sameUser(_ fd: Int32) -> Bool {
        var uid: uid_t = 0
        var gid: gid_t = 0
        return getpeereid(fd, &uid, &gid) == 0 && uid == geteuid()
    }

    /// The bytes a unix socket path can hold, terminator included.
    static var pathLimit: Int { MemoryLayout.size(ofValue: sockaddr_un().sun_path) }

    static func withAddress<T>(_ path: String, _ body: (UnsafePointer<sockaddr>, socklen_t) -> T) -> T? {
        var address = sockaddr_un()
        let bytes = Array(path.utf8) + [UInt8(0)]
        guard bytes.count <= MemoryLayout.size(ofValue: address.sun_path) else { return nil }
        address.sun_family = sa_family_t(AF_UNIX)
        address.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
        withUnsafeMutableBytes(of: &address.sun_path) { $0.copyBytes(from: bytes) }
        let length = socklen_t(address.sun_len)
        return withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { body($0, length) }
        }
    }

    static func deadline(after seconds: Double) -> DispatchTime {
        DispatchTime.now() + seconds
    }

    static func readFrame(from fd: Int32, limit: Int, deadline: DispatchTime) -> Data? {
        guard let header = read(from: fd, count: 4, deadline: deadline) else { return nil }
        let size = header.reduce(0) { ($0 << 8) | Int($1) }
        guard size > 0, size <= limit else { return nil }
        return read(from: fd, count: size, deadline: deadline).map { Data($0) }
    }

    static func writeFrame(_ payload: Data, to fd: Int32, deadline: DispatchTime) -> Bool {
        guard let length = UInt32(exactly: payload.count), length > 0 else { return false }
        var size = length.bigEndian
        let frame = withUnsafeBytes(of: &size) { Data($0) } + payload
        return frame.withUnsafeBytes { bytes in
            guard let start = bytes.baseAddress else { return false }
            var offset = 0
            while offset < bytes.count, ready(fd, for: Int16(POLLOUT), deadline: deadline) {
                let written = send(fd, start + offset, bytes.count - offset, 0)
                if written > 0 { offset += written }
                else if written == 0 || !shouldRetry { return false }
            }
            return offset == bytes.count
        }
    }

    private static func read(from fd: Int32, count: Int, deadline: DispatchTime) -> [UInt8]? {
        var bytes = [UInt8](repeating: 0, count: count)
        let complete = bytes.withUnsafeMutableBytes { buffer in
            guard let start = buffer.baseAddress else { return false }
            var offset = 0
            while offset < count, ready(fd, for: Int16(POLLIN), deadline: deadline) {
                let received = recv(fd, start + offset, count - offset, 0)
                if received > 0 { offset += received }
                else if received == 0 || !shouldRetry { return false }
            }
            return offset == count
        }
        return complete ? bytes : nil
    }

    private static var shouldRetry: Bool { errno == EINTR || errno == EAGAIN || errno == EWOULDBLOCK }

    private static func ready(_ fd: Int32, for event: Int16, deadline: DispatchTime) -> Bool {
        var descriptor = pollfd(fd: fd, events: event, revents: 0)
        while DispatchTime.now() < deadline {
            let now = DispatchTime.now().uptimeNanoseconds
            guard now < deadline.uptimeNanoseconds else { return false }
            let remaining = (deadline.uptimeNanoseconds - now) / 1_000_000 + 1
            let result = poll(&descriptor, 1, Int32(clamping: remaining))
            if result > 0 { return descriptor.revents & event != 0 }
            if result == 0 || errno != EINTR { return false }
        }
        return false
    }
}
