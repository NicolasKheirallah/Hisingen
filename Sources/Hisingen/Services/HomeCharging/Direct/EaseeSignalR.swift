import Foundation

struct EaseeSignalR {
    enum Event: Equatable, Sendable {
        case subscribe
        case update(Int, String, Date)
    }

    let serial: String
    private var handshaking = true
    private var latest: [Int: Date] = [:]
    private var buffer = ""

    init(serial: String) { self.serial = serial }

    mutating func receive(_ text: String) throws -> [Event] {
        buffer += text
        guard buffer.utf8.count <= 1_048_576 else { throw URLError(.dataLengthExceedsMaximum) }
        var events: [Event] = []
        while let end = buffer.firstIndex(of: "\u{1e}") {
            let record = Data(buffer[..<end].utf8)
            buffer.removeSubrange(...end)
            guard let object = try JSONSerialization.jsonObject(with: record) as? [String: Any],
                  object["error"] == nil, object["type"] as? Int != 7 else { throw URLError(.badServerResponse) }
            if handshaking {
                guard object["type"] == nil else { throw URLError(.badServerResponse) }
                handshaking = false
                events.append(.subscribe)
                continue
            }
            guard object["type"] as? Int == 1, object["target"] as? String == "ProductUpdate",
                  let row = (object["arguments"] as? [[String: Any]])?.first,
                  (row["mid"] as? String)?.caseInsensitiveCompare(serial) == .orderedSame,
                  let id = row["id"] as? Int, EaseeProvider.Observation.all.contains(id),
                  let value = row["value"] as? String ?? (row["value"] as? NSNumber)?.stringValue,
                  let stamp = row["timestamp"] as? String,
                  let time = DirectChargerDates.parse(stamp),
                  time > latest[id, default: .distantPast],
                  LooseJSON.double(value)?.isFinite == true || LooseJSON.bool(value) != nil else { continue }
            latest[id] = time
            events.append(.update(id, value, time))
        }
        return events
    }

    func subscription() throws -> String {
        let payload: [String: Any] = ["type": 1, "target": "SubscribeWithCurrentState",
                                      "invocationId": "1", "arguments": [serial, true] as [Any]]
        return String(decoding: try JSONSerialization.data(withJSONObject: payload), as: UTF8.self) + "\u{1e}"
    }

    static func listen(serial: String, token: String,
                       update: @escaping @MainActor @Sendable (Int, String, Date) -> Void) async throws {
        let session = URLSession(configuration: .ephemeral,
                                 delegate: CredentialRedirectGuard(refusesEveryHostChange: true), delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        var request = URLRequest(url: URL(string: "wss://streams.easee.com/hubs/products")!)
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        let socket = session.webSocketTask(with: request)
        socket.resume()
        try await withTaskCancellationHandler {
            try await socket.send(.string("{\"protocol\":\"json\",\"version\":1}\u{1e}"))
            let heartbeat = Task {
                do {
                    while !Task.isCancelled {
                        try await Task.sleep(for: .seconds(15))
                        try await socket.send(.string("{\"type\":6}\u{1e}"))
                    }
                } catch { socket.cancel() }
            }
            defer { heartbeat.cancel() }
            var stream = Self(serial: serial)
            while !Task.isCancelled {
                let timeout = Task {
                    try await Task.sleep(for: .seconds(45))
                    socket.cancel()
                }
                defer { timeout.cancel() }
                let text: String
                switch try await socket.receive() {
                case .string(let message): text = message
                case .data(let data): text = String(decoding: data, as: UTF8.self)
                @unknown default: throw URLError(.cannotDecodeContentData)
                }
                for event in try stream.receive(text) {
                    switch event {
                    case .subscribe: try await socket.send(.string(stream.subscription()))
                    case .update(let id, let value, let date): await update(id, value, date)
                    }
                }
            }
        } onCancel: { socket.cancel() }
    }
}
