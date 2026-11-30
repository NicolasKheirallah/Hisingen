import Foundation
import Testing
@testable import Hisingen

struct CommandLineLocalBridgeTests {
    @Test
    func privateSocketTransportsOneCommandReply() async throws {
        let directory = URL(fileURLWithPath: "/tmp", isDirectory: true)
            .appendingPathComponent("hisingen-cli-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let host = try #require(CommandLineLocalHost(directory: directory) { arguments in
            #expect(arguments == ["vehicles", "--refresh"])
            return CommandLineLocalReply(standardOutput: "app session\n", standardError: "", exitCode: 0)
        })
        #expect(CommandLineLocalHost(directory: directory) { _ in
            Issue.record("A second host acquired the live socket.")
            return CommandLineLocalReply(standardOutput: "", standardError: "", exitCode: 1)
        } == nil)
        let attempt = await Task.detached {
            CommandLineLocalSocket.request(["vehicles", "--refresh"], directory: directory)
        }.value
        withExtendedLifetime(host) {
            if case .replied(let reply) = attempt {
                #expect(reply.standardOutput == "app session\n")
                #expect(reply.exitCode == 0)
            } else {
                Issue.record("The live host did not reply.")
            }
        }
    }

    @Test
    func secondProcessCanReceiveAReplyWithoutVehicleCredentials() async throws {
        let directory = URL(fileURLWithPath: "/tmp", isDirectory: true)
            .appendingPathComponent("hisingen-cli-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let host = try #require(CommandLineLocalHost(directory: directory) { arguments in
            #expect(arguments == ["vehicles", "--refresh", "--json"])
            return CommandLineLocalReply(standardOutput: "fixture", standardError: "", exitCode: 0)
        })

        let client = Process()
        client.executableURL = URL(fileURLWithPath: "/usr/bin/env")
        client.arguments = ["python3", "-c", """
            import json, socket, struct, sys
            request = json.dumps({"version": 1, "arguments": ["vehicles", "--refresh", "--json"]}).encode()
            with socket.socket(socket.AF_UNIX) as channel:
                channel.settimeout(5)
                channel.connect(sys.argv[1])
                channel.sendall(struct.pack(">I", len(request)) + request)
                with channel.makefile("rb") as stream:
                    size = struct.unpack(">I", stream.read(4))[0]
                    reply = json.loads(stream.read(size))
            assert reply == {"standardOutput": "fixture", "standardError": "", "exitCode": 0}
            """, directory.appendingPathComponent("rpc").path]
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            client.terminationHandler = { process in
                if process.terminationStatus == 0 {
                    continuation.resume()
                } else {
                    continuation.resume(throwing: CocoaError(.fileReadUnknown))
                }
            }
            do { try client.run() }
            catch { continuation.resume(throwing: error) }
        }
        withExtendedLifetime(host) {}
    }

    @Test
    func missingSocketLeavesTheStandalonePathAvailable() {
        let directory = URL(fileURLWithPath: "/tmp/hisingen-cli-\(UUID().uuidString)")
        if case .standalone = CommandLineLocalSocket.request(["vehicles", "--refresh"], directory: directory) {
            return
        }
        Issue.record("The absent host suppressed standalone execution.")
    }
}
