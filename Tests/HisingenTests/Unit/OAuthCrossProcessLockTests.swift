import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct OAuthCrossProcessLockTests {
    @Test
    func refreshWaitsForTheOtherProcessToReleaseItsLock() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }

        let lock = directory.appendingPathComponent("refresh.lock")
        let ready = directory.appendingPathComponent("ready")
        let release = Pipe()
        let holder = Process()
        holder.executableURL = URL(fileURLWithPath: "/usr/bin/env")
        holder.arguments = ["python3", "-c", """
            import fcntl, pathlib, sys
            with open(sys.argv[1], "a+b") as lock:
                fcntl.lockf(lock, fcntl.LOCK_EX)
                pathlib.Path(sys.argv[2]).touch()
                sys.stdin.buffer.read(1)
            """, lock.path, ready.path]
        holder.standardInput = release
        try holder.run()
        defer {
            try? release.fileHandleForWriting.close()
            if holder.isRunning { holder.terminate() }
        }

        let clock = ContinuousClock()
        let deadline = clock.now + .seconds(5)
        while holder.isRunning && !FileManager.default.fileExists(atPath: ready.path) && clock.now < deadline {
            try await Task.sleep(for: .milliseconds(20))
        }
        try #require(FileManager.default.fileExists(atPath: ready.path))

        let coordinator = OAuthRefreshLockCoordinator()
        await #expect(throws: POSIXError(.ETIMEDOUT)) {
            try await coordinator.withLock(key: "test", fileLockURL: lock, timeout: 0.1) {
                Issue.record("Refresh started while another process held the file lock.")
            }
        }

        try release.fileHandleForWriting.close()
        let result = try await coordinator.withLock(key: "test", fileLockURL: lock, timeout: 5) {
            "refreshed"
        }
        #expect(result == "refreshed")
    }
}
