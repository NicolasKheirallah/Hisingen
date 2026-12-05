import Darwin
import Dispatch
import Foundation
@testable import HisingenSupport

/// The app's end of the private CLI socket.
///
/// One request at a time: a command may be waiting on a device-owner prompt, and a second
/// dispatch beside it would be a second provider call for the same car. A later connection is
/// answered with a `.busy` frame rather than closed, so the terminal can report "not sent"
/// instead of "unknown".
final class CommandLineLocalHost: @unchecked Sendable {
    typealias Handler = @MainActor @Sendable ([String]) async -> CommandLineLocalReply

    /// Why the socket could not start. The app logs it: without this, the only symptom is the
    /// terminal quietly running standalone instead of using the live session.
    struct Failure: Error, CustomStringConvertible {
        let reason: String
        var description: String { reason }
    }

    private static let logger = AppLog.logger("cli")

    private let source: DispatchSourceRead
    private let queue = DispatchQueue(label: "Hisingen.CLIHost")
    private let peerQueue = DispatchQueue(label: "Hisingen.CLIHost.peers")
    private let listener: Int32
    private let handler: Handler
    private var busy = false

    init?(directory: URL, handler: @escaping Handler) {
        do {
            let opened = try Self.open(directory: directory)
            listener = opened.listener
            self.handler = handler
            source = DispatchSource.makeReadSource(fileDescriptor: opened.listener, queue: queue)
            source.setEventHandler { [weak self] in self?.acceptConnection() }
            source.setCancelHandler {
                unlink(opened.path)
                Darwin.close(opened.listener)
                Darwin.close(opened.lock)
            }
            source.resume()
        } catch {
            Self.logger.error(
                "The live CLI session is unavailable, so the terminal will run standalone: \(DiagnosticRedaction.redact(String(describing: error)), privacy: .public)")
            return nil
        }
    }

    deinit { source.cancel() }

    private static func open(directory: URL) throws -> (listener: Int32, lock: Int32, path: String) {
        try prepareDirectory(directory)
        let lock = Darwin.open(directory.appendingPathComponent("host.lock").path,
                               O_CREAT | O_RDWR | O_NOFOLLOW | O_CLOEXEC, 0o600)
        guard lock >= 0 else { throw systemFailure("opening host.lock") }
        guard flock(lock, LOCK_EX | LOCK_NB) == 0 else {
            let code = errno
            Darwin.close(lock)
            throw Failure(reason: "another instance already holds host.lock (errno \(code))")
        }

        let path = directory.appendingPathComponent("rpc").path
        let size = path.utf8.count + 1
        guard size <= CommandLineLocalSocket.pathLimit else {
            Darwin.close(lock)
            throw Failure(reason: "the socket path is \(size) bytes; a unix socket path holds \(CommandLineLocalSocket.pathLimit)")
        }

        do { try clearSocket(at: path) } catch {
            Darwin.close(lock)
            throw error
        }

        guard let listener = CommandLineLocalSocket.newSocket() else {
            Darwin.close(lock)
            throw systemFailure("creating the socket")
        }
        let bound = CommandLineLocalSocket.withAddress(path) { address, length in
            Darwin.bind(listener, address, length) == 0
        }
        guard bound == true else {
            let failure = systemFailure("binding \(path)")
            Darwin.close(listener)
            Darwin.close(lock)
            throw failure
        }
        guard chmod(path, 0o600) == 0 else {
            let failure = systemFailure("restricting \(path)")
            unlink(path)
            Darwin.close(listener)
            Darwin.close(lock)
            throw failure
        }
        guard listen(listener, 4) == 0 else {
            let failure = systemFailure("listening on \(path)")
            unlink(path)
            Darwin.close(listener)
            Darwin.close(lock)
            throw failure
        }
        return (listener, lock, path)
    }

