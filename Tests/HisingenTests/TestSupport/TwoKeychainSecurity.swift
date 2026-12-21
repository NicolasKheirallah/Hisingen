import Foundation
import Security
@testable import Hisingen

/// The login and data protection keychains in memory, with failures a test can switch on.
final class TwoKeychainSecurity: KeychainSecurity, @unchecked Sendable {
    private let lock = NSLock()
    private var dataProtection: [String: Data] = [:]
    private var login: [String: Data] = [:]
    private var writeCount = 0
    private var denied: Set<String> = []
    private var refusesWrites = false
    private let hasDataProtection: Bool

    init(hasDataProtection: Bool = true) { self.hasDataProtection = hasDataProtection }

    var writes: Int { lock.withLock { writeCount } }
    func denyDeletion(of accounts: Set<String>) { lock.withLock { denied = accounts } }
    func setRefusesWrites(_ refuses: Bool) { lock.withLock { refusesWrites = refuses } }
    func seedLogin(_ value: String, account: String) { lock.withLock { login[account] = Data(value.utf8) } }
    func loginValue(_ account: String) -> String? {
        lock.withLock { login[account].map { String(decoding: $0, as: UTF8.self) } }
    }
    func dataProtectionValue(_ account: String) -> String? {
        lock.withLock { dataProtection[account].map { String(decoding: $0, as: UTF8.self) } }
    }

    func seedDataProtection(_ value: String, account: String) {
        lock.withLock { dataProtection[account] = Data(value.utf8) }
    }
    var portalAccount: String? { lock.withLock { dataProtection.keys.first { $0.contains("dataportal") } } }

    private func target(_ query: [String: Any]) -> (account: String, isDataProtection: Bool) {
        (query[kSecAttrAccount as String] as? String ?? "",
         query[kSecUseDataProtectionKeychain as String] as? Bool == true)
    }

    func copy(_ query: [String: Any]) -> (OSStatus, Data?) {
        let (account, isDataProtection) = target(query)
        if isDataProtection, !hasDataProtection { return (errSecMissingEntitlement, nil) }
        return lock.withLock {
            guard let data = isDataProtection ? dataProtection[account] : login[account] else {
                return (errSecItemNotFound, nil)
            }
            return (errSecSuccess, data)
        }
    }

    func update(_ query: [String: Any], attributes: [String: Any]) -> OSStatus {
        store(query, data: attributes[kSecValueData as String] as? Data, mustExist: true)
    }

    func add(_ attributes: [String: Any]) -> OSStatus {
        store(attributes, data: attributes[kSecValueData as String] as? Data, mustExist: false)
    }

    private func store(_ query: [String: Any], data: Data?, mustExist: Bool) -> OSStatus {
        let (account, isDataProtection) = target(query)
        if isDataProtection, !hasDataProtection { return errSecMissingEntitlement }
        return lock.withLock {
            if refusesWrites { return errSecAuthFailed }
            let exists = (isDataProtection ? dataProtection[account] : login[account]) != nil
            if mustExist, !exists { return errSecItemNotFound }
            writeCount += 1
            if isDataProtection { dataProtection[account] = data } else { login[account] = data }
            return errSecSuccess
        }
    }

    func delete(_ query: [String: Any]) -> OSStatus {
        let (account, isDataProtection) = target(query)
        if isDataProtection, !hasDataProtection { return errSecMissingEntitlement }
        return lock.withLock {
            if denied.contains(account) { return errSecAuthFailed }
            let removed = isDataProtection ? dataProtection.removeValue(forKey: account) : login.removeValue(forKey: account)
            return removed == nil ? errSecItemNotFound : errSecSuccess
        }
    }
}
