import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
private final class Recorder {
    var commands: [RemoteCommand] = []
    var vins: [String?] = []
    var routines: [UUID] = []
    var price: ConditionTriggerController.Price?
}

@MainActor
@Suite("Condition triggers")
struct ConditionTriggerTests {
    private let scoped = ScopedPreferences(label: "ConditionTriggers")
    private let recorder = Recorder()
    private var store: PreferencesStore { scoped.store }

    private func controller() -> ConditionTriggerController {
        ConditionTriggerController(
            preferences: store,
            send: { [recorder] command, vin in recorder.commands.append(command); recorder.vins.append(vin); return .sent },
            runRoutine: { [recorder] id, _ in recorder.routines.append(id); return .sent },
            currentPrice: { [recorder] in recorder.price },
            wait: { _ in try await Task.sleep(for: .seconds(3_600)) })
    }

    private func state(battery: Double?, connection: ChargerConnection = .disconnected) -> VehicleState {
        VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: battery, connection: connection),
            identity: VehicleIdentitySnapshot(availability: .unknown, modelName: "Polestar 2", vin: "YSMTEST"),
            freshness: SnapshotFreshness(fetchedAt: Date()))
    }

    @Test("A battery trigger fires on the crossing only, never on the first reading")
    func batteryCrossing() async {
        store.conditionTriggers = [ConditionTrigger(event: .batteryBelow, batteryPercent: 30, command: .lock)]
        let subject = controller()
        await subject.vehicleStateDidUpdate(state(battery: 20))
        #expect(recorder.commands.isEmpty)
        await subject.vehicleStateDidUpdate(state(battery: 40))
        await subject.vehicleStateDidUpdate(state(battery: nil))
        await subject.vehicleStateDidUpdate(state(battery: 29))
        await subject.vehicleStateDidUpdate(state(battery: 28))
        #expect(recorder.commands == [.lock])
        #expect(recorder.vins == ["YSMTEST"])
    }

    @Test("Plugging in fires for its own event and car")
    func plug() async {
        store.conditionTriggers = [
            ConditionTrigger(event: .pluggedIn, command: .lock),
            ConditionTrigger(event: .unplugged, command: .closeWindows),
            ConditionTrigger(event: .pluggedIn, command: .stopClimate, targetVIN: "OTHER"),
        ]
        let subject = controller()
        await subject.vehicleStateDidUpdate(state(battery: 50))
        await subject.vehicleStateDidUpdate(state(battery: 50, connection: .connected))
        #expect(recorder.commands == [.lock])
    }

    @Test("A price trigger needs a crossing and the currency it was written in")
    func price() async {
        let routine = UUID()
        store.conditionTriggers = [
            ConditionTrigger(event: .priceBelow, pricePerKwh: 0.5, command: .lock, routineID: routine),
            ConditionTrigger(event: .priceBelow, pricePerKwh: 0.5, currency: "EUR", command: .lock),
        ]
        let subject = controller()
        for value in [0.4, 0.6, 0.45, 0.44] {
            recorder.price = .init(perKwh: value, currency: "SEK")
            await subject.evaluatePrice()
        }
        #expect(recorder.routines == [routine])
        #expect(recorder.commands.isEmpty)
    }

    @Test("Only a routine made of routine-risk steps runs unattended")
    func routinePolicy() {
        #expect(CommandRoutine(name: "Night", steps: [.lock, .closeWindows]).runsUnattended)
        #expect(!CommandRoutine(name: "Air", steps: [.lock, .openWindows]).runsUnattended)
        #expect(!CommandRoutine(name: "Empty", steps: []).runsUnattended)
    }

    @Test("A schedule saved before routines existed still decodes")
    func decodesOldSchedule() throws {
        let schedule = ScheduledCommand(hour: 7, minute: 0, command: .lock)
        var object = try #require(JSONSerialization.jsonObject(with: JSONEncoder().encode(schedule)) as? [String: Any])
        object["routineID"] = nil
        let decoded = try JSONDecoder().decode(ScheduledCommand.self, from: JSONSerialization.data(withJSONObject: object))
        #expect(decoded == schedule)
    }
}
