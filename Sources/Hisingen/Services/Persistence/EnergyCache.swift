import Foundation

/// One replaceable snapshot per provider. The system may evict these files at any time.
/// The house meter's hours show when somebody is home, so only this user can read the files.
struct EnergyCache: Sendable {
    let url: URL

    init(_ name: String, directory: URL = URL.cachesDirectory.appending(path: "Hisingen")) {
        url = directory.appending(path: name + ".sqlite")
    }

    func read<T: Decodable>(_ type: T.Type) -> T? {
        guard FileManager.default.fileExists(atPath: url.path),
              let db = try? SQLiteDatabase(path: url.path) else { return nil }
        return try? db.query(sql: "SELECT payload FROM snapshot WHERE id = 1") { statement -> T? in
            guard try statement.stepOrThrow(), let data = statement.columnBlob(at: 0) else { return nil }
            return try JSONDecoder().decode(type, from: data)
        }
    }

    func write(_ value: some Encodable) {
        do {
            let directory = url.deletingLastPathComponent()
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: directory.path)
            let db = try SQLiteDatabase(path: url.path)
            try db.execute(sql: "CREATE TABLE IF NOT EXISTS snapshot(id INTEGER PRIMARY KEY, payload BLOB NOT NULL)")
            for suffix in ["", "-wal", "-shm"] where FileManager.default.fileExists(atPath: url.path + suffix) {
                try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path + suffix)
            }
            let data = try JSONEncoder().encode(value)
            try db.query(sql: "INSERT OR REPLACE INTO snapshot VALUES (1, ?)") { statement in
                try statement.bindBlob(data, at: 1)
                try statement.executeUpdate()
            }
        } catch { return }
    }

    func clear() {
        for suffix in ["", "-wal", "-shm"] {
            try? FileManager.default.removeItem(atPath: url.path + suffix)
        }
    }
}
