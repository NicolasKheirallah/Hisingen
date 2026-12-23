import Foundation
import OSLog
@testable import HisingenSupport

/// A weekly copy of the history database into a folder the reader chose.
///
/// Off until a folder is picked: the copies hold vehicle identifiers and positions, so where they
/// go is the reader's decision, and a folder on another disk or in a synced drive is what makes
/// them worth having.
enum AutomaticBackup {
    static let interval: TimeInterval = 7 * 86_400
    static let checkInterval: TimeInterval = 6 * 3_600
    /// The newest copies always stay. Beyond them the last one of each month stays for a year, so
    /// a history that was lost or damaged unnoticed is not rotated out by weeks of bad copies.
    static let recentCopies = 4
    static let monthlyCopies = 12

    private static let folderKey = "automatic_backup_folder"
    private static let lastRunKey = "automatic_backup_last_run"
    private static let failureKey = "automatic_backup_last_failure"
    private static let filePrefix = "Hisingen-automatic-"
    private static let fileSuffix = ".sqlite"
    private static let logger = AppLog.logger("automatic-backup")
    private static let running = OSAllocatedUnfairLock(initialState: false)

    enum Failure: String, Error {
        case folderMissing = "folder_missing"
        case writeFailed = "write_failed"
        case passphraseMissing = "passphrase_missing"
    }

    private static let encryptKey = "backup_encrypt"

    static func isEncrypting(in defaults: UserDefaults) -> Bool { defaults.bool(forKey: encryptKey) }

    static func turnEncryptionOn(passphrase: String, keychain: KeychainStore, defaults: UserDefaults) throws {
        try keychain.saveBackupPassphrase(passphrase)
        defaults.set(true, forKey: encryptKey)
    }

    static func turnEncryptionOff(keychain: KeychainStore, defaults: UserDefaults) throws {
        try keychain.deleteBackupPassphrase()
        defaults.set(false, forKey: encryptKey)
    }

    /// The passphrase for a new backup, or nil for a plain one. Encryption that is on never
    /// falls back to writing a readable copy.
    static func passphraseForWriting(keychain: KeychainStore?, defaults: UserDefaults) throws -> String? {
        guard isEncrypting(in: defaults) else { return nil }
        guard let stored = try? keychain?.readBackupPassphrase(), !stored.isEmpty else {
            throw Failure.passphraseMissing
        }
        return stored
    }

