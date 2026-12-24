import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("AI tool access")
@MainActor
struct CommandLineAIToolsTests {
    private let vin = "YSMAITOOLS0000001"

    private func server(allowed: Bool) throws -> (CommandLineAITools, ScopedPreferences) {
        let scoped = ScopedPreferences(label: "ai-tools")
        scoped.defaults.set([vin], forKey: "polestar_known_vins_v1")
        scoped.store.setVehicleNickname("Secret Name", for: vin)
        scoped.store.allowAIToolReads = allowed
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        return (CommandLineAITools(preferences: scoped.store, database: database), scoped)
    }

    private func call(_ arguments: String, name: String = "vehicle_history") -> String {
        #"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"\#(name)","arguments":\#(arguments)}}"#
    }

    @Test
    func readingIsRefusedUntilAllowedAndStopsWhenWithdrawn() async throws {
        let (tools, scoped) = try server(allowed: false)
        let refused = try #require(await tools.respond(to: call("{}")))
        #expect(refused.contains("not allowed"))
        #expect(!refused.contains("car-"))

        scoped.store.allowAIToolReads = true
        let allowed = try #require(await tools.respond(to: call("{}")))
        #expect(allowed.contains("car-"))
        #expect(!allowed.contains("\n"))

        scoped.store.allowAIToolReads = false
        #expect(try #require(await tools.respond(to: call("{}"))).contains("not allowed"))
    }

    @Test
    func commandsAndPrivateFieldsAreDenied() async throws {
        let (tools, scoped) = try server(allowed: true)
        // The scoped suite is emptied when it is released.
        defer { withExtendedLifetime(scoped) {} }
        for request in [call("{}", name: "send_command"), call(#"{"identify":true}"#),
                        call(#"{"command":"unlock"}"#),
                        #"{"jsonrpc":"2.0","id":2,"method":"vehicle/unlock"}"#] {
            #expect(try #require(await tools.respond(to: request)).contains("\"error\""))
        }
        let listed = try #require(await tools.respond(to: #"{"jsonrpc":"2.0","id":3,"method":"tools/list"}"#))
        #expect(listed.components(separatedBy: "\"inputSchema\"").count == 2)

        let answer = try #require(await tools.respond(to: call("{}")))
        #expect(answer.contains("car-"))
        #expect(!answer.contains(vin))
        #expect(!answer.contains("Secret Name"))
        #expect(try #require(await tools.respond(to: call(#"{"car":"Secret Name"}"#))).contains("No car"))
    }

    @Test
    func notificationsGetNoAnswer() async throws {
        let (tools, _) = try server(allowed: false)
        #expect(await tools.respond(to: #"{"jsonrpc":"2.0","method":"notifications/initialized"}"#) == nil)
    }

    @Test
    func theCommandTakesNoArguments() throws {
        #expect(try CommandLineInvocation.parse(["mcp"]) == .aiTools)
        #expect(throws: CommandLineUsageError.self) { try CommandLineInvocation.parse(["mcp", "--confirm"]) }
    }
}
