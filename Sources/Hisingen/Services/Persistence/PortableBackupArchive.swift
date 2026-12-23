import CommonCrypto
import CryptoKit
import Foundation

/// A database backup sealed with a passphrase, so it can be opened on any Mac.
///
/// Layout: magic, PBKDF2 round count, salt, then AES-GCM nonce, ciphertext and tag. The first
/// three are authenticated along with the data.
enum PortableBackupArchive {
    static let fileExtension = "hisbackup"
    static let minimumPassphraseLength = 8
    static let rounds: UInt32 = 600_000
    private static let magic = Data("HSNGBK01".utf8)
    private static let saltLength = 16
    private static var headerLength: Int { magic.count + 4 + saltLength }

    enum ArchiveError: Error, Equatable {
        /// The passphrase is wrong or the file was changed. The two cannot be told apart.
        case cannotOpen
        case notAnArchive
    }

    static func isArchive(_ url: URL) -> Bool {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return false }
        defer { try? handle.close() }
        return (try? handle.read(upToCount: magic.count)) == magic
    }

    static func seal(_ source: URL, to destination: URL, passphrase: String) throws {
        var salt = Data(count: saltLength)
        let status = salt.withUnsafeMutableBytes { SecRandomCopyBytes(kSecRandomDefault, saltLength, $0.baseAddress!) }
        guard status == errSecSuccess else { throw CocoaError(.fileWriteUnknown) }
        var header = magic
        withUnsafeBytes(of: rounds.bigEndian) { header.append(contentsOf: $0) }
        header.append(salt)
        let sealed = try AES.GCM.seal(Data(contentsOf: source),
                                      using: try key(passphrase, salt: salt, rounds: rounds),
                                      authenticating: header)
        guard let combined = sealed.combined else { throw CocoaError(.fileWriteUnknown) }
        try (header + combined).write(to: destination, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: destination.path)
    }

    static func open(_ source: URL, to destination: URL, passphrase: String) throws {
        let data = try Data(contentsOf: source)
        guard data.count > headerLength, data.prefix(magic.count) == magic else { throw ArchiveError.notAnArchive }
        let header = data.prefix(headerLength)
        let count = data.dropFirst(magic.count).prefix(4).reduce(UInt32(0)) { $0 << 8 | UInt32($1) }
        // A changed round count must not be able to stall the app.
        guard (1...5_000_000).contains(count) else { throw ArchiveError.cannotOpen }
        do {
            let box = try AES.GCM.SealedBox(combined: data.dropFirst(headerLength))
            let plain = try AES.GCM.open(box, using: try key(passphrase, salt: header.suffix(saltLength), rounds: count),
                                         authenticating: header)
            try plain.write(to: destination, options: .atomic)
        } catch is CryptoKitError {
            throw ArchiveError.cannotOpen
        }
    }

    private static func key(_ passphrase: String, salt: Data, rounds: UInt32) throws -> SymmetricKey {
        // The same passphrase typed on another keyboard can arrive decomposed.
        let password = Array(passphrase.precomposedStringWithCanonicalMapping.utf8).map { Int8(bitPattern: $0) }
        let saltBytes = [UInt8](salt)
        var derived = [UInt8](repeating: 0, count: 32)
        let status = CCKeyDerivationPBKDF(CCPBKDFAlgorithm(kCCPBKDF2), password, password.count,
                                          saltBytes, saltBytes.count, CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256),
                                          rounds, &derived, derived.count)
        guard status == kCCSuccess else { throw ArchiveError.cannotOpen }
        return SymmetricKey(data: derived)
    }
}
