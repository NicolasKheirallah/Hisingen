import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Phone alerts")
struct PhoneAlertTests {
    private func keychain() -> KeychainStore { KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)") }

    @Test("An ntfy alert is posted to the server root with its topic, text and priority")
    func ntfy() async throws {
        let transport = MockHomeAssistantTransport()
        transport.route({ $0.url?.host == "ntfy.sh" }, { _ in .json("{}") })
        let sender = PhoneAlertSender(keychain: keychain(), transport: transport)
        try sender.save(try .ntfy(server: "", topic: " my-topic_1 ", tokenText: "tk_test"))
        try await sender.send(PhoneAlert(title: "Låst upp", body: "Bilen är olåst", isUrgent: true))
        let request = try #require(transport.requests.first)
        let body = try #require(request.httpBody.flatMap { try JSONSerialization.jsonObject(with: $0) as? [String: Any] })
        #expect(request.httpMethod == "POST")
        #expect(request.value(forHTTPHeaderField: "Authorization") == "Bearer tk_test")
        #expect(body["topic"] as? String == "my-topic_1")
        #expect(body["title"] as? String == "Låst upp")
        #expect(body["priority"] as? Int == 5)
    }

    @Test("A Home Assistant alert calls the phone's notify action")
    func homeAssistant() async throws {
        let transport = MockHomeAssistantTransport()
        transport.route("POST", "/api/services/notify/mobile_app_phone", .json("[]"))
        let keychain = keychain()
        try keychain.saveHomeAssistantToken("token")
        let sender = PhoneAlertSender(keychain: keychain, homeAssistantAddress: "http://homeassistant.local:8123", transport: transport)
        try sender.save(try .homeAssistant(serviceText: "notify.mobile_app_phone"))
        try await sender.send(PhoneAlert(title: "A", body: "B"))
        #expect(transport.requests(path: "/api/services/notify/mobile_app_phone").count == 1)
    }

    @Test("Unusable targets are refused before anything is stored")
    func validation() {
        #expect(throws: PhoneAlertError.invalidTopic) { try PhoneAlertTarget.ntfy(server: "", topic: "two words", tokenText: "") }
        #expect(throws: PhoneAlertError.invalidServer) { try PhoneAlertTarget.ntfy(server: "http://example.com", topic: "a", tokenText: "") }
        #expect(throws: PhoneAlertError.invalidService) { try PhoneAlertTarget.homeAssistant(serviceText: "light.turn_on/../x") }
        #expect(throws: Never.self) { try PhoneAlertTarget.ntfy(server: "http://192.168.1.5:8080", topic: "a", tokenText: "") }
    }

    @Test("A refused alert and a missing target are reported")
    func failures() async {
        let transport = MockHomeAssistantTransport()
        transport.route({ _ in true }, { _ in .json("{}", status: 403) })
        let sender = PhoneAlertSender(keychain: keychain(), transport: transport)
        await #expect(throws: PhoneAlertError.notSetUp) { try await sender.send(PhoneAlert(title: "A", body: "B")) }
        try? sender.save(.ntfy(server: PhoneAlertTarget.defaultServer, topic: "a", token: nil))
        await #expect(throws: PhoneAlertError.refused(403)) { try await sender.send(PhoneAlert(title: "A", body: "B")) }
    }
}
