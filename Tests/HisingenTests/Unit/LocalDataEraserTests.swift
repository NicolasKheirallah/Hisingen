import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The erase sequence is one call with one ordering, so it is asserted through that call rather
/// than through each storage mechanism. The in-memory image tier is not observable through
/// `CarImageCache`'s interface, so the drop is covered by construction, not here; the registered
/// in-memory tiers are covered in `VehicleEraseScopeTests`.
@MainActor
struct LocalDataEraserTests {

    @Test
    func theSessionScopeClearsTheSnapshotAndKeepsDurableHistory() throws {
        let (eraser, database, preferences, _, cleanup) = try makeEraser()
        defer { cleanup() }
        let vin = "ERASER-SESSION"
        database.snapshots.saveSnapshot(vehicle(vin: vin))
        seedHistory(database, vin: vin)

        try eraser.perform(.session(.vehicle(vin)))

        #expect(database.snapshots.loadSnapshot(for: vin) == nil)
        #expect(database.recordCounts().chargingSessions == 1)
        _ = preferences
    }

    @Test
    func theFleetWideSessionScopeDropsEverySnapshotAndKeepsDurableHistory() throws {
        let (eraser, database, _, _, cleanup) = try makeEraser()
        defer { cleanup() }
        let first = "ERASER-FLEET-ONE"
        let second = "ERASER-FLEET-TWO"
        database.snapshots.saveSnapshot(vehicle(vin: first))
        database.snapshots.saveSnapshot(vehicle(vin: second))
        seedHistory(database, vin: first)
        seedHistory(database, vin: second)

        try eraser.perform(.session(.all))

        #expect(database.snapshots.loadSnapshot(for: first) == nil)
        #expect(database.snapshots.loadSnapshot(for: second) == nil)
        #expect(database.recordCounts().chargingSessions == 2)
    }

    @Test
    func theEverythingScopeEmptiesDurableHistoryToo() throws {
        let (eraser, database, _, _, cleanup) = try makeEraser()
        defer { cleanup() }
        let vin = "ERASER-EVERYTHING"
        database.snapshots.saveSnapshot(vehicle(vin: vin))
        seedHistory(database, vin: vin)

        try eraser.perform(.everything(.vehicle(vin)))

        #expect(database.snapshots.loadSnapshot(for: vin) == nil)
        let counts = database.recordCounts()
        #expect(counts.chargingSessions == 0)
        #expect(counts.chargingSamples == 0)
    }

    @Test
    func theWholeFleetEraseClearsEveryAccount() throws {
        let scoped = ScopedPreferences(label: "eraser-accounts")
        let preferences = scoped.store
        preferences.vin = "YSMERASEACCOUNT01"
        let accounts = preferences.accountStore
        _ = try accounts.addAccount(brand: .polestar, label: "Second")
        #expect(accounts.accounts.count == 2)

        let database = try VehicleDatabase(database: .inMemory())
        let eraser = LocalDataEraser(
            database: database, preferences: preferences, imageCache: CarImageCache(),
            memoryCaches: VehicleMemoryCacheRegistry())

        try eraser.perform(.everything(.all))

        #expect(accounts.accounts.isEmpty)
    }

    @Test
    func theSamplesScopeKeepsSessionHeaders() throws {
        let (eraser, database, _, _, cleanup) = try makeEraser()
        defer { cleanup() }
        let vin = "ERASER-SAMPLES"
        seedHistory(database, vin: vin)

        try eraser.perform(.samples(olderThanDays: 0))

        let counts = database.recordCounts()
        #expect(counts.chargingSamples == 0)
        #expect(counts.chargingSessions == 1)
    }

    @Test
    func theLocationsScopeAlsoTurnsThePreferenceOff() throws {
        let (eraser, database, preferences, raw, cleanup) = try makeEraser()
        defer { cleanup() }
        let vin = "ERASER-LOCATIONS"
        #expect(database.history.recordTelemetry(
            vin: vin, odometerKm: 1, tripManualKm: nil, tripAutoKm: nil,
            avgConsumption: nil, ambientTempC: nil, latitude: 57.7, longitude: 11.9))
        preferences.persistLocationHistory = true

        try eraser.perform(.locations(.vehicle(vin)))

        // The preference is what keeps cleared coordinates cleared, so it belongs to the
        // sequence rather than to the button that calls it.
        #expect(preferences.persistLocationHistory == false)
        let remaining = try raw.query(
            sql: "SELECT latitude FROM telemetry_logs WHERE vin = ? LIMIT 1;"
        ) { stmt in
            try stmt.bindText(vin, at: 1)
        } process: { stmt -> Double? in
            guard try stmt.stepOrThrow() else { return nil }
            return stmt.columnDouble(at: 0)
        }
        #expect(remaining == nil)
    }

    @Test
    func erasingTheActiveVehiclesDataRemovesTheWidgetSnapshot() throws {
        let suite = TestDefaults.suite("LocalDataEraserWidget.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.vin = "WIDGET-VIN"
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        let recorder = WidgetClearRecorder()
        let eraser = LocalDataEraser(
            database: database, preferences: preferences, imageCache: CarImageCache(),
            memoryCaches: VehicleMemoryCacheRegistry(),
            clearWidgetSnapshot: { recorder.record() })

        try eraser.perform(.everything(.vehicle("WIDGET-VIN")))

        #expect(recorder.calls == 1)
    }

    @Test
    func erasingAnotherVehiclesDataKeepsTheWidgetSnapshot() throws {
        let suite = TestDefaults.suite("LocalDataEraserWidgetOther.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.vin = "WIDGET-VIN"
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        let recorder = WidgetClearRecorder()
        let eraser = LocalDataEraser(
            database: database, preferences: preferences, imageCache: CarImageCache(),
            memoryCaches: VehicleMemoryCacheRegistry(),
            clearWidgetSnapshot: { recorder.record() })

        try eraser.perform(.everything(.vehicle("OTHER-VIN")))

        #expect(recorder.calls == 0)
    }

    private func makeEraser() throws -> (LocalDataEraser, VehicleDatabase, PreferencesStore, SQLiteDatabase, () -> Void) {
        let suite = TestDefaults.suite("LocalDataEraserTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        let preferences = PreferencesStore(defaults: defaults)
        let raw = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: raw)
        let eraser = LocalDataEraser(
            database: database, preferences: preferences, imageCache: CarImageCache(),
            memoryCaches: VehicleMemoryCacheRegistry())
        return (eraser, database, preferences, raw, { defaults.removePersistentDomain(forName: suite) })
    }

    private func seedHistory(_ database: VehicleDatabase, vin: String) {
        let sessionId = database.charging.startChargingSession(vin: vin, startSoc: 20)
        database.charging.recordChargingSample(
            sessionId: sessionId, vin: vin, soc: 20, powerKw: 10, voltage: 230, current: 16)
    }
}

/// Counts widget-snapshot removals from the erase closure.
private final class WidgetClearRecorder: @unchecked Sendable {
    private let lock = NSLock()
    private var count = 0

    var calls: Int {
        lock.lock()
        defer { lock.unlock() }
        return count
    }

    func record() {
        lock.lock()
        count += 1
        lock.unlock()
    }
}
