import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    /// Off until the reader allows it: whatever an AI tool reads can leave this Mac with it.
    /// Deliberately not part of a settings export, so each Mac is allowed on its own.
    var allowAIToolReads: Bool {
        get { d.bool(forKey: "allow_ai_tool_reads") }
        set { d.set(newValue, forKey: "allow_ai_tool_reads") }
    }
}

/// `hisingen cli mcp`: a Model Context Protocol server on standard input and output with one
/// read-only tool.
///
/// The whole surface is the snapshot without names, VINs or private trips. It holds no provider,
/// session or command dispatcher, so there is nothing a request could talk it into sending. Its
/// sentences are protocol text for the calling program and are not translated.
@MainActor
struct CommandLineAITools {
    static let toolName = "vehicle_history"

    var preferences: PreferencesStore = .shared
    var database: VehicleDatabase = .shared
    var stateStore: VehicleStateStore?
    var now: () -> Date = { Date() }

    /// Answers one message. A notification gets no answer.
    func respond(to line: String) async -> String? {
        guard let message = (try? JSONSerialization.jsonObject(with: Data(line.utf8))) as? [String: Any],
              let method = message["method"] as? String else {
            return failure(NSNull(), -32700, "Not a JSON-RPC request.")
        }
        guard let id = message["id"] else { return nil }
        let params = message["params"] as? [String: Any] ?? [:]
        switch method {
        case "initialize":
            return success(id, [
                "protocolVersion": params["protocolVersion"] as? String ?? "2025-06-18",
                "capabilities": ["tools": [String: Any]()],
                "serverInfo": ["name": "hisingen", "version": "\(CommandLineSnapshot.schemaVersion)"],
            ])
        case "ping":
            return success(id, [:])
        case "tools/list":
            return success(id, ["tools": [Self.tool]])
        case "tools/call":
            return await call(id, params)
        default:
            return failure(id, -32601, "Unknown method.")
        }
    }

    private static var tool: [String: Any] {
        [
            "name": toolName,
            "description": "Reads this Mac's stored vehicle history: charging plans, command outcomes, trips, "
                + "period totals and electricity prices. No names, VINs or locations. It cannot send commands.",
            "annotations": ["readOnlyHint": true],
            "inputSchema": [
                "type": "object",
                "additionalProperties": false,
                "properties": [
                    "car": ["type": "string", "description": "An opaque car reference from an earlier answer."],
                    "days": ["type": "integer", "minimum": 1, "maximum": 366],
                ],
            ],
        ]
    }

    private func call(_ id: Any, _ params: [String: Any]) async -> String {
        guard params["name"] as? String == Self.toolName else { return failure(id, -32602, "Unknown tool.") }
        let arguments = params["arguments"] as? [String: Any] ?? [:]
        guard Set(arguments.keys).isSubset(of: ["car", "days"]) else {
            return failure(id, -32602, "Only car and days can be given.")
        }
        // Read on every call, so turning the permission off ends access at once.
        guard preferences.allowAIToolReads else {
            return toolResult(id, "Reading is not allowed. Turn it on in Hisingen under Settings, Privacy.",
                              isError: true)
        }
        let days = arguments["days"] as? Int ?? 30
        guard (1...366).contains(days) else { return failure(id, -32602, "days must be from 1 to 366.") }
        do {
            var snapshot = try await CommandLineSnapshotBuilder(
                preferences: preferences, database: database, stateStore: stateStore)
                .build(vehicle: nil, days: days, identify: false, includesPrivateTrips: false, now: now())
            if let car = arguments["car"] as? String {
                // Only a reference selects a car; accepting a name would let a caller probe for names.
                let matching = snapshot.cars.filter { $0.car == car }
                guard !matching.isEmpty else { return toolResult(id, "No car has that reference.", isError: true) }
                snapshot.cars = matching
            }
            return toolResult(id, snapshot.json(), isError: false)
        } catch {
            return toolResult(id, "The history could not be read.", isError: true)
        }
    }

    private func toolResult(_ id: Any, _ text: String, isError: Bool) -> String {
        success(id, ["content": [["type": "text", "text": text]], "isError": isError])
    }

    private func success(_ id: Any, _ result: [String: Any]) -> String {
        encode(["jsonrpc": "2.0", "id": id, "result": result])
    }

    private func failure(_ id: Any, _ code: Int, _ message: String) -> String {
        encode(["jsonrpc": "2.0", "id": id, "error": ["code": code, "message": message]])
    }

    /// One line: the transport separates messages with newlines.
    private func encode(_ object: [String: Any]) -> String {
        let data = try? JSONSerialization.data(withJSONObject: object, options: [.sortedKeys, .withoutEscapingSlashes])
        return data.flatMap { String(data: $0, encoding: .utf8) }
            ?? #"{"jsonrpc":"2.0","id":null,"error":{"code":-32603,"message":"Internal error."}}"#
    }
}