    /// Creates the private directory, or repairs one an earlier build left readable by others.
    /// The socket inside is only as private as the directory holding it.
    private static func prepareDirectory(_ url: URL) throws {
        var status = Darwin.stat()
        if lstat(url.path, &status) != 0 {
            guard errno == ENOENT else { throw systemFailure("checking \(url.path)") }
            do {
                try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true,
                                                        attributes: [.posixPermissions: 0o700])
            } catch {
                throw Failure(reason: "creating \(url.path) failed: \(error.localizedDescription)")
            }
            guard lstat(url.path, &status) == 0 else { throw systemFailure("checking \(url.path)") }
        }
        guard (status.st_mode & mode_t(S_IFMT)) == mode_t(S_IFDIR), status.st_uid == geteuid() else {
            throw Failure(reason: "\(url.path) is not a directory owned by this user")
        }
        if status.st_mode & 0o077 != 0 {
            guard chmod(url.path, 0o700) == 0 else { throw systemFailure("restricting \(url.path)") }
        }
    }

    private static func clearSocket(at path: String) throws {
        var status = Darwin.stat()
        if lstat(path, &status) != 0 {
            guard errno == ENOENT else { throw systemFailure("checking \(path)") }
            return
        }
        guard status.st_uid == geteuid() else {
            throw Failure(reason: "\(path) belongs to another user")
        }
        guard (status.st_mode & mode_t(S_IFMT)) == mode_t(S_IFSOCK) else {
            throw Failure(reason: "\(path) exists and is not a socket")
        }
        guard unlink(path) == 0 else { throw systemFailure("removing the stale socket at \(path)") }
    }

    private static func systemFailure(_ operation: String) -> Failure {
        let code = errno
        return Failure(reason: "\(operation) failed: \(String(cString: strerror(code))) (errno \(code))")
    }

    private func acceptConnection() {
        let fd = accept(listener, nil, nil)
        guard fd >= 0 else { return }
        guard CommandLineLocalSocket.sameUser(fd), CommandLineLocalSocket.configure(fd) else {
            Darwin.close(fd)
            return
        }
        guard !busy else {
            refuseBusy(fd)
            return
        }
        busy = true
        Task.detached(priority: .userInitiated) { [weak self, handler] in
            defer { self?.finishConnection() }
            guard let frame = CommandLineLocalSocket.readFrame(
                from: fd, limit: 32_768, deadline: CommandLineLocalSocket.deadline(after: 2)
            ), let request = try? JSONDecoder().decode(CommandLineLocalSocket.Request.self, from: frame),
                request.version == 1 else {
                Darwin.close(fd)
                return
            }
            await Self.serve(fd: fd, request: request, handler: handler, queue: self?.peerQueue)
        }
    }

    /// Answers a connection accepted while another request is running. The terminal needs a
    /// frame it can classify; a silent close reads as "the command may have run".
    private func refuseBusy(_ fd: Int32) {
        Task.detached(priority: .userInitiated) {
            defer { Darwin.close(fd) }
            guard CommandLineLocalSocket.readFrame(
                from: fd, limit: 32_768, deadline: CommandLineLocalSocket.deadline(after: 2)) != nil else {
                return
            }
            let message = L10n.text("The Hisingen app is still working on another request. Try again in a moment.")
            let reply = CommandLineLocalReply(
                standardOutput: "", standardError: message, exitCode: CommandLineExit.notSent.rawValue,
                kind: .busy, message: message)
            guard let payload = try? JSONEncoder().encode(reply) else { return }
            _ = CommandLineLocalSocket.writeFrame(
                payload, to: fd, deadline: CommandLineLocalSocket.deadline(after: 2))
        }
    }

    /// Runs one request and answers it. The peer is watched while the request runs: a terminal
    /// that gave up must stop the app from sending a command it has already reported as lost.
    private static func serve(
        fd: Int32, request: CommandLineLocalSocket.Request,
        handler: @escaping Handler, queue: DispatchQueue?
    ) async {
        let link = PeerLink(fd: fd)
        let worker = Task { await handler(request.arguments) }
        let monitor = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue ?? .global())
        monitor.setEventHandler {
            link.markGone()
            worker.cancel()
            // The source stays armed on end-of-file, so it must stop after the first hang-up.
            monitor.cancel()
        }
        monitor.setCancelHandler { Darwin.close(fd) }
        monitor.resume()

        let keepalive = Task {
            guard request.awaitsPending == true else { return }
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(5))
                guard !Task.isCancelled, !link.peerIsGone else { return }
                link.send(.init(standardOutput: "", standardError: "", exitCode: 0, kind: .pending))
            }
        }
        let reply = await worker.value
        keepalive.cancel()
        await keepalive.value
        guard !link.peerIsGone else {
            monitor.cancel()
            return
        }
        link.send(reply)
        // The source closes the descriptor once cancelled; closing it here would race the
        // source's own event delivery on a reused descriptor.
        monitor.cancel()
    }

    private func finishConnection() {
        queue.async { [weak self] in self?.busy = false }
    }
}

/// One accepted connection. Writes are serialized because the keepalive and the final reply
/// share the descriptor.
private final class PeerLink: @unchecked Sendable {
    private let fd: Int32
    private let writes = NSLock()
    private let state = NSLock()
    private var gone = false

    init(fd: Int32) { self.fd = fd }

    var peerIsGone: Bool { state.withLock { gone } }

    func markGone() { state.withLock { gone = true } }

    @discardableResult
    func send(_ reply: CommandLineLocalReply) -> Bool {
        writes.withLock {
            guard !peerIsGone else { return false }
            guard let payload = try? JSONEncoder().encode(reply), payload.count <= 1_048_576 else {
                return false
            }
            return CommandLineLocalSocket.writeFrame(
                payload, to: fd, deadline: CommandLineLocalSocket.deadline(after: 2))
        }
    }
}

final class CommandLineOutputCapture: @unchecked Sendable {
    private let lock = NSLock()
    private var stdout = ""
    private var stderr = ""

    var output: CommandLineOutput {
        CommandLineOutput(
            standardOutput: { [self] text in lock.withLock { stdout += text } },
            standardError: { [self] text in lock.withLock { stderr += text } }
        )
    }

    func reply(exitCode: Int32) -> CommandLineLocalReply {
        lock.withLock {
            CommandLineLocalReply(standardOutput: stdout, standardError: stderr, exitCode: exitCode)
        }
    }
}
