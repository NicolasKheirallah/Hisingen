import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Encrypted backups")
struct EncryptedBackupTests {
    private let passphrase = "correct horse battery"

    private func workspace() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("sealed-\(UUID())")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    private func source() -> VehicleDatabase {
        let database = VehicleDatabase.inMemory()
        _ = database.history.addFuelEntry(vin: "YSMSECRET00000001", date: Date(timeIntervalSince1970: 1_700_000_000),
                                          liters: 10, pricePerLiter: 2, odometerKm: 1)
        return database
    }

    @Test("An archive hides its content, restores with the passphrase and refuses without it")
    func roundTrip() throws {
        let folder = try workspace()
        defer { try? FileManager.default.removeItem(at: folder) }
        let archive = folder.appendingPathComponent("a.hisbackup")
        try source().exportSQLiteBackup(to: archive, passphrase: passphrase)
        let bytes = try Data(contentsOf: archive)
        #expect(bytes.range(of: Data("YSMSECRET00000001".utf8)) == nil)
        #expect(bytes.range(of: Data("SQLite format".utf8)) == nil)

        let target = VehicleDatabase.inMemory()
        #expect(throws: VehicleDatabase.DatabaseBackupError.passphraseRequired) {
            try target.restoreSQLiteBackup(from: archive)
        }
        #expect(throws: VehicleDatabase.DatabaseBackupError.cannotDecrypt) {
            try target.restoreSQLiteBackup(from: archive, passphrase: "wrong horse battery")
        }
        var damaged = bytes
        damaged[damaged.count - 1] ^= 1
        let damagedFile = folder.appendingPathComponent("damaged.hisbackup")
        try damaged.write(to: damagedFile)
        #expect(throws: VehicleDatabase.DatabaseBackupError.cannotDecrypt) {
            try target.restoreSQLiteBackup(from: damagedFile, passphrase: passphrase)
        }
        #expect(target.history.recentFuelEntries(for: "YSMSECRET00000001").isEmpty)

        try target.restoreSQLiteBackup(from: archive, passphrase: passphrase)
        #expect(target.history.recentFuelEntries(for: "YSMSECRET00000001").count == 1)
    }

    @Test("Plain copies still restore, and converting them removes the readable file only after a check")
    func migration() throws {
        let folder = try workspace()
        defer { try? FileManager.default.removeItem(at: folder) }
        let day = Date(timeIntervalSince1970: 1_700_000_000)
        let plain = folder.appendingPathComponent(AutomaticBackup.name(for: day))
        try source().exportSQLiteBackup(to: plain)
        let other = folder.appendingPathComponent("mine.sqlite")
        try source().exportSQLiteBackup(to: other)
        try VehicleDatabase.inMemory().restoreSQLiteBackup(from: plain, passphrase: passphrase)

        #expect(try AutomaticBackup.encryptExistingCopies(in: folder, passphrase: passphrase) == 1)

        #expect(!FileManager.default.fileExists(atPath: plain.path))
        #expect(FileManager.default.fileExists(atPath: other.path))
        let archive = folder.appendingPathComponent(AutomaticBackup.name(for: day, encrypted: true))
        let restored = VehicleDatabase.inMemory()
        try restored.restoreSQLiteBackup(from: archive, passphrase: passphrase)
        #expect(restored.history.recentFuelEntries(for: "YSMSECRET00000001").count == 1)
    }

    @Test("A scheduled copy is encrypted, and without a passphrase nothing readable is written")
    func scheduled() throws {
        let folder = try workspace()
        defer { try? FileManager.default.removeItem(at: folder) }
        let defaults = try #require(UserDefaults(suiteName: TestDefaults.suite("sealed.\(UUID())")))
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        AutomaticBackup.setFolder(folder, in: defaults)
        try AutomaticBackup.turnEncryptionOn(passphrase: passphrase, keychain: keychain, defaults: defaults)
        try AutomaticBackup.run(database: source(), defaults: defaults, keychain: keychain)
        #expect(AutomaticBackup.copies(in: folder).map(\.encrypted) == [true])

        try keychain.deleteBackupPassphrase()
        #expect(throws: AutomaticBackup.Failure.passphraseMissing) {
            try AutomaticBackup.run(database: source(), defaults: defaults, keychain: keychain,
                                    now: Date().addingTimeInterval(60))
        }
        #expect(AutomaticBackup.copies(in: folder).count == 1)
    }
}
