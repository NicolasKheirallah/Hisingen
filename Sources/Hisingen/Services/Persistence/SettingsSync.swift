import CryptoKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Shares settings between the reader's Macs through a folder both can see, such as iCloud Drive.
///
/// Each Mac writes one file of its own and reads the others, so two Macs never fight over a file.
/// Nothing is applied by itself: a file from another Mac is offered in Settings with a list of what
/// it would change, page by page.
@MainActor
enum SettingsSync {
    struct Offer: Identifiable, Equatable, Sendable {
        let id: String
        let name: String
        let saved: Date
        let settings: Data
    }

    enum Failure: Error { case folderMissing, writeFailed }

    private static let folderKey = "settings_sync_folder"
    private static let deviceKey = "settings_sync_device_id"
    private static let seenKey = "settings_sync_seen_v1"
    private static let writtenKey = "settings_sync_last_written"
    private static let digestKey = "settings_sync_last_digest"
    private static let problemKey = "settings_sync_problem"
    nonisolated private static let prefix = "Hisingen-settings-", suffix = ".plist"

    static func folder(in defaults: UserDefaults) -> URL? {
        defaults.string(forKey: folderKey).map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    static func setFolder(_ folder: URL?, in defaults: UserDefaults) {
        guard let folder else {
            for key in [folderKey, seenKey, writtenKey, digestKey, problemKey] { defaults.removeObject(forKey: key) }
            return
        }
        defaults.set(folder.path, forKey: folderKey)
    }

    static func lastWritten(in defaults: UserDefaults) -> Date? { defaults.object(forKey: writtenKey) as? Date }

    static var suggestedFolder: URL? {
        let drive = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Mobile Documents/com~apple~CloudDocs", isDirectory: true)
        return FileManager.default.fileExists(atPath: drive.path) ? drive : nil
    }

    private static func deviceID(in defaults: UserDefaults) -> String {
        if let id = defaults.string(forKey: deviceKey) { return id }
        let id = UUID().uuidString
        defaults.set(id, forKey: deviceKey)
        return id
    }

    /// Writes this Mac's file when its settings differ from the last one written. Does nothing while
    /// no folder is chosen. The disk work runs off the main actor: a folder in iCloud Drive can wait
    /// on the network.
    static func write(_ preferences: PreferencesStore, name: String = Host.current().localizedName ?? "Mac",
                      now: Date = Date()) async throws {
        let defaults = preferences.d
        guard let folder = folder(in: defaults) else { return }
        let id = deviceID(in: defaults)
        do {
            guard let settings = try? preferences.exportSettingsPropertyList() else { throw Failure.writeFailed }
            let digest = SHA256.hash(data: settings).map { String(format: "%02x", $0) }.joined()
            let url = folder.appendingPathComponent(prefix + id + suffix)
            let isUnchanged = defaults.string(forKey: digestKey) == digest
            let wrote = try await Task.detached(priority: .utility) {
                try store(settings, id: id, name: name, saved: now, at: url, unlessPresent: isUnchanged)
            }.value
            defaults.set(digest, forKey: digestKey)
            if wrote { defaults.set(now, forKey: writtenKey) }
            defaults.removeObject(forKey: problemKey)
        } catch {
            defaults.set(true, forKey: problemKey)
            throw error
        }
    }

    /// For choices made outside Settings, when the panel closes or another app comes forward. A failure
    /// is kept in the preferences and shown on the Overview.
    static func writeSoon(_ preferences: PreferencesStore) {
        guard folder(in: preferences.d) != nil else { return }
        Task { try? await write(preferences) }
    }

    /// True after the last write failed, until one works.
    static func hasProblem(in defaults: UserDefaults) -> Bool {
        folder(in: defaults) != nil && defaults.bool(forKey: problemKey)
    }

    nonisolated private static func store(_ settings: Data, id: String, name: String, saved: Date, at url: URL,
                                          unlessPresent: Bool) throws -> Bool {
        let folder = url.deletingLastPathComponent()
        var isDirectory: ObjCBool = false
        // A missing folder is most often a signed-out iCloud Drive, so it is never created here.
        guard FileManager.default.fileExists(atPath: folder.path, isDirectory: &isDirectory),
              isDirectory.boolValue else { throw Failure.folderMissing }
        if unlessPresent, FileManager.default.fileExists(atPath: url.path) { return false }
        let file: [String: Any] = ["device": id, "name": name, "saved": saved, "settings": settings]
        guard let data = try? PropertyListSerialization.data(fromPropertyList: file, format: .binary, options: 0) else {
            throw Failure.writeFailed
        }
        var problem: NSError?, wrote = false
        NSFileCoordinator().coordinate(writingItemAt: url, options: .forReplacing, error: &problem) { target in
            wrote = (try? data.write(to: target, options: .atomic)) != nil
        }
        guard wrote else { throw Failure.writeFailed }
        return true
    }

    /// The newest settings from another Mac that the reader has neither used nor dismissed, when
    /// they would change something here.
    static func offer(for preferences: PreferencesStore) async -> Offer? {
        let defaults = preferences.d
        guard let folder = folder(in: defaults) else { return nil }
        let own = deviceID(in: defaults)
        let found = await Task.detached(priority: .utility) { files(in: folder, except: own) }.value
        let seen = defaults.dictionary(forKey: seenKey) as? [String: Date] ?? [:]
        return found.filter { offer in
            guard seen[offer.id].map({ offer.saved > $0 }) ?? true,
                  let changes = try? preferences.previewSettingsImport(offer.settings, source: .otherMac) else { return false }
            return !changes.isEmpty
        }.max { $0.saved < $1.saved }
    }

    nonisolated private static func files(in folder: URL, except own: String) -> [Offer] {
        let urls = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.fileSizeKey])) ?? []
        return urls.filter { $0.lastPathComponent.hasPrefix(prefix) && $0.lastPathComponent.hasSuffix(suffix) }
            .compactMap { url in
                guard let size = try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize, size <= 2_000_000 else { return nil }
                var data: Data?, problem: NSError?
                NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: &problem) {
                    data = try? Data(contentsOf: $0)
                }
                guard let data,
                      let file = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any],
                      let id = file["device"] as? String, id != own,
                      let saved = file["saved"] as? Date, let settings = file["settings"] as? Data else { return nil }
                return Offer(id: id, name: file["name"] as? String ?? L10n.text("Another Mac"), saved: saved, settings: settings)
            }
    }

    static func markSeen(_ offer: Offer, in defaults: UserDefaults) {
        var seen = defaults.dictionary(forKey: seenKey) as? [String: Date] ?? [:]
        seen[offer.id] = offer.saved
        defaults.set(seen, forKey: seenKey)
    }
}
