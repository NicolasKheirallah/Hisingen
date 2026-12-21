import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct VehicleHistoryRecorderTests {
    @Test
    func recordPersistsTheSnapshotBeforeDerivingLaterHistory() async throws {
        let suite = TestDefaults.suite("HisingenTests.VehicleHistoryRecorder.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let database = VehicleDatabase.inMemory()
        let recorder = VehicleHistoryRecorder(
            database: database,
            preferences: PreferencesStore(defaults: defaults)
        )
        let state = vehicle(vin: "YSM-HISTORY", battery: 72, brand: .polestar)

        recorder.saveAuthoritative(state)
        recorder.record(state)
        await recorder.drain()

        let snapshot = try #require(database.snapshots.loadSnapshot(for: state.identity.vin))
        #expect(snapshot.identity.vin == state.identity.vin)
        #expect(snapshot.energy.batteryPercentage == state.energy.batteryPercentage)
        #expect(snapshot.freshness.isCached)
    }

    @Test
    func historyRecordsReportedVehicleReadingsWithoutBatteryPercentage() async {
        let database = VehicleDatabase.inMemory()
        let preferences = ScopedPreferences(label: "ICEHistory")
        let recorder = VehicleHistoryRecorder(database: database, preferences: preferences.store)
        let vin = "YV1-ICE-HISTORY"
        var state = vehicle(vin: vin, battery: nil, brand: .volvo,
                            climateStatus: .init(activity: .idle, timeRemainingMinutes: nil,
                                                 timerTriggered: false, interiorTemperatureCelsius: 19))
        state.connectivity = .init(state: .connected, networkType: "LTE", signalBars: 3)
        state.softwareInfo = .init(version: "3.1", state: .downloaded)

        recorder.record(state)
        await recorder.drain()

        #expect(database.history.recentConnectivity(for: vin).first?.signalBars == 3)
        #expect(database.history.recentCabinClimate(for: vin).first?.interiorCelsius == 19)
        #expect(database.history.metrics(for: vin, metric: .softwareVersion).first?.text == "3.1")
        #expect(database.history.metrics(for: vin, metric: .batteryLevel).isEmpty)
    }

    @Test
    func stateOfHealthUpdatesOnlyFromAFullChargeSnapshot() async throws {
        let suite = TestDefaults.suite("HisingenTests.VehicleHistoryRecorder.SoH.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let database = VehicleDatabase.inMemory()
        let recorder = VehicleHistoryRecorder(
            database: database,
            preferences: PreferencesStore(defaults: defaults)
        )
        var state = vehicle(vin: "YSM-SOH", battery: 100, brand: .polestar)
        state.maintenance.odometerKm = 10_000

        recorder.saveAuthoritative(state)
        recorder.record(state)
        await recorder.drain()
        let saved = try #require(database.history.batteryHealthHistory(for: state.identity.vin).first)
        #expect(saved.measurementSource == BatteryHealthRecord.fullChargeRangeSource)

        state.energy.batteryPercentage = 80
        state.energy.rangeKm = 50
        state.maintenance.odometerKm = 11_000
        recorder.saveAuthoritative(state)
        recorder.record(state)
        await recorder.drain()

        let history = database.history.batteryHealthHistory(for: state.identity.vin)
        #expect(history.count == 1)
        #expect(history.first?.stateOfHealthPct == saved.stateOfHealthPct)
    }

    @Test(arguments: [nil as Double?, 10, 11])
    func chargePlaceUsesThePairedLocationWhenPositionIsKnown(latitude: Double?) async throws {
        let suite = TestDefaults.suite("HisingenTests.VehicleHistoryRecorder.Place.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.storeChargingHistory = true
        let database = VehicleDatabase.inMemory()
        let recorder = VehicleHistoryRecorder(database: database, preferences: preferences)
        let vin = "YSM-CHARGE-PLACE"
        let home = ChargeLocationSnapshot(
            id: "paired-home", alias: "Garage", latitude: 10, longitude: 10, ampLimit: 16, minimumSoc: 0,
            optimisedChargingEnabled: false, optimisedChargingMode: 0, kind: ChargeLocationKind.saved.rawValue
        )
        let work = ChargeLocationSnapshot(
            id: "saved-work", alias: "Work", latitude: 11, longitude: 10, ampLimit: 16, minimumSoc: 0,
            optimisedChargingEnabled: false, optimisedChargingMode: 0, kind: ChargeLocationKind.saved.rawValue
        )
        let store = HomeChargingStore(defaults: defaults, keychain: preferences.keychain)
        store.pairings = [HomeChargingPairing(
            baseURL: "", chargerID: "wallbox", chargerName: "Garage", entities: HomeChargerEntityMap(),
            vin: vin, locationID: home.id, locationAlias: home.alias
        )]
        var state = vehicle(
            vin: vin, state: .charging, connection: .connected, chargingType: .ac,
            powerWatts: 11_000, location: latitude.map { VehicleLocation(latitude: $0, longitude: 10) }
        )
        state.energy.locations = [home, work]
        state.chargeLocationPresence = ChargeLocationPresence.resolve(
            location: state.location, locations: state.energy.locations, previous: nil
        )

        recorder.record(state)
        await recorder.drain()

        let session = try #require(database.charging.activeChargingSession(for: vin))
        #expect(session.place == (latitude == 11 ? .publicCharging : .home))
    }

    @Test func dcChargingAtHomeGPSIsRecordedAsPublic() async throws {
        let suite = TestDefaults.suite("HisingenTests.VehicleHistoryRecorder.DCPlace.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.storeChargingHistory = true
        let database = VehicleDatabase.inMemory()
        let recorder = VehicleHistoryRecorder(database: database, preferences: preferences)
        let vin = "YSM-DC-PLACE"
        let home = ChargeLocationSnapshot(
            id: "paired-home", alias: "Garage", latitude: 10, longitude: 10, ampLimit: 16, minimumSoc: 0,
            optimisedChargingEnabled: false, optimisedChargingMode: 0, kind: ChargeLocationKind.saved.rawValue
        )
        let store = HomeChargingStore(defaults: defaults, keychain: preferences.keychain)
        store.pairings = [HomeChargingPairing(
            baseURL: "", chargerID: "wallbox", chargerName: "Garage", entities: HomeChargerEntityMap(),
            vin: vin, locationID: home.id, locationAlias: home.alias
        )]
        var state = vehicle(
            vin: vin, state: .charging, connection: .connected, chargingType: .dc,
            powerWatts: 120_000, location: VehicleLocation(latitude: 10, longitude: 10)
        )
        state.energy.locations = [home]
        state.chargeLocationPresence = ChargeLocationPresence.resolve(
            location: state.location, locations: state.energy.locations, previous: nil
        )

        recorder.record(state)
        await recorder.drain()

        let session = try #require(database.charging.activeChargingSession(for: vin))
        #expect(session.place == .publicCharging)
    }

    @Test(arguments: [true, false])
    func repeatedChargesUseTheSavedAliasOnlyWhenLocationHistoryIsEnabled(persistLocation: Bool) async throws {
        let suite = TestDefaults.suite("HisingenTests.VehicleHistoryRecorder.Alias.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.storeChargingHistory = true
        preferences.persistLocationHistory = persistLocation
        let database = VehicleDatabase.inMemory()
        let recorder = VehicleHistoryRecorder(database: database, preferences: preferences)
        let home = ChargeLocationSnapshot(
            id: "home", alias: " Home ", latitude: 10, longitude: 10, ampLimit: 16, minimumSoc: 0,
            optimisedChargingEnabled: false, optimisedChargingMode: 0, kind: ChargeLocationKind.saved.rawValue
        )
        let base = Date(timeIntervalSince1970: 1_700_000_000)
        let vin = "YSM-CHARGE-ALIAS"
        for index in 0..<4 {
            let start = base.addingTimeInterval(Double(index) * 86_400)
            let location = VehicleLocation(latitude: 10 + Double(index) * 0.0001, longitude: 10)
            var charging = vehicle(
                vin: vin, battery: 20, state: .charging, connection: .connected, chargingType: .ac,
                powerWatts: index == 3 ? 3_300 : 11_000, location: location, fetchedAt: start)
            charging.energy.locations = [home]
            charging.chargeLocationPresence = ChargeLocationPresence.resolve(
                location: location, locations: charging.energy.locations, previous: nil)
            recorder.record(charging)
            recorder.record(vehicle(
                vin: vin, battery: 40, state: .complete, connection: .connected, chargingType: .ac,
                location: location, fetchedAt: start.addingTimeInterval(1_800)))
        }
        await recorder.drain()

        let sessions = database.charging.recentChargingSessions(for: vin)
        #expect(sessions.count == 4)
        let expectedName: String? = persistLocation ? "Home" : nil
        #expect(sessions.allSatisfy { $0.locationName == expectedName })
        let anomalyIDs = HistoryInsights.sessionPeakAnomalies(in: sessions)
        if persistLocation {
            let newest = try #require(sessions.first)
            #expect(anomalyIDs == [newest.id])
        } else {
            #expect(anomalyIDs.isEmpty)
        }
    }
}
