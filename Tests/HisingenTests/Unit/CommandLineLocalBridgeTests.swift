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
    func missingSocketLeavesTheStandalonePathAvailable() {
        let directory = URL(fileURLWithPath: "/tmp/hisingen-cli-\(UUID().uuidString)")
        if case .standalone = CommandLineLocalSocket.request(["vehicles", "--refresh"], directory: directory) {
            return
        }
        Issue.record("The absent host suppressed standalone execution.")
    }
}
