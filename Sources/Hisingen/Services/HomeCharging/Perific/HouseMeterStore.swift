import Foundation
@testable import HisingenDomain

/// Where the house meter keeps what the reader configured. The Perific token lives in the Keychain
/// alone, in one item with the other vendor logins; the chosen meter is not secret and stays out of
/// the settings archive because its key is not on the transferable list.
@MainActor
struct HouseMeterStore {
    static let meterKey = "house_meter_v1"
    static let vendor = "perific"

    private let defaults: UserDefaults
    private let keychain: KeychainStore

    init(defaults: UserDefaults, keychain: KeychainStore) {
        self.defaults = defaults
        self.keychain = keychain
    }

    var meter: HouseMeter? {
        get {
            guard let data = defaults.data(forKey: Self.meterKey) else { return nil }
            return try? JSONDecoder().decode(HouseMeter.self, from: data)
        }
        nonmutating set {
            guard let newValue, let data = try? JSONEncoder().encode(newValue) else {
                defaults.removeObject(forKey: Self.meterKey)
                return
            }
            defaults.set(data, forKey: Self.meterKey)
        }
    }

    var hasCredentials: Bool { keychain.hasStoredChargerCredentials(vendor: Self.vendor) }

    func login() throws -> VendorLogin? { try keychain.vendorLogin(Self.vendor) }

    func savedUsername() async -> String? { await keychain.savedVendorUsername(Self.vendor) }

    func saveLogin(_ login: VendorLogin) throws {
        try keychain.saveVendorLogin(login, vendor: Self.vendor)
    }

    func replaceLogin(_ previous: VendorLogin, with next: VendorLogin) throws {
        try keychain.replaceVendorLogin(previous, with: next, vendor: Self.vendor)
    }

    /// The login and the meter. Signing in again is all it takes to come back. The login goes first:
    /// if it cannot be deleted, the meter stays connected and can be tried again.
    func eraseAll() throws {
        try keychain.deleteChargerCredentials(vendor: Self.vendor)
        meter = nil
    }
}
