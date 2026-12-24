import dnssd
import Foundation
import Network
import Observation

/// Looks for Home Assistant on the local network while the setup form is open. It announces itself
/// over Bonjour with the address it wants to be reached at.
@MainActor
@Observable
final class HomeAssistantFinder {
    struct Server: Identifiable, Equatable, Sendable {
        let name: String
        let address: String
        var id: String { address }
    }

    private(set) var servers: [Server] = []
    /// True after macOS refused local network access, which looks the same as finding nothing.
    private(set) var isDenied = false

    @ObservationIgnored private var browser: NWBrowser?

    /// Starts over when a search is already running, which is what trying again after a refusal needs.
    func start() {
        stop()
        isDenied = false
        let browser = NWBrowser(for: .bonjourWithTXTRecord(type: "_home-assistant._tcp", domain: nil), using: .tcp)
        browser.browseResultsChangedHandler = { [weak self] results, _ in
            let found = results.compactMap(Self.server(from:)).sorted { $0.name < $1.name }
            Task { @MainActor in self?.servers = found }
        }
        browser.stateUpdateHandler = { [weak self] state in
            let denied = if case .waiting(.dns(let code)) = state { code == DNSServiceErrorType(kDNSServiceErr_PolicyDenied) } else { false }
            Task { @MainActor in self?.isDenied = denied }
        }
        self.browser = browser
        browser.start(queue: .main)
    }

    func stop() {
        browser?.cancel()
        browser = nil
    }

    nonisolated private static func server(from result: NWBrowser.Result) -> Server? {
        guard case .service(let service, _, _, _) = result.endpoint, case .bonjour(let record) = result.metadata else { return nil }
        return server(service: service, record: record.dictionary)
    }

    /// The address comes from the network, so only a plain web address is offered.
    nonisolated static func server(service: String, record: [String: String]) -> Server? {
        let candidates = ["internal_url", "base_url", "external_url"].compactMap { record[$0] }
        guard let address = candidates.first(where: { text in
            guard let url = URL(string: text), let scheme = url.scheme?.lowercased(), url.host?.isEmpty == false else { return false }
            return ["http", "https"].contains(scheme) && url.user == nil
        }) else { return nil }
        let name = record["location_name"].flatMap { $0.isEmpty ? nil : $0 } ?? service
        return Server(name: name, address: address)
    }
}
