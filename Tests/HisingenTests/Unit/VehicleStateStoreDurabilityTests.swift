import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The read-after-write contract of `VehicleStateStore.save(_:)`.
///
/// A read straight after a save has to see what was saved, with no polling helper and no race
/// window. The snapshot write itself runs on the history writer, off the main actor, so the store
/// answers from a pending overlay until the row lands; `drainHistory()` is the point after which
/// the database holds it. The tests below pin both halves, including that `save` never waits on
/// a database lock a background pass is holding.
@MainActor
struct VehicleStateStoreDurabilityTests {
    private struct Fixture {
        let store: VehicleStateStore
        let database: VehicleDatabase
        let suiteName: String
        let defaults: UserDefaults
    }

    private func makeStore() throws -> Fixture {
        let suiteName = TestDefaults.suite("HisingenTests.VehicleStateStoreDurability.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suiteName))
        let database = VehicleDatabase.inMemory()
        return Fixture(
            store: VehicleStateStore(defaults: defaults, database: database),
            database: database,
            suiteName: suiteName,
            defaults: defaults
        )
    }

    private func cleanUp(_ fixture: Fixture) {
        fixture.defaults.removePersistentDomain(forName: fixture.suiteName)
    }

    @Test
    func saveIsReadableThroughSnapshotImmediately() async throws {
        let fixture = try makeStore()
        defer { cleanUp(fixture) }
        let state = vehicle(vin: "YSM-DURABLE", battery: 64, brand: .polestar)

        fixture.store.save(state)

        // No await: the pending overlay answers until the queued row lands.
        let read = try #require(fixture.store.snapshot(for: "YSM-DURABLE"))
        #expect(read.identity.vin == state.identity.vin)
        #expect(read.energy.batteryPercentage == 64)
    }

    /// `DispatchSemaphore.wait` is unavailable in an async test body; a synchronous helper is not.
    private nonisolated static func waitSynchronously(for semaphore: DispatchSemaphore) -> Bool {
        semaphore.wait(timeout: .now() + 5) == .success
    }

    @Test
    func saveDoesNotWaitForTheHistoryBarrier() async throws {
        let fixture = try makeStore()
        defer { cleanUp(fixture) }
        let database = fixture.database
        let held = DispatchSemaphore(value: 0)
        let release = DispatchSemaphore(value: 0)
        // A background pass holding the barrier, as a history write or retention `VACUUM` does.
        // The watchdog frees it after five seconds, so a regression fails instead of hanging.
        DispatchQueue.global(qos: .utility).async {
            database.eraseWithHistoryBarrier {
                held.signal()
                _ = release.wait(timeout: .now() + 5)
            }
        }
        defer { release.signal() }
        #expect(Self.waitSynchronously(for: held))

        let started = ContinuousClock.now
        fixture.store.save(vehicle(vin: "YSM-BARRIER", battery: 72, brand: .polestar))
        let elapsed = ContinuousClock.now - started

        #expect(elapsed < .seconds(2), "save blocked on the history barrier for \(elapsed)")
        // The overlay answers while the write is parked behind the barrier.
        #expect(fixture.store.snapshot(for: "YSM-BARRIER")?.energy.batteryPercentage == 72)

        release.signal()
        await fixture.store.drainHistory()
        #expect(database.snapshots.loadSnapshot(for: "YSM-BARRIER")?.energy.batteryPercentage == 72)
    }

    @Test
    func anEraseLeavesNoSnapshotWhetherOrNotItsWriteHadRun() async throws {
        let fixture = try makeStore()
        defer { cleanUp(fixture) }

        fixture.store.save(vehicle(vin: "YSM-ERASED", battery: 55, brand: .polestar))
        // The queued write may or may not have run yet. Either way the erase must win: the
        // overlay is dropped, and a write that had not run is refused by its stale history token.
        fixture.store.detach(vin: "YSM-ERASED")
        #expect(fixture.store.snapshot(for: "YSM-ERASED") == nil)

        await fixture.store.drainHistory()
        #expect(fixture.store.snapshot(for: "YSM-ERASED") == nil)
        #expect(fixture.database.snapshots.loadSnapshot(for: "YSM-ERASED") == nil)
    }

    @Test
    func aSecondSaveReplacesTheFirstInPlace() async throws {
        let fixture = try makeStore()
        defer { cleanUp(fixture) }

        fixture.store.save(vehicle(vin: "YSM-DURABLE", battery: 40, brand: .polestar))
        fixture.store.save(vehicle(vin: "YSM-DURABLE", battery: 91, brand: .polestar))

        let read = try #require(fixture.store.snapshot(for: "YSM-DURABLE"))
        #expect(read.energy.batteryPercentage == 91)
    }

    @Test
    func savingOneVehicleLeavesAnotherReadable() async throws {
        let fixture = try makeStore()
        defer { cleanUp(fixture) }

        fixture.store.save(vehicle(vin: "YSM-ALPHA", battery: 30, brand: .polestar))
        fixture.store.save(vehicle(vin: "YSM-BETA", battery: 70, brand: .polestar))

        #expect(fixture.store.snapshot(for: "YSM-ALPHA")?.energy.batteryPercentage == 30)
        #expect(fixture.store.snapshot(for: "YSM-BETA")?.energy.batteryPercentage == 70)
    }

    /// The derived history tiers are deliberately *not* durable on return — they coalesce on a
    /// utility queue, which is what `drainHistory()` exists for.
    @Test
    func derivedHistoryWaitsForTheDrain() async throws {
        let fixture = try makeStore()
        defer { cleanUp(fixture) }
        var state = vehicle(vin: "YSM-HISTORY", battery: 55, brand: .polestar)
        state.maintenance.odometerKm = 12_345

        fixture.store.save(state)
        await fixture.store.drainHistory()

        let telemetry = fixture.database.history.recentTelemetry(for: "YSM-HISTORY")
        #expect(telemetry.contains { $0.odometerKm == 12_345 })
    }
}
