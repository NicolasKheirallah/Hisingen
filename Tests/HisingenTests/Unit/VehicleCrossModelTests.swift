import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct VehicleCrossModelTests {

    @Test
    func testModelFamilyIdentification() {
        #expect(VehicleModelFamily(modelName: "Polestar 2") == .polestar2)
        #expect(VehicleModelFamily(modelName: "Polestar 2 Long Range Dual Motor") == .polestar2)
        #expect(VehicleModelFamily(modelName: "Polestar 2 BST edition 270") == .polestar2)
        #expect(VehicleModelFamily(modelName: "Polestar 3") == .polestar3)
        #expect(VehicleModelFamily(modelName: "Polestar 4") == .polestar4)
        #expect(VehicleModelFamily(modelName: "Polestar 4 Long Range") == .polestar4)
        #expect(VehicleModelFamily(modelName: "Polestar 1") == .polestar1)
        #expect(VehicleModelFamily(modelName: "Polestar 5") == .polestar5)
        #expect(VehicleModelFamily(modelName: "Polestar 6") == .polestar6)
        #expect(VehicleModelFamily(modelName: "Unknown Prototype") == .unknown("Unknown Prototype"))
        #expect(VehicleModelFamily(modelName: nil) == .unknown(nil))
    }

    @Test
    func testPolestar2CapabilityProfile() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 2")
        #expect(!(profile.hasSelectableClimateTemperature))
        #expect(!(profile.hasSelectableSeatHeating))
        #expect(profile.support(for: .climateTemperature) == .vehicleManaged)
        #expect(profile.support(for: .seatHeating) == .vehicleManaged)
        #expect(profile.support(for: .steeringWheelHeating) == .vehicleManaged)
        #expect(profile.support(for: .chargingCurrentLimit) == .supported)
        #expect(profile.support(for: .preCleaning) == .supported)
        #expect(profile.support(for: .tyrePressureValues) == .backendDependent)
        #expect(profile.support(for: .climateStartStop) == .supported)
        #expect(profile.support(for: .locks) == .supported)
        #expect(profile.support(for: .windows) == .supported)
        #expect(profile.support(for: .honkAndFlash) == .supported)
    }

    @Test
    func testPolestar4CapabilityProfile() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 4")
        #expect(profile.hasSelectableClimateTemperature)
        #expect(profile.hasSelectableSeatHeating)
        #expect(profile.support(for: .climateTemperature) == .supported)
        #expect(profile.support(for: .seatHeating) == .supported)
        #expect(profile.support(for: .steeringWheelHeating) == .supported)
        #expect(profile.support(for: .chargingCurrentLimit) == .unavailable)
        #expect(profile.support(for: .preCleaning) == .unavailable)
        #expect(profile.support(for: .connectivity) == .unavailable)
        #expect(profile.support(for: .softwareInstallControl) == .unavailable)
        #expect(profile.support(for: .tyrePressureValues) == .supported)
        #expect(profile.support(for: .climateStartStop) == .supported)
        #expect(profile.support(for: .locks) == .supported)
    }

    @Test
    func testPolestar3CapabilityProfile() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 3")
        #expect(profile.hasSelectableClimateTemperature)
        #expect(profile.hasSelectableSeatHeating)
        #expect(profile.support(for: .climateTemperature) == .supported)
        #expect(profile.support(for: .seatHeating) == .supported)
        #expect(profile.support(for: .climateStartStop) == .supported)
    }

    @Test
    func testCommandAdaptationForPolestar2StripsUnsupportedParameters() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 2")
        let richCommand = RemoteCommand.startClimate(
            temperatureCelsius: 21.5,
            frontLeftSeat: .level3,
            frontRightSeat: .level2,
            rearLeftSeat: .level1,
            rearRightSeat: .off,
            steeringWheel: .level2
        )
        let adapted = richCommand.adapted(to: profile)
        guard case .startClimate(let temp, let fl, let fr, let rl, let rr, let sw) = adapted else {
            Issue.record("Expected startClimate command")
            return
        }
        #expect(temp == 0.0)
        #expect(fl == HeatingLevel.unspecified)
        #expect(fr == HeatingLevel.unspecified)
        #expect(rl == HeatingLevel.unspecified)
        #expect(rr == HeatingLevel.unspecified)
        #expect(sw == HeatingLevel.unspecified)
        #expect(adapted.title == "Start climate (automatic)")
    }

    @Test
    func testCommandAdaptationForPolestar4PreservesAllParameters() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 4")
        let richCommand = RemoteCommand.startClimate(
            temperatureCelsius: 20.5,
            frontLeftSeat: .level3,
            frontRightSeat: .level2,
            rearLeftSeat: .level1,
            rearRightSeat: .off,
            steeringWheel: .level2
        )
        let adapted = richCommand.adapted(to: profile)
        guard case .startClimate(let temp, let fl, let fr, let rl, let rr, let sw) = adapted else {
            Issue.record("Expected startClimate command")
            return
        }
        #expect(temp == 20.5)
        #expect(fl == HeatingLevel.level3)
        #expect(fr == HeatingLevel.level2)
        #expect(rl == HeatingLevel.level1)
        #expect(rr == HeatingLevel.off)
        #expect(sw == HeatingLevel.level2)
        #expect(adapted.title == L10n.format("Start climate at %.1f °C", 20.5))
    }

    @Test
    func testCrossVehicleSwitchingIsolation() {
        let p4State = makeVehicleState(vin: "YS2P4000000000001", modelName: "Polestar 4", battery: 78.0)
        #expect(p4State.capabilityProfile.hasSelectableClimateTemperature)
        #expect(!(p4State.capabilityProfile.permits(VehicleCapability.chargingCurrentLimit)))

        let p2State = makeVehicleState(vin: "YS2P2000000000002", modelName: "Polestar 2", battery: 55.0)
        #expect(!(p2State.capabilityProfile.hasSelectableClimateTemperature))
        #expect(p2State.capabilityProfile.permits(VehicleCapability.chargingCurrentLimit))


        let merged = p2State.mergingLastKnown(from: p4State, features: FeatureSelection.default)
        #expect(merged.identity.vin == "YS2P2000000000002")
        #expect(merged.identity.modelName == "Polestar 2")
        #expect(merged.energy.batteryPercentage == 55.0)
        #expect(!(merged.capabilityProfile.hasSelectableClimateTemperature))
    }

    @Test
    func testVehicleBuildOptionsAndSpecs() {
        var state = makeVehicleState(vin: "YS2P2000000000001", modelName: "Polestar 2", battery: 78.0)
        state.identity.structureWeek = "202342"
        // TESTS-14: set-then-read-back property echoes removed; keep the assertion that
        // exercises real logic (build-week formatting).
        #expect(state.formattedBuildWeek == "2023 · W42")
    }

    @Test
    func testVehicleInfoTabFieldCompleteness() {
        var state = makeVehicleState(vin: "YS2ED400000000002", modelName: "Polestar 2 Long Range Dual Motor", battery: 72.0)
        state.identity.externalColour = "Thunder"
        state.identity.upholstery = "Charcoal Embossed Textile"
        state.identity.structureWeek = "202401"
        state.identity.pno34 = "P20412"
        state.identity.internalVehicleIdentifier = "V-12345"
        state.identity.accountMarket = "SE"
        state.identity.gearbox = "automatic"
        state.identity.steeringOrientation = "LEFT_HAND_DRIVE"
        state.energy.reportedBatteryCapacityKwh = 78.0
        state.airQuality = VehicleAirQuality(
            cleaningState: .on,
            airQualityIndex: 12,
            particulateMatter25: 3,
            externalParticulateMatter25: 18,
            filterRemainingPercent: 94
        )
        state.location = VehicleLocation(
            latitude: 57.7089,
            longitude: 11.9746,
            altitudeMeters: 45.0,
            accuracyMeters: 3.5,
            parkingBrakeEngaged: true,
            gear: "P"
        )
        state.climateStatus = VehicleClimateStatus(
            activity: .heating,
            timeRemainingMinutes: 15,
            timerTriggered: false,
            interiorTemperatureCelsius: 19.5,
            requestedTemperatureCelsius: 21.0,
            driverSeatHeatingLevel: 2,
            passengerSeatHeatingLevel: 1,
            steeringWheelHeatingLevel: 1
        )

        // TESTS-14: the property echoes for the values assigned above are gone; the
        // remaining assertions exercise computed/formatted properties.
        #expect(state.formattedBuildWeek == "2024 · W01")
        #expect(state.formattedSteeringOrientation == "Left_Hand_Drive")
        #expect(state.model.nominalWltpRangeKm == 480.0)
        #expect(state.model.nominalBatteryCapacityKwh == 78.0)
    }

    @Test
    func testBatteryStateOfHealthAndDegradationCalculations() {
        var my23State = VehicleState(
            batteryPercentage: 85.0, rangeKm: 380, chargingState: .idle,
            estimatedChargingTimeToFullMinutes: nil, chargeTargetPercentage: 90,
            chargingPowerWatts: nil, chargingCurrentAmps: nil, chargingVoltageVolts: nil,
            chargingType: .unknown, chargerConnection: .disconnected, availability: .available,
            modelName: "Polestar 2", modelYear: "2023", registrationNo: "ZCJ06G",
            vin: "YSMTEST0000000001", ownerFirstName: "Nico", odometerKm: 35000,
            daysToService: 180, distanceToServiceKm: 15000, serviceWarning: false,
            fluidWarnings: [], powertrain: .bev, reportedBatteryCapacityKwh: nil,
            imageData: nil, fetchedAt: Date(), vehicleReportedAt: Date(), dataWarnings: []
        )
        my23State.identity.structureWeek = "202240"

        #expect(my23State.factoryNominalBatteryCapacityKwh == 78.0)
        #expect(my23State.factoryUsableBatteryCapacityKwh == 75.0)
        #expect(my23State.batteryPackDescription.contains("78.0 kWh Long Range"))
        #expect(my23State.batteryDegradationPercent == nil)
        #expect(my23State.batteryHealthStatus == "Unavailable")
        #expect(my23State.configuredCapacityReference(specification: nil).kwh == 75.0)
    }

    @Test
    func testVolvoBatterySpecificationIsNotUsedAsSoHMeasurement() {
        let state = VehicleState(
            batteryPercentage: 80.0, rangeKm: 40, chargingState: .idle,
            estimatedChargingTimeToFullMinutes: nil, chargeTargetPercentage: 90,
            chargingPowerWatts: nil, chargingCurrentAmps: nil, chargingVoltageVolts: nil,
            chargingType: .unknown, chargerConnection: .disconnected, availability: .available,
            modelName: "V60 Recharge", modelYear: "2021", registrationNo: nil,
            vin: "YV1TESTV60RECHARGE", ownerFirstName: nil, odometerKm: 50000,
            daysToService: nil, distanceToServiceKm: nil, serviceWarning: false,
            fluidWarnings: [], powertrain: .phev, reportedBatteryCapacityKwh: 11.83,
            imageData: nil, fetchedAt: Date(), vehicleReportedAt: Date(), dataWarnings: []
        )

        #expect(state.factoryNominalBatteryCapacityKwh == 11.6)
        #expect(state.factoryUsableBatteryCapacityKwh == 9.1)
        #expect(state.batteryDegradationPercent == nil)
        #expect(state.configuredCapacityReference(specification: nil).kwh == 9.1)
    }

    @Test
    func testUnknownModelDoesNotInventBatteryCapacity() {
        let state = VehicleState(
            batteryPercentage: 50.0, rangeKm: 20, chargingState: .idle,
            estimatedChargingTimeToFullMinutes: nil, chargeTargetPercentage: 90,
            chargingPowerWatts: nil, chargingCurrentAmps: nil, chargingVoltageVolts: nil,
            chargingType: .unknown, chargerConnection: .disconnected, availability: .available,
            modelName: "Unknown Prototype", modelYear: "2023", registrationNo: nil,
            vin: "UNKNOWN-BATTERY-001", ownerFirstName: nil, odometerKm: nil,
            daysToService: nil, distanceToServiceKm: nil, serviceWarning: false,
            fluidWarnings: [], powertrain: .phev, reportedBatteryCapacityKwh: 18.8,
            imageData: nil, fetchedAt: Date(), vehicleReportedAt: Date(), dataWarnings: []
        )

        #expect(state.factoryNominalBatteryCapacityKwh == 0.0)
        #expect(state.configuredCapacityReference(specification: nil).kwh == 0.0)
        // The configured rule is the one that must not invent a capacity; the measured rule is
        // allowed to use what the provider actually reported.
        #expect(state.measuredCapacityReference(specification: nil) == .providerReported(18.8))
    }

    @MainActor
    @Test
    func testPartialChargeSoHDoesNotDisableTelemetryPersistence() async {
        let defaults = UserDefaults(suiteName: TestDefaults.suite("HisingenTests.VehicleStateStore.SoH"))!
        defaults.removePersistentDomain(forName: TestDefaults.suite("HisingenTests.VehicleStateStore.SoH"))
        let database = VehicleDatabase.inMemory()
        let state = VehicleState(
            batteryPercentage: 80.0, rangeKm: 40, chargingState: .idle,
            estimatedChargingTimeToFullMinutes: nil, chargeTargetPercentage: 90,
            chargingPowerWatts: nil, chargingCurrentAmps: nil, chargingVoltageVolts: nil,
            chargingType: .unknown, chargerConnection: .disconnected, availability: .available,
            modelName: "V60 Recharge", modelYear: "2021", registrationNo: nil,
            vin: "YV1STORETESTV60", ownerFirstName: nil, odometerKm: 50000,
            daysToService: nil, distanceToServiceKm: nil, serviceWarning: false,
            fluidWarnings: [], tripMeterManualKm: 10.0, powertrain: .phev,
            reportedBatteryCapacityKwh: 11.83, imageData: nil, fetchedAt: Date(),
            vehicleReportedAt: Date(), dataWarnings: []
        )

        let store = VehicleStateStore(defaults: defaults, database: database)
        store.save(state)
        // Telemetry is one of the coalesced derived passes; the snapshot is already durable.
        await store.drainHistory()
        let counts = database.recordCounts()
        #expect(counts.telemetry == 1)
        #expect(counts.batteryHealth == 0)
        defaults.removePersistentDomain(forName: TestDefaults.suite("HisingenTests.VehicleStateStore.SoH"))
    }

    @Test
    func testChargingSessionSynthesisWithEffectiveCapacity() {
        var startState = makeVehicleState(
            vin: "YSMTEST0000000001",
            modelName: "Polestar 2",
            battery: 20.0,
            chargingState: .charging,
            chargerConnection: .connected,
            powerWatts: 11000
        )
        startState.energy.samples = [
            ChargingSample(timestamp: Date().addingTimeInterval(-3600), batteryPercentage: 20.0, powerWatts: 11000),
            ChargingSample(timestamp: Date().addingTimeInterval(-1800), batteryPercentage: 50.0, powerWatts: 11000)
        ]

        let endState = makeVehicleState(
            vin: "YSMTEST0000000001",
            modelName: "Polestar 2",
            battery: 80.0,
            chargingState: .idle,
            chargerConnection: .connected
        )

        let session = ChargingSession.completed(previous: startState, current: endState, pricePerKwh: 2.50)
        #expect(session != nil)
        #expect(session?.startBatteryPercentage == 20.0)
        #expect(session?.endBatteryPercentage == 80.0)
        // 60% of 75.0 kWh usable = 45.0 kWh
        #expect(session?.kwhDelivered == 47.4)
        #expect(session?.cost == 47.4 * 2.50)
    }

    @Test
    func testWorkshopIDAndPlugInReminder() {
        var state = makeVehicleState(vin: "YSMTEST0000000001", modelName: "Polestar 2", battery: 35.0)
        state.maintenance.service.preferredWorkshopID = "SE-GOT-001"
        state.maintenance.service.preferredWorkshopName = "Bilia Sisjön"
        #expect(state.maintenance.service.preferredWorkshopID == "SE-GOT-001")
        #expect(state.maintenance.service.preferredWorkshopName == "Bilia Sisjön")

        #expect(Notifier.plugInReminderCondition(state))

        let pluggedIn = makeVehicleState(
            vin: "YSMTEST0000000001",
            modelName: "Polestar 2",
            battery: 35.0,
            chargerConnection: .connected
        )
        #expect(!(Notifier.plugInReminderCondition(pluggedIn)))

        let fullBattery = makeVehicleState(
            vin: "YSMTEST0000000001",
            modelName: "Polestar 2",
            battery: 75.0,
            chargerConnection: .disconnected
        )
        #expect(!(Notifier.plugInReminderCondition(fullBattery)))
    }

    private func makeVehicleState(
        vin: String,
        modelName: String,
        battery: Double,
        chargingState: ChargingState = .idle,
        chargerConnection: ChargerConnection = .disconnected,
        powerWatts: Int? = nil
    ) -> VehicleState {
        // TESTS-12: thin wrapper over the shared TestSupport fixture builder.
        vehicle(
            vin: vin, battery: battery, rangeKm: 350,
            state: chargingState,
            connection: chargerConnection,
            chargingType: .none,
            powerWatts: powerWatts,
            currentAmps: 16,
            modelName: modelName, modelYear: "2024",
            registrationNo: "TEST123", ownerFirstName: "Nico",
            odometerKm: 25_000, daysToService: 120, distanceToServiceKm: 5_000,
            reportedBatteryCapacityKwh: 75.0
        )
    }
}
