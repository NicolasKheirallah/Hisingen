import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The unattended prune: trip tags age out, and the full-file `VACUUM` only runs when the file is
/// mostly free space.
@Suite("History retention policy")
struct HistoryRetentionPolicyTests {
    private func tripTagCount(_ database: VehicleDatabase) -> Int {
        (try? database.db.query(sql: "SELECT COUNT(*) FROM trip_tags;") { _ in } process: { stmt -> Int in
            try stmt.stepOrThrow() ? Int(stmt.columnInt64(at: 0) ?? 0) : 0
        }) ?? -1
    }

    @Test("A trip tag untouched for the whole horizon is pruned, a recent one is kept")
    func prunesStaleTripTags() throws {
        let database = VehicleDatabase.inMemory()
        let now = Date().timeIntervalSince1970
        try database.db.execute(sql: """
            INSERT INTO trip_tags (trip_id, vin, purpose, updated_at) VALUES ('old', 'V', 'business', \(now - 400 * 86_400));
            INSERT INTO trip_tags (trip_id, vin, purpose, updated_at) VALUES ('new', 'V', 'private', \(now - 10 * 86_400));
            """)

        try database.pruneAgedHistoryOrThrow(vacuum: .whenFragmented)

        #expect(tripTagCount(database) == 1)
    }

    @Test("A fresh file is not fragmented, so the unattended pass skips the rewrite")
    func freshFileIsNotFragmented() {
        let database = VehicleDatabase.inMemory()
        #expect(!database.isFragmentedEnoughToVacuum())
    }

    @Test("A file that is mostly free pages is worth rewriting")
    func mostlyFreeFileIsFragmented() throws {
        let database = VehicleDatabase.inMemory()
        try database.db.execute(sql: "CREATE TABLE scratch (payload BLOB);")
        for _ in 0..<600 {
            try database.db.execute(sql: "INSERT INTO scratch VALUES (randomblob(4096));")
        }
        try database.db.execute(sql: "DELETE FROM scratch;")

        #expect(database.isFragmentedEnoughToVacuum())
        try database.pruneAgedHistoryOrThrow(vacuum: .whenFragmented)
        #expect(!database.isFragmentedEnoughToVacuum())
    }
}
