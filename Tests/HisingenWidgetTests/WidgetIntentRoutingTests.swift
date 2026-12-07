import Testing
@testable import HisingenIntents
@testable import HisingenWidget

/// Pins the seam the widget buttons rely on: the shared intent types open the app, and the
/// router hands each command and vehicle to whatever the app installed. Serialized because the
/// registry is process-wide, like `AutomationHandoff`.
@Suite("Widget intent routing", .serialized)
struct WidgetIntentRoutingTests {
    @MainActor
    private final class Recorder: VehicleWidgetCommandHandling {
        var commands: [VehicleWidgetCommand] = []
        var vins: [String?] = []
        var answer = "sent"

        func perform(_ command: VehicleWidgetCommand, vin: String?) async throws -> String {
            commands.append(command)
            vins.append(vin)
            return answer
        }
    }

    @Test
    func everyWidgetIntentRunsInTheApp() {
        #expect(WidgetLockVehicleIntent.openAppWhenRun)
        #expect(WidgetUnlockVehicleIntent.openAppWhenRun)
        #expect(WidgetStartClimateIntent.openAppWhenRun)
        #expect(WidgetHonkVehicleIntent.openAppWhenRun)
        #expect(WidgetChargeNowIntent.openAppWhenRun)
        #expect(WidgetStartPreCleaningIntent.openAppWhenRun)
        #expect(WidgetRefreshVehicleIntent.openAppWhenRun)
        #expect(WidgetStopClimateIntent.openAppWhenRun)
        #expect(WidgetOpenTailgateIntent.openAppWhenRun)
        #expect(WidgetCloseTailgateIntent.openAppWhenRun)
        #expect(WidgetOpenWindowsIntent.openAppWhenRun)
        #expect(WidgetCloseWindowsIntent.openAppWhenRun)
        #expect(WidgetStartEngineIntent.openAppWhenRun)
        #expect(WidgetStopEngineIntent.openAppWhenRun)
    }

    @Test
    func theWidgetFacingCommandsCoverButtonsAndControls() {
        #expect(Set(VehicleWidgetCommand.allCases) == Set([
            .lock, .unlock, .startClimate, .stopClimate, .refresh,
            .honkAndFlash, .startChargingOverride, .startPreCleaning,
            .openTailgate, .closeTailgate, .openWindows, .closeWindows,
            .startEngine, .stopEngine,
        ]))
    }

    /// Each real Control Center control names the same shared command the app adapter maps back
    /// to its Remote Command; the kind is the stable identity Control Center stores.
    @Test
    func controlCenterActionsMapToTheirSharedCommand() {
        #expect(VehicleControlAction.unlock.command == .unlock)
        #expect(VehicleControlAction.honk.command == .honkAndFlash)
        #expect(VehicleControlAction.chargeNow.command == .startChargingOverride)
        #expect(VehicleControlAction.preCleaning.command == .startPreCleaning)
        #expect(Set(VehicleControlAction.allCases.map(\.kind)).count == VehicleControlAction.allCases.count)
        #expect(VehicleControlAction.allCases.allSatisfy { $0.kind.hasPrefix("io.kheirallah.hisingen.control.") })
    }

    /// The four real Control Center intents are the controls' actual actions, so this is the
    /// mapping that matters: each one hands its command to the installed app handler.
    @Test
    @MainActor
    func controlIntentsSendTheirCommandThroughTheRouter() async throws {
        VehicleWidgetCommandRouter.resetForTesting()
        defer { VehicleWidgetCommandRouter.resetForTesting() }

        let recorder = Recorder()
        VehicleWidgetCommandRouter.install(recorder)

        _ = try await WidgetUnlockVehicleIntent(vehicle: "YSMWIDGET01").perform()
        _ = try await WidgetHonkVehicleIntent(vehicle: "YSMWIDGET01").perform()
        _ = try await WidgetChargeNowIntent(vehicle: "YSMWIDGET01").perform()
        _ = try await WidgetStartPreCleaningIntent(vehicle: "YSMWIDGET01").perform()

        #expect(recorder.commands == [.unlock, .honkAndFlash, .startChargingOverride, .startPreCleaning])
        #expect(recorder.vins == ["YSMWIDGET01", "YSMWIDGET01", "YSMWIDGET01", "YSMWIDGET01"])
    }

    @Test
    @MainActor
    func routerHandsTheCommandAndVehicleToTheApp() async throws {
        VehicleWidgetCommandRouter.resetForTesting()
        defer { VehicleWidgetCommandRouter.resetForTesting() }

        let recorder = Recorder()
        VehicleWidgetCommandRouter.install(recorder)

        let message = try await VehicleWidgetCommandRouter.send(.startClimate, vin: "YSMWIDGET01")

        #expect(message == "sent")
        #expect(recorder.commands == [.startClimate])
        #expect(recorder.vins == ["YSMWIDGET01"])
    }

    /// The refused command's own sentence is what the intent wraps in its dialog, so a refusal
    /// is shown rather than swallowed by the widget.
    @Test
    @MainActor
    func aRefusalReachesTheIntentDialog() async throws {
        VehicleWidgetCommandRouter.resetForTesting()
        defer { VehicleWidgetCommandRouter.resetForTesting() }

        let recorder = Recorder()
        recorder.answer = "Remote commands are turned off."
        VehicleWidgetCommandRouter.install(recorder)

        let message = try await VehicleWidgetCommandRouter.send(.lock, vin: nil)

        #expect(message == "Remote commands are turned off.")
        #expect(recorder.commands == [.lock])
        #expect(recorder.vins == [nil])
    }
    /// An intent performed while the app is still launching waits for the install, and gives up
    /// instead of hanging when the install never arrives.
    @Test
    @MainActor
    func anIntentGivesUpWhenTheAppNeverInstallsItsHandler() async throws {
        VehicleWidgetCommandRouter.resetForTesting()
        defer { VehicleWidgetCommandRouter.resetForTesting() }
        VehicleWidgetCommandRouter.installTimeout = .milliseconds(50)

        let message = try await VehicleWidgetCommandRouter.send(.lock, vin: nil)

        #expect(message == nil)
    }

    @Test
    @MainActor
    func anIntentWaitingForTheInstallRunsOnceItArrives() async throws {
        VehicleWidgetCommandRouter.resetForTesting()
        defer { VehicleWidgetCommandRouter.resetForTesting() }
        VehicleWidgetCommandRouter.installTimeout = .seconds(5)
        let recorder = Recorder()

        async let pending = VehicleWidgetCommandRouter.send(.unlock, vin: "YSMWAIT")
        await Task.yield()
        VehicleWidgetCommandRouter.install(recorder)

        let message = try await pending
        #expect(message == "sent")
        #expect(recorder.commands == [.unlock])
    }
}
