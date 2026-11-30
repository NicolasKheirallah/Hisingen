import Darwin
import Dispatch
import Foundation

final class CommandLineLocalHost: @unchecked Sendable {
    typealias Handler = @MainActor @Sendable ([String]) async -> CommandLineLocalReply

    private let source: DispatchSourceRead
    private let queue = DispatchQueue(label: "Hisingen.CLIHost")
    private let listener: Int32
    private let handler: Handler
    private var busy = false

    init?(directory: URL, handler: @escaping Handler) {
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true,
                                                 attributes: [.posixPermissions: 0o700])
        guard CommandLineLocalSocket.privateDirectory(directory) else { return nil }
        let lock = Darwin.open(directory.appendingPathComponent("host.lock").path,
                               O_CREAT | O_RDWR | O_NOFOLLOW | O_CLOEXEC, 0o600)
        guard lock >= 0 else { return nil }
        guard Darwin.flock(lock, LOCK_EX | LOCK_NB) == 0 else { Darwin.close(lock); return nil }

        let path = directory.appendingPathComponent("rpc").path
        guard Self.removeSocket(at: path), let listener = CommandLineLocalSocket.newSocket() else {
            Darwin.close(lock)
            return nil
        }
        let bound = CommandLineLocalSocket.withAddress(path) { address, length in
            Darwin.bind(listener, address, length) == 0
        }
        guard bound == true, chmod(path, 0o600) == 0, listen(listener, 4) == 0 else {
            if bound == true { unlink(path) }
            Darwin.close(listener)
            Darwin.close(lock)
            return nil
        }

        self.listener = listener
        self.handler = handler
        source = DispatchSource.makeReadSource(fileDescriptor: listener, queue: queue)
        source.setEventHandler { [weak self] in self?.acceptConnection() }
        source.setCancelHandler {
            unlink(path)
            Darwin.close(listener)
            Darwin.close(lock)
        }
        source.resume()
    }

    deinit { source.cancel() }

    private static func removeSocket(at path: String) -> Bool {
        var stat = Darwin.stat()
        if lstat(path, &stat) != 0 { return errno == ENOENT }
        return stat.st_uid == geteuid() && (stat.st_mode & mode_t(S_IFMT)) == mode_t(S_IFSOCK) && unlink(path) == 0
    }

    private func acceptConnection() {
        let fd = accept(listener, nil, nil)
        guard fd >= 0 else { return }
        guard !busy, CommandLineLocalSocket.sameUser(fd), CommandLineLocalSocket.configure(fd) else {
            Darwin.close(fd)
            return
        }
        busy = true
        Task.detached(priority: .userInitiated) { [weak self, handler] in
            defer {
                Darwin.close(fd)
                self?.finishConnection()
            }
            guard let frame = CommandLineLocalSocket.readFrame(
                from: fd, limit: 32_768, deadline: CommandLineLocalSocket.deadline(after: 2)
            ), let request = try? JSONDecoder().decode(CommandLineLocalSocket.Request.self, from: frame),
                request.version == 1 else { return }
            let reply = await handler(request.arguments)
            guard let payload = try? JSONEncoder().encode(reply), payload.count <= 1_048_576 else { return }
            _ = CommandLineLocalSocket.writeFrame(payload, to: fd, deadline: CommandLineLocalSocket.deadline(after: 2))
        }
    }

    private func finishConnection() {
        queue.async { [weak self] in self?.busy = false }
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
