import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    /// Whether alerts also go to a phone. The address they go to is in the Keychain.
    var phoneAlertsEnabled: Bool {
        get { d.bool(forKey: "phone_alerts_enabled") }
        set { d.set(newValue, forKey: "phone_alerts_enabled") }
    }
}

/// The kind of place phone alerts go to. Privacy is chosen for each one.
enum PhoneDestination: String, CaseIterable, Sendable {
    case ntfy, homeAssistant
}

extension PreferencesStore {
    private static func genericPhoneAlertKey(_ destination: PhoneDestination) -> String {
        "phone_alerts_generic_\(destination.rawValue)"
    }

    func setGenericPhoneAlerts(_ generic: Bool, for destination: PhoneDestination) {
        d.set(generic, forKey: Self.genericPhoneAlertKey(destination))
    }

    func genericPhoneAlertsChosen(for destination: PhoneDestination) -> Bool {
        d.bool(forKey: Self.genericPhoneAlertKey(destination))
    }

    /// Destinations that receive only the generic text. Private notification details covers them all.
    var genericPhoneDestinations: Set<PhoneDestination> {
        Set(PhoneDestination.allCases.filter { privateNotificationDetails || genericPhoneAlertsChosen(for: $0) })
    }
}

/// The one place alerts are copied to: an ntfy topic, or a phone in the reader's Home Assistant.
enum PhoneAlertTarget: Codable, Equatable, Sendable {
    case ntfy(server: String, topic: String, token: String?)
    /// The part after `notify.` in Home Assistant, such as `mobile_app_my_phone`.
    case homeAssistant(service: String)

    static let defaultServer = "https://ntfy.sh"

    var destination: PhoneDestination {
        switch self {
        case .ntfy: return .ntfy
        case .homeAssistant: return .homeAssistant
        }
    }

    static func ntfy(server: String, topic: String, tokenText: String) throws -> Self {
        let name = topic.trimmingCharacters(in: .whitespacesAndNewlines)
        guard name.range(of: "^[-_A-Za-z0-9]{1,64}$", options: .regularExpression) != nil else { throw PhoneAlertError.invalidTopic }
        let typed = server.trimmingCharacters(in: .whitespacesAndNewlines)
        guard case .success(let url) = HomeAssistantAddress.normalise(typed.isEmpty ? defaultServer : typed), let host = url.host,
              url.scheme == "https" || HostAddress.isLocalHost(host) else { throw PhoneAlertError.invalidServer }
        let token = tokenText.trimmingCharacters(in: .whitespacesAndNewlines)
        return .ntfy(server: url.absoluteString, topic: name, token: token.isEmpty ? nil : token)
    }

    static func homeAssistant(serviceText: String) throws -> Self {
        var name = serviceText.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if name.hasPrefix("notify.") { name.removeFirst("notify.".count) }
        guard name.range(of: "^[a-z0-9_]+$", options: .regularExpression) != nil else { throw PhoneAlertError.invalidService }
        return .homeAssistant(service: name)
    }
}

enum PhoneAlertError: LocalizedError, Equatable {
    case invalidTopic, invalidServer, invalidService, notSetUp, homeAssistantMissing, refused(Int)

    var errorDescription: String? {
        switch self {
        case .invalidTopic: return L10n.text("A topic has up to 64 letters, digits, hyphens or underscores.")
        case .invalidServer: return L10n.text("Enter an https address, or a server on your own network.")
        case .invalidService: return L10n.text("Enter the action name from Home Assistant, such as notify.mobile_app_my_phone.")
        case .notSetUp: return L10n.text("Choose where phone alerts should go first.")
        case .homeAssistantMissing: return L10n.text("Connect Hisingen to Home Assistant first, under Home Charging.")
        case .refused(let status): return L10n.format("The server refused the alert (%d).", status)
        }
    }
}

struct PhoneAlert: Equatable, Sendable {
    var title: String
    var body: String
    var isUrgent = false
    /// Arrives without a sound: a routine alert, or one sent in the reader's quiet hours.
    var isQuiet = false

    /// What a private destination receives. It is built from fixed text only, so no name, place or
    /// identifier from the original alert can reach it.
    var generic: PhoneAlert {
        PhoneAlert(title: "Hisingen", body: L10n.text("Open Hisingen for details."),
                   isUrgent: isUrgent, isQuiet: isQuiet)
    }
}

/// Copies an alert to the phone. It sends the text the Mac's own banner shows, or only the generic
/// text to a destination set to private.
struct PhoneAlertSender: Sendable {
    let keychain: KeychainStore
    /// The Home Assistant address the reader saved for home charging.
    var homeAssistantAddress: String?
    var genericDestinations: Set<PhoneDestination> = []
    var transport: any HomeAssistantTransport = URLSessionHomeAssistantTransport()

    func readTarget() async throws -> PhoneAlertTarget? {
        guard let text = try keychain.readPhoneAlertTarget() else { return nil }
        return try JSONDecoder().decode(PhoneAlertTarget.self, from: Data(text.utf8))
    }

    func save(_ target: PhoneAlertTarget) throws {
        try keychain.savePhoneAlertTarget(String(decoding: try JSONEncoder().encode(target), as: UTF8.self))
    }

    func send(_ alert: PhoneAlert) async throws {
        guard let target = try await readTarget() else { throw PhoneAlertError.notSetUp }
        let alert = genericDestinations.contains(target.destination) ? alert.generic : alert
        switch target {
        case .ntfy(let server, let topic, let token):
            let (_, response) = try await transport.send(try Self.ntfyRequest(alert, server: server, topic: topic, token: token))
            guard (200..<300).contains(response.statusCode) else { throw PhoneAlertError.refused(response.statusCode) }
        case .homeAssistant(let service):
            guard let homeAssistantAddress, case .success(let url) = HomeAssistantAddress.normalise(homeAssistantAddress),
                  let token = try keychain.readHomeAssistantToken(), !token.isEmpty else { throw PhoneAlertError.homeAssistantMissing }
            _ = try await HomeAssistantClient(baseURL: url, token: token, transport: transport)
                .callService(domain: "notify", service: service, data: Self.homeAssistantData(alert))
        }
    }

    /// ntfy's JSON form, which takes any text. Its header form would need the title encoded.
    static func ntfyRequest(_ alert: PhoneAlert, server: String, topic: String, token: String?) throws -> URLRequest {
        guard let url = URL(string: server) else { throw PhoneAlertError.invalidServer }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.timeoutInterval = 15
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token { request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "topic": topic, "title": alert.title, "message": alert.body,
            "priority": alert.isUrgent ? 5 : (alert.isQuiet ? 2 : 3)
        ] as [String: Any])
        return request
    }

    static func homeAssistantData(_ alert: PhoneAlert) -> HAJSONValue {
        let level = alert.isUrgent ? "time-sensitive" : (alert.isQuiet ? "passive" : "active")
        return .object([
            "title": .string(alert.title), "message": .string(alert.body),
            "data": .object([
                "push": .object(["interruption-level": .string(level)]),
                "importance": .string(alert.isUrgent ? "high" : (alert.isQuiet ? "low" : "default"))
            ])
        ])
    }
}