    static func folder(in defaults: UserDefaults) -> URL? {
        defaults.string(forKey: folderKey).map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    /// Choosing a folder makes the next check due at once; `nil` turns the copies off and leaves
    /// the ones already written.
    static func setFolder(_ folder: URL?, in defaults: UserDefaults) {
        if let folder { defaults.set(folder.path, forKey: folderKey) } else { defaults.removeObject(forKey: folderKey) }
        defaults.removeObject(forKey: lastRunKey)
        defaults.removeObject(forKey: failureKey)
    }

    static func lastRun(in defaults: UserDefaults) -> Date? { defaults.object(forKey: lastRunKey) as? Date }

    static func lastFailure(in defaults: UserDefaults) -> Failure? {
        defaults.string(forKey: failureKey).flatMap(Failure.init(rawValue:))
    }

    private static let lastCheckKey = "backup_last_verified"

    /// When a backup was last restored in isolation without errors. Separate from when one was written.
    static func lastSuccessfulCheck(in defaults: UserDefaults) -> Date? { defaults.object(forKey: lastCheckKey) as? Date }

    static func check(_ backup: URL, database: VehicleDatabase, defaults: UserDefaults,
                      passphrase: String? = nil, now: Date = Date()) throws -> VehicleDatabase.BackupPreview.Summary {
        let summary = try database.verifySQLiteBackup(from: backup, passphrase: passphrase)
        defaults.set(now, forKey: lastCheckKey)
        return summary
    }

    static func isDue(in defaults: UserDefaults, now: Date = Date()) -> Bool {
        guard folder(in: defaults) != nil else { return false }
        // A stamp from the future means the clock was wrong then, so it cannot hold back a copy.
        guard let last = lastRun(in: defaults), last <= now else { return true }
        return now.timeIntervalSince(last) >= interval
    }

    /// Writes one copy and removes the ones that aged out. Blocking: call it off the main actor.
    static func run(database: VehicleDatabase, defaults: UserDefaults, keychain: KeychainStore? = nil,
                    now: Date = Date(),
                    calendar: Calendar = .current) throws {
        guard let folder = folder(in: defaults) else { return }
        let started = running.withLock { busy in
            defer { busy = true }
            return !busy
        }
        guard started else { return }
        defer { running.withLock { $0 = false } }
        do {
            var isDirectory: ObjCBool = false
            // A missing folder is most often an unplugged disk, so it is never created here.
            guard FileManager.default.fileExists(atPath: folder.path, isDirectory: &isDirectory),
                  isDirectory.boolValue else { throw Failure.folderMissing }
            guard database.storageAvailable else { throw Failure.writeFailed }
            let passphrase = try passphraseForWriting(keychain: keychain, defaults: defaults)
            do {
                try database.exportSQLiteBackup(to: folder.appendingPathComponent(
                    name(for: now, encrypted: passphrase != nil)), passphrase: passphrase)
            } catch {
                logger.error("Automatic backup failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
                throw Failure.writeFailed
            }
        } catch {
            defaults.set((error as? Failure ?? .writeFailed).rawValue, forKey: failureKey)
            throw error
        }
        defaults.set(now, forKey: lastRunKey)
        defaults.removeObject(forKey: failureKey)
        prune(folder, calendar: calendar)
    }

    @MainActor
    static func startPeriodicChecks(database: VehicleDatabase, defaults: UserDefaults,
                                    keychain: KeychainStore) -> Timer {
        let store = Store(defaults: defaults)
        let check: @Sendable () -> Void = {
            guard isDue(in: store.defaults) else { return }
            Task.detached(priority: .utility) { try? run(database: database, defaults: store.defaults, keychain: keychain) }
        }
        check()
        let timer = Timer(timeInterval: checkInterval, repeats: true) { _ in check() }
        timer.tolerance = checkInterval / 12
        RunLoop.main.add(timer, forMode: .common)
        return timer
    }

    /// `UserDefaults` is thread-safe; this carries it into the detached task.
    struct Store: @unchecked Sendable { let defaults: UserDefaults }

    static func name(for date: Date, encrypted: Bool = false) -> String {
        filePrefix + formatter().string(from: date)
            + (encrypted ? "." + PortableBackupArchive.fileExtension : fileSuffix)
    }

    /// Which copies have aged out, given the dates in their names.
    static func expired(_ dates: [Date], calendar: Calendar = .current) -> [Date] {
        let newestFirst = dates.sorted(by: >)
        var kept = Set(newestFirst.prefix(recentCopies))
        var months: Set<DateComponents> = []
        for date in newestFirst where months.count < monthlyCopies {
            if months.insert(calendar.dateComponents([.year, .month], from: date)).inserted { kept.insert(date) }
        }
        return newestFirst.filter { !kept.contains($0) }
    }

    /// Only files named exactly as this writes them are ever listed or removed.
    static func copies(in folder: URL) -> [(url: URL, date: Date, encrypted: Bool)] {
        let formatter = formatter()
        let names = (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []
        return names.compactMap { name in
            guard name.hasPrefix(filePrefix) else { return nil }
            let stem = name.dropFirst(filePrefix.count)
            guard let date = formatter.date(from: String(stem.prefix { $0 != "." })) else { return nil }
            for encrypted in [false, true] where Self.name(for: date, encrypted: encrypted) == name {
                return (folder.appendingPathComponent(name), date, encrypted)
            }
            return nil
        }
    }

    private static func prune(_ folder: URL, calendar: Calendar) {
        let copies = copies(in: folder)
        let aged = Set(expired(Array(Set(copies.map(\.date))), calendar: calendar))
        for copy in copies where aged.contains(copy.date) {
            try? FileManager.default.removeItem(at: copy.url)
        }
    }

    /// Rewrites the plain automatic copies as archives. A plain copy is removed only after its
    /// archive has been opened again and matches it byte for byte. Returns how many were converted.
    @discardableResult
    static func encryptExistingCopies(in folder: URL, passphrase: String) throws -> Int {
        let manager = FileManager.default
        let scratch = manager.temporaryDirectory.appendingPathComponent("hisingen-encrypt-\(UUID())")
        try manager.createDirectory(at: scratch, withIntermediateDirectories: false,
                                    attributes: [.posixPermissions: 0o700])
        defer { try? manager.removeItem(at: scratch) }
        var converted = 0
        for copy in copies(in: folder) where !copy.encrypted {
            let archive = folder.appendingPathComponent(name(for: copy.date, encrypted: true))
            let reopened = scratch.appendingPathComponent("\(converted).sqlite")
            try PortableBackupArchive.seal(copy.url, to: archive, passphrase: passphrase)
            try PortableBackupArchive.open(archive, to: reopened, passphrase: passphrase)
            guard manager.contentsEqual(atPath: copy.url.path, andPath: reopened.path) else {
                throw Failure.writeFailed
            }
            try manager.removeItem(at: copy.url)
            converted += 1
        }
        return converted
    }

    private static func formatter() -> DateFormatter {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(identifier: "UTC")
        formatter.dateFormat = "yyyy-MM-dd-HHmmss"
        return formatter
    }
}
