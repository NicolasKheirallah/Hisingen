import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Phone alert redaction")
@MainActor
struct PhoneRedactionTests {
    private let secrets = ["Nicolas", "Volvo XC40", "Hisingsbacka 12", "YSMTEST0000000001", "ABC123"]
    private var revealing: PhoneAlert {
        PhoneAlert(title: "Nicolas Volvo XC40: ABC123", body: "At Hisingsbacka 12, YSMTEST0000000001", isUrgent: true)
    }

    private func payload(private destinations: Set<PhoneDestination>, target: PhoneAlertTarget) async throws -> String {
        let transport = MockHomeAssistantTransport()
        transport.route({ _ in true }, { _ in .json("[]") })
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        try keychain.saveHomeAssistantToken("token")
        let sender = PhoneAlertSender(keychain: keychain, homeAssistantAddress: "http://homeassistant.local:8123",
                                      genericDestinations: destinations, transport: transport)
        try sender.save(target)
        try await sender.send(revealing)
        let request = try #require(transport.requests.last)
        let body = try #require(request.httpBody)
        return String(decoding: body, as: UTF8.self) + (request.url?.absoluteString ?? "")
    }

    @Test("A private destination receives no name, place or identifier")
    func privatePayload() async throws {
        let targets: [PhoneAlertTarget] = [
            .ntfy(server: PhoneAlertTarget.defaultServer, topic: "topic", token: nil),
            .homeAssistant(service: "mobile_app_phone")
        ]
        for target in targets {
            let text = try await payload(private: [target.destination], target: target)
            for secret in secrets { #expect(!text.contains(secret)) }
            #expect(text.contains("Hisingen"))
        }
    }

    @Test("Privacy is chosen for each destination")
    func perDestination() async throws {
        let text = try await payload(private: [.homeAssistant],
                                     target: .ntfy(server: PhoneAlertTarget.defaultServer, topic: "topic", token: nil))
        #expect(text.contains("Hisingsbacka 12"))
    }

    @Test("Private notification details covers every destination")
    func globalPrivacy() throws {
        let preferences = PreferencesStore(defaults: try #require(UserDefaults(suiteName: TestDefaults.suite("phone.\(UUID())"))))
        preferences.privateNotificationDetails = false
        preferences.setGenericPhoneAlerts(true, for: .ntfy)
        #expect(preferences.genericPhoneDestinations == [.ntfy])
        preferences.privateNotificationDetails = true
        #expect(preferences.genericPhoneDestinations == Set(PhoneDestination.allCases))
    }
}
