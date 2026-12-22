import Foundation
@testable import HisingenDomain

/// A signed-in vendor account without its password: the token the vendor issued for it, and the
/// account name so the sign-in form can be filled in again.
struct VendorSession: Codable, Equatable, Sendable, CustomStringConvertible {
    var username: String
    var token: String
    /// Only for a token that is used directly and says when it ends. A refresh token has none.
    var expiresAt: Date?

    var description: String { "VendorSession(redacted)" }
}

/// What the Keychain holds for a charger or meter account. A password item is one saved by an
/// earlier version, or one for a vendor that issues nothing longer-lived.
enum VendorLogin: Equatable, Sendable, CustomStringConvertible {
    case session(VendorSession)
    case password(DirectChargerCredentials)

    var description: String { "VendorLogin(redacted)" }

    var username: String {
        switch self {
        case .session(let session): return session.username
        case .password(let credentials): return credentials.username
        }
    }

    init?(json: String) {
        let data = Data(json.utf8)
        let decoder = JSONDecoder()
        if let session = try? decoder.decode(VendorSession.self, from: data), !session.token.isEmpty {
            self = .session(session)
        } else if let credentials = try? decoder.decode(DirectChargerCredentials.self, from: data) {
            self = .password(credentials)
        } else {
            return nil
        }
    }

    func json() throws -> String {
        let data = switch self {
        case .session(let session): try JSONEncoder().encode(session)
        case .password(let credentials): try JSONEncoder().encode(credentials)
        }
        return String(decoding: data, as: UTF8.self)
    }
}

extension KeychainStore {
    func vendorLogin(_ vendor: String) throws -> VendorLogin? {
        try readChargerCredentials(vendor: vendor).flatMap(VendorLogin.init(json:))
    }

    func savedVendorUsername(_ vendor: String) async -> String? {
        await Task.detached(priority: .userInitiated) {
            ((try? vendorLogin(vendor)) ?? nil)?.username
        }.value
    }

    func saveVendorLogin(_ login: VendorLogin, vendor: String) throws {
        try saveChargerCredentials(try login.json(), vendor: vendor)
    }

    /// Stores what a sign-in or refresh produced, when it started from the login that is still
    /// saved. No saved login means the reader signed out while the request was in flight, which must
    /// not be undone. A different one is newer than this answer, so it stays.
    func replaceVendorLogin(_ previous: VendorLogin, with next: VendorLogin, vendor: String) throws {
        guard let stored = try vendorLogin(vendor) else { throw DirectChargerError.unauthorized }
        guard stored == previous, next != previous else { return }
        try saveVendorLogin(next, vendor: vendor)
    }
}
