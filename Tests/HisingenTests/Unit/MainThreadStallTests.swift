import AppKit
import Foundation
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain

@MainActor
@Suite(.serialized)
struct MainThreadStallTests {
    private let vin = "YSMYKEAE7RB000001"

    private func onDiskDatabase() throws -> (VehicleDatabase, URL) {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("hisingen-stall-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let sql = try SQLiteDatabase(path: directory.appendingPathComponent("history.sqlite3").path)
        return (VehicleDatabase(database: sql), directory)
    }

    private func baseline() -> ChargingBaseline {
        ChargingBaseline(
            vin: vin, state: .charging, connection: .connected, batteryPercentage: 60,
            targetPercentage: 80, vehicleReportedAt: nil, sampledAt: Date(),
            chargingSessionActive: true, interruptionSamples: 0, lowBatteryNotified: false)
    }

    private func receipts() -> [StoredCommandReceipt] {
        [StoredCommandReceipt(
            receipt: CommandReceipt(commandIdentifier: "lock", issuedAt: Date()), confirmationDeadline: nil)]
    }

    private func signalled(_ semaphore: DispatchSemaphore) -> Bool {
        semaphore.wait(timeout: .now() + 5) == .success
    }

    @Test func savingDoesNotWaitForAWriterThatHoldsTheDatabase() async throws {
        let (database, directory) = try onDiskDatabase()
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = VehicleStateStore(database: database)
        let locked = DispatchSemaphore(value: 0)
        let release = DispatchSemaphore(value: 0)
        let holder = Task.detached {
            try database.db.withTransaction {
                locked.signal()
                // Bounded, so a regression fails instead of hanging the suite.
                _ = release.wait(timeout: .now() + 5)
            }
        }
        #expect(signalled(locked))

        let started = ContinuousClock.now
        store.save(baseline())
        store.saveCommandReceipts(receipts(), for: vin)
        #expect(store.baseline(for: vin)?.batteryPercentage == 60)
        #expect(store.commandReceipts(for: vin).count == 1)
        #expect(ContinuousClock.now - started < .seconds(2))
        release.signal()
        try await holder.value

        await Task.detached { database.waitForQueuedRowWrites() }.value
        #expect(database.baselines.loadBaseline(for: vin)?.batteryPercentage == 60)
        #expect(database.commandReceipts.loadCommandReceipts(for: vin)?.records.count == 1)
        store.clearCommandReceipts(for: vin)
        #expect(store.commandReceipts(for: vin).isEmpty)
    }

    @Test func aQueuedWriteDoesNotSurviveAnErase() async throws {
        let (database, directory) = try onDiskDatabase()
        defer { try? FileManager.default.removeItem(at: directory) }
        database.vehicleRowWriter.suspend()
        database.saveBaselineInBackground(baseline())
        let lease = database.beginHistoryErase(scope: .session(.vehicle(vin)))
        #expect(database.currentBaseline(for: vin) == nil)
        database.endHistoryErase(lease)
        database.vehicleRowWriter.resume()
        await Task.detached { database.waitForQueuedRowWrites() }.value
        #expect(database.currentBaseline(for: vin) == nil)
    }

    @Test func aLocationEraseKeepsAQueuedReceipt() async throws {
        let (database, directory) = try onDiskDatabase()
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = VehicleStateStore(database: database)
        let lease = database.beginHistoryErase(scope: .locations(.all))
        store.saveCommandReceipts(receipts(), for: vin)
        database.endHistoryErase(lease)
        await Task.detached { database.waitForQueuedRowWrites() }.value
        #expect(database.commandReceipts.loadCommandReceipts(for: vin)?.records.count == 1)
    }

    @Test func readingsReloadTheLogAtMostEveryInterval() {
        let interval = HistoryDashboardView.readingReloadInterval
        let load = Date(timeIntervalSince1970: 1_000)
        #expect(HistoryDashboardView.readingReloadDelay(lastLoad: load, now: load) == interval)
        #expect(HistoryDashboardView.readingReloadDelay(lastLoad: load, now: load.addingTimeInterval(10)) == interval - 10)
        #expect(HistoryDashboardView.readingReloadDelay(lastLoad: load, now: load.addingTimeInterval(300)) == 0)
        #expect(HistoryDashboardView.readingReloadDelay(lastLoad: load, now: load.addingTimeInterval(-300)) == interval)
    }

    @Test func tyreReadingsByDateAreServedByAnIndex() throws {
        let database = VehicleDatabase.inMemory()
        let plan = try database.db.query(sql: """
            EXPLAIN QUERY PLAN SELECT * FROM tyre_pressure_history
            WHERE vin = 'V' AND timestamp >= 1 ORDER BY timestamp DESC LIMIT 10;
            """) { stmt -> [String] in
            var lines: [String] = []
            while try stmt.stepOrThrow() { lines.append(stmt.columnText(at: 3) ?? "") }
            return lines
        }
        #expect(plan.contains { $0.contains("idx_tyre_pressure_vin_time") })
        #expect(!plan.contains { $0.contains("TEMP B-TREE") })
    }

    private final class Probe {}
    private struct ProbeView: View {
        let probe: Probe
        var body: some View { Text(verbatim: "probe") }
    }

    @Test func closingTheDetachedWindowReleasesItsContent() async throws {
        _ = NSApplication.shared
        weak var released: Probe?
        var closes = 0
        let controller = DetachedDashboardWindowController { closes += 1 }
        autoreleasepool {
            let probe = Probe()
            released = probe
            controller.show(rootView: AnyView(ProbeView(probe: probe)), appearance: nil)
        }
        #expect(controller.isVisible)
        #expect(released != nil)
        autoreleasepool { controller.close() }
        #expect(closes == 1)
        #expect(!controller.isVisible)
        for _ in 0..<100 where released != nil { try await Task.sleep(for: .milliseconds(20)) }
        #expect(released == nil, "a closed window must not keep its view tree")
    }

    @Test func theDetachedWindowReopensWhereItWasClosed() throws {
        _ = NSApplication.shared
        let name = "HisingenDetachedDashboardWindow"
        defer { NSWindow.removeFrame(usingName: name) }
        let controller = DetachedDashboardWindowController()
        func open() throws -> NSWindow {
            controller.show(rootView: AnyView(Text(verbatim: "probe")), appearance: nil)
            return try #require(NSApplication.shared.windows.first { $0.frameAutosaveName == name })
        }
        let first = try open()
        first.setFrame(NSRect(x: 120, y: 90, width: 610, height: 640), display: false)
        let frame = first.frame
        controller.close()
        #expect(try open().frame == frame)
        controller.close()
    }
}
