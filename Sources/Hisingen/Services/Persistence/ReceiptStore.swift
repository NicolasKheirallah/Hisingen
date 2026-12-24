import Foundation
@testable import HisingenSupport

/// Receipts the reader attached to charging sessions: one file each, copied into Application Support
/// under the vehicle's digest, so no path names a VIN.
struct ReceiptStore: Sendable {
    let root: URL

    enum Failure: Error { case unsupportedType, tooLarge }

    static let allowedExtensions: Set<String> = ["pdf", "png", "jpg", "jpeg", "heic"]
    static let maximumBytes = 20_000_000

    static var standard: ReceiptStore? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first.map {
            ReceiptStore(root: $0.appendingPathComponent("Hisingen/Receipts", isDirectory: true))
        }
    }

    private func folder(vin: String) -> URL {
        root.appendingPathComponent(VehicleOpaqueIdentifier.value(for: vin, byteCount: 16), isDirectory: true)
    }

    /// Session ids are UUIDs or charger ids; anything a path could read as a folder is replaced.
    private func name(for sessionID: String) -> String {
        String(sessionID.map { $0.isLetter || $0.isNumber || $0 == "-" ? $0 : "_" })
    }

    func receipt(sessionID: String, vin: String) -> URL? {
        let wanted = name(for: sessionID)
        return (try? FileManager.default.contentsOfDirectory(at: folder(vin: vin), includingPropertiesForKeys: nil))?
            .first { $0.deletingPathExtension().lastPathComponent == wanted }
    }

    /// Copies the file in, replacing the session's earlier receipt only once the copy is written.
    func attach(_ source: URL, sessionID: String, vin: String) throws {
        let type = source.pathExtension.lowercased()
        guard Self.allowedExtensions.contains(type) else { throw Failure.unsupportedType }
        let size = try source.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
        guard size <= Self.maximumBytes else { throw Failure.tooLarge }
        let data = try Data(contentsOf: source)
        let folder = folder(vin: vin)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let previous = receipt(sessionID: sessionID, vin: vin)
        let target = folder.appendingPathComponent(name(for: sessionID)).appendingPathExtension(type)
        try data.write(to: target, options: .atomic)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: target.path)
        if let previous, previous.lastPathComponent != target.lastPathComponent { try? FileManager.default.removeItem(at: previous) }
    }

    func remove(sessionID: String, vin: String) throws {
        guard let file = receipt(sessionID: sessionID, vin: vin) else { return }
        try FileManager.default.removeItem(at: file)
    }

    func erase(vin: String) { try? FileManager.default.removeItem(at: folder(vin: vin)) }
    func eraseAll() { try? FileManager.default.removeItem(at: root) }
}
