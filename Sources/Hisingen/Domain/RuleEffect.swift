import Foundation
@testable import HisingenSupport

/// What a rule does instead of sending a command to the car. None of these reaches the vehicle.
enum RuleEffect: Codable, Equatable, Sendable {
    case notify
    case shortcut(name: String)
    case webhook(url: String)

    var title: String {
        switch self {
        case .notify: return L10n.text("Notify me")
        case .shortcut(let name):
            return name.isEmpty ? L10n.text("Run a Shortcut") : L10n.format("Run the Shortcut %@", name)
        case .webhook: return L10n.text("Send a webhook")
        }
    }

    /// A webhook goes over HTTPS, or over plain HTTP only to this Mac or a name on the local network.
    static func webhookURL(_ text: String) -> URL? {
        guard let url = URL(string: text.trimmingCharacters(in: .whitespacesAndNewlines)),
              let host = url.host?.lowercased(), !host.isEmpty, url.user == nil else { return nil }
        if url.scheme == "https" { return url }
        return url.scheme == "http" && (host == "localhost" || host == "127.0.0.1" || host.hasSuffix(".local")) ? url : nil
    }

    static func shortcutURL(_ name: String) -> URL? {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        var components = URLComponents()
        components.scheme = "shortcuts"
        components.host = "run-shortcut"
        components.queryItems = [URLQueryItem(name: "name", value: trimmed)]
        return components.url
    }

    /// Everything a webhook carries: which rule, what kind of start and when. No car, VIN or place.
    static func webhookBody(ruleID: UUID, kind: String, at date: Date) -> Data {
        let body = ["source": "hisingen", "rule": ruleID.uuidString, "trigger": kind,
                    "time": ISO8601DateFormatter().string(from: date)]
        return (try? JSONSerialization.data(withJSONObject: body, options: [.sortedKeys, .prettyPrinted])) ?? Data()
    }
}
