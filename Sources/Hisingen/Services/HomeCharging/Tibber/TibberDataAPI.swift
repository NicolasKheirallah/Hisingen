import CryptoKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The reader's own Tibber Data API client and the tokens it was given. Kept as one Keychain item.
struct TibberDataCredentials: Codable, Equatable, Sendable {
    var clientID: String
    var clientSecret: String
    var accessToken: String
    var refreshToken: String
    var expiresAt: Date
}

enum TibberDataError: Error, LocalizedError, Equatable {
    case signInRefused
    case clientRefused
    case noPrices
    case unreachable

    var errorDescription: String? {
        switch self {
        case .signInRefused: return L10n.text("Tibber did not complete the sign-in. Try again.")
        case .clientRefused: return L10n.text("Tibber refused the Client ID or secret.")
        case .noPrices: return L10n.text("Tibber returned no grid prices for this account.")
        case .unreachable: return L10n.text("Tibber could not be reached.")
        }
    }
}

/// One quarter-hour from the Data API: what Tibber bills, and what the grid company and the state bill.
struct TibberDataPrice: Equatable, Sendable {
    var start: Date
    var price: Double
    /// Grid fee, energy tax and distribution fees. `nil` when Tibber bills them inside `price`.
    var thirdParty: Double?
}

/// Tibber's Data API: sign-in, token refresh and prices. An actor, so two callers never spend the
/// same refresh token.
actor TibberDataClient {
    static let shared = TibberDataClient()
    static let redirectURI = "http://localhost:8976/tibber/callback"
    static let scope = "openid profile email offline_access data-api-user-read data-api-homes-read data-api-prices-read"
    private static let tokenURL = URL(string: "https://thewall.tibber.com/connect/token")!
    private static let base = "https://data-api.tibber.com/v1/homes"
    private static let maximumPages = 62

    private let transport: any HomeAssistantTransport

    init(transport: any HomeAssistantTransport = URLSessionHomeAssistantTransport()) {
        self.transport = transport
    }

    static func authorizeURL(clientID: String, state: String, verifier: String) -> URL {
        var components = URLComponents(string: "https://thewall.tibber.com/connect/authorize")!
        components.queryItems = [
            URLQueryItem(name: "client_id", value: clientID),
            URLQueryItem(name: "redirect_uri", value: redirectURI),
            URLQueryItem(name: "response_type", value: "code"),
            URLQueryItem(name: "scope", value: scope),
            URLQueryItem(name: "state", value: state),
            URLQueryItem(name: "code_challenge", value: challenge(verifier)),
            URLQueryItem(name: "code_challenge_method", value: "S256")
        ]
        return components.url!
    }

    static func randomToken() -> String {
        base64URL(Data((0..<48).map { _ in UInt8.random(in: .min ... .max) }))
    }

    static func challenge(_ verifier: String) -> String {
        base64URL(Data(SHA256.hash(data: Data(verifier.utf8))))
    }

    private static func base64URL(_ data: Data) -> String {
        data.base64EncodedString().replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
    }

    func exchange(code: String, verifier: String, clientID: String, clientSecret: String) async throws -> TibberDataCredentials {
        try await token([
            "grant_type": "authorization_code", "code": code, "redirect_uri": Self.redirectURI,
            "code_verifier": verifier, "client_id": clientID, "client_secret": clientSecret
        ], clientID: clientID, clientSecret: clientSecret, previousRefresh: "")
    }

    /// Prices from `start` to `end` for the home. `load` and `save` reach the Keychain; a rotated
    /// refresh token is saved before anything else can fail.
    func prices(homeID: String, from start: Date, to end: Date,
                load: @MainActor @Sendable () -> TibberDataCredentials?,
                save: @MainActor @Sendable (TibberDataCredentials) throws -> Void) async throws -> [TibberDataPrice] {
        guard var credentials = await load() else { return [] }
        if credentials.expiresAt.timeIntervalSinceNow < 60 {
            credentials = try await token([
                "grant_type": "refresh_token", "refresh_token": credentials.refreshToken,
                "client_id": credentials.clientID, "client_secret": credentials.clientSecret
            ], clientID: credentials.clientID, clientSecret: credentials.clientSecret,
               previousRefresh: credentials.refreshToken)
            try await save(credentials)
        }
        let listing = try await get(Self.base, token: credentials.accessToken)
        let homes = ((listing["homes"] as? [[String: Any]]) ?? []).compactMap { $0["id"] as? String }
        // One home needs no matching. With several, only the connected one may answer.
        guard let home = homes.count == 1 ? homes.first : homes.first(where: { $0 == homeID }),
              let encoded = home.addingPercentEncoding(withAllowedCharacters: .alphanumerics.union(.init(charactersIn: "-_"))) else {
            throw TibberDataError.noPrices
        }
        var rows: [Date: TibberDataPrice] = [:]
        var cursor = start
        for _ in 0..<Self.maximumPages where cursor < end {
            let since = cursor.ISO8601Format()
            let page = try await get("\(Self.base)/\(encoded)/prices?since=\(since)", token: credentials.accessToken)
            let found = Self.rows(page)
            found.forEach { rows[$0.start] = $0 }
            guard let last = found.map(\.start).max(), last.addingTimeInterval(900) > cursor else { break }
            cursor = last.addingTimeInterval(900)
        }
        return rows.values.sorted { $0.start < $1.start }
    }

    /// Every `{time, consumption}` object in the answer. The documentation names the fields but not
    /// the envelope around them, so the envelope is not relied on.
    static func rows(_ value: Any) -> [TibberDataPrice] {
        if let array = value as? [Any] { return array.flatMap { rows($0) } }
        guard let object = value as? [String: Any] else { return [] }
        guard let consumption = object["consumption"] as? [String: Any] else {
            return object.values.flatMap { rows($0) }
        }
        guard let time = object["time"] as? String, let start = date(time),
              let price = (consumption["subsidizedPrice"] ?? consumption["price"]) as? Double else { return [] }
        return [TibberDataPrice(start: start, price: price, thirdParty: consumption["thirdPartyPrice"] as? Double)]
    }

    private static func date(_ text: String) -> Date? {
        if let date = try? Date.ISO8601FormatStyle().parse(text) { return date }
        return try? Date.ISO8601FormatStyle(includingFractionalSeconds: true).parse(text)
    }

    private func get(_ address: String, token: String) async throws -> [String: Any] {
        guard let url = URL(string: address) else { throw TibberDataError.unreachable }
        var request = URLRequest(url: url)
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        let (data, response) = try await send(request)
        if response.statusCode == 401 { throw TibberDataError.signInRefused }
        guard response.statusCode == 200,
              let object = try? JSONSerialization.jsonObject(with: data) else {
            throw response.statusCode == 403 ? TibberDataError.noPrices : TibberDataError.unreachable
        }
        return object as? [String: Any] ?? ["homes": object]
    }

    private func token(_ form: [String: String], clientID: String, clientSecret: String,
                       previousRefresh: String) async throws -> TibberDataCredentials {
        var request = URLRequest(url: Self.tokenURL)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        request.httpBody = Data(form.map { key, value in
            "\(key)=\(value.addingPercentEncoding(withAllowedCharacters: allowed) ?? "")"
        }.joined(separator: "&").utf8)
        let (data, response) = try await send(request)
        let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        guard response.statusCode == 200, let access = object["access_token"] as? String else {
            if object["error"] as? String == "invalid_client" { throw TibberDataError.clientRefused }
            throw response.statusCode >= 500 ? TibberDataError.unreachable : TibberDataError.signInRefused
        }
        let refresh = object["refresh_token"] as? String ?? previousRefresh
        guard !refresh.isEmpty else { throw TibberDataError.signInRefused }
        return TibberDataCredentials(
            clientID: clientID, clientSecret: clientSecret, accessToken: access, refreshToken: refresh,
            expiresAt: Date().addingTimeInterval(object["expires_in"] as? Double ?? 3_600))
    }

    private func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        var request = request
        request.setValue("Hisingen", forHTTPHeaderField: "User-Agent")
        do { return try await transport.send(request) } catch is CancellationError {
            throw CancellationError()
        } catch { throw TibberDataError.unreachable }
    }
}
