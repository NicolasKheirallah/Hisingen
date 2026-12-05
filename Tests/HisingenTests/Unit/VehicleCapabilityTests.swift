import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct VehicleCapabilityTests {
    @Test
    func modelNamesAreNormalized() {
        #expect(VehicleModelFamily(modelName: "Polestar 2") == .polestar2)
        #expect(VehicleModelFamily(modelName: "PS4") == .polestar4)
        #expect(VehicleModelFamily(modelName: "Polestar Four") == .polestar4)
        #expect(VehicleModelFamily(modelName: nil) == .unknown(nil))
    }

    @Test
    func polestar2UsesVehicleManagedClimateTarget() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 2")
        #expect(profile.support(for: .climateStartStop) == .supported)
        #expect(profile.support(for: .climateTemperature) == .vehicleManaged)
        #expect(!(profile.hasSelectableClimateTemperature))

        let requested = RemoteCommand.startClimate(
            temperatureCelsius: 23,
            frontLeftSeat: .level3, frontRightSeat: .level2,
            rearLeftSeat: .level1, rearRightSeat: .off,
            steeringWheel: .level3
        )
        let adapted = requested.adapted(to: profile)
        guard case .startClimate(let temperature, let frontLeft, let frontRight,
                                 let rearLeft, let rearRight, let steering) = adapted else {
            Issue.record("Expected climate command")
            return
        }
        #expect(temperature == 0)
        #expect(frontLeft == .unspecified)
        #expect(frontRight == .unspecified)
        #expect(rearLeft == .unspecified)
        #expect(rearRight == .unspecified)
        #expect(steering == .unspecified)
    }

    @Test
    func polestar4SupportsSelectableClimateButNotAmpLimit() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 4")
        #expect(profile.support(for: .climateTemperature) == .supported)
        #expect(profile.support(for: .seatHeating) == .supported)
        #expect(profile.support(for: .chargingCurrentLimit) == .unavailable)
        #expect(profile.support(for: .preCleaning) == .unavailable)
        #expect(!(profile.permits(.chargingCurrentLimit)))
    }

    @Test
    func automaticClimateWireRequestIncludesDefaultTemperatureAndOmitsUnsupportedSeats() throws {
        let data = PolestarGRPC.climateStartRequest(
            vin: "TESTVIN", temperature: 0,
            frontLeft: .unspecified, frontRight: .unspecified,
            rearLeft: .unspecified, rearRight: .unspecified,
            steeringWheel: .unspecified
        )
        let fields = Protobuf.fields(data)
        #expect(fields.first { $0.number == 2 }?.varint == 1)
        let tempField = try #require(fields.first { $0.number == 3 })
        #expect(Protobuf.float(from: tempField.data) == 22)
        for field in 4...8 {
            #expect(fields.first { $0.number == field } == nil)
        }
    }

    @Test
    func unknownModelsRemainProbeable() {
        let profile = VehicleCapabilityProfile(modelName: "Future vehicle")
        #expect(profile.support(for: .climateTemperature) == .backendDependent)
        #expect(profile.permits(.climateTemperature))
    }

    @Test
    func unknownModelPreservesOriginalName() {
        let model = VehicleModelFamily(modelName: "Polestar 7 Synergy")
        guard case .unknown(let name) = model else {
            Issue.record("Expected unknown model")
            return
        }
        #expect(name == "Polestar 7 Synergy")
        #expect(model.displayName == "Polestar 7 Synergy")
        #expect(!(model.isKnown))
    }

    @Test
    func polestar2DoesNotShowClimateTemperatureControl() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 2")
        #expect(profile.permits(.climateStartStop))
        #expect(!(profile.hasSelectableClimateTemperature))
    }

    @Test
    func polestar4ShowsClimateTemperatureControl() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 4")
        #expect(profile.permits(.climateStartStop))
        #expect(profile.hasSelectableClimateTemperature)
        #expect(profile.hasSelectableSeatHeating)
    }

    @Test
    func polestar4HidesChargingCurrentLimitAndPreCleaning() {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 4")
        #expect(!(profile.permits(.chargingCurrentLimit)))
        #expect(!(profile.permits(.preCleaning)))
        #expect(!(profile.permits(.connectivity)))
        #expect(!(profile.permits(.softwareInstallControl)))
    }

    @Test
    func polestar2TyrePressureValuesAreProbedNotAssumed() {
        // The MY23 reference car reported warning level only, but that is a backend fact for
        // one car – the profile must not hard-block numeric pressures for every Polestar 2.
        let profile = VehicleCapabilityProfile(modelName: "Polestar 2")
        #expect(profile.support(for: .tyrePressureValues) == .backendDependent)
        #expect(profile.permits(.tyrePressureValues))
    }

    @Test
    func volvoXC40AndEX40HideSelectableTemperatureAndSeatHeating() {
        let xc40Profile = VehicleCapabilityProfile(modelName: "XC40 Recharge")
        #expect(!(xc40Profile.hasSelectableClimateTemperature))
        #expect(!(xc40Profile.hasSelectableSeatHeating))
        #expect(!(xc40Profile.hasSelectableSteeringWheelHeating))
        #expect(xc40Profile.permits(.climateStartStop))
        #expect(xc40Profile.permits(.locks))
        #expect(xc40Profile.permits(.honkAndFlash))
        #expect(!(xc40Profile.permits(.chargeTarget)))
        #expect(!(xc40Profile.permits(.chargingCurrentLimit)))

        let ex40Profile = VehicleCapabilityProfile(modelName: "EX40 Single Motor")
        #expect(!(ex40Profile.hasSelectableClimateTemperature))
        #expect(!(ex40Profile.hasSelectableSeatHeating))
        #expect(!(ex40Profile.hasSelectableSteeringWheelHeating))
        #expect(ex40Profile.permits(.climateStartStop))
    }

    @Test
    func volvoEX30AndEX90StartClimateWithoutSelectableSetpoints() {
        // Volvo's public climatization command accepts no temperature or seat-heating body.
        // The profile previously claimed these were selectable, so the UI showed a setpoint
        // that was silently dropped at dispatch.
        let ex30Profile = VehicleCapabilityProfile(modelName: "EX30 Ultra")
        #expect(!ex30Profile.hasSelectableClimateTemperature)
        #expect(!ex30Profile.hasSelectableSeatHeating)
        #expect(!ex30Profile.hasSelectableSteeringWheelHeating)
        #expect(ex30Profile.permits(.climateStartStop))

        let ex90Profile = VehicleCapabilityProfile(modelName: "EX90 Twin Motor")
        #expect(!ex90Profile.hasSelectableClimateTemperature)
        #expect(!ex90Profile.hasSelectableSeatHeating)
        #expect(!ex90Profile.hasSelectableSteeringWheelHeating)
        #expect(ex90Profile.permits(.climateStartStop))
    }

    @Test
    func polestarNeverAdvertisesProviderImpossibleControls() {
        // The C3 invocation surface has no engine command and no reduced-guard lock;
        // `ProviderCommandCatalog` refuses both and `PolestarGRPCRemote` throws. A car that
        // advertises either (lock_type 3 sets reduced guard, module field 27 sets engine) used
        // to outrank the model table and render a control that failed at dispatch.
        let profile = VehicleCapabilityProfile(
            modelName: "Polestar 2",
            advertised: [.engineStart: true, .reducedGuardLock: true]
        )
        #expect(profile.support(for: .engineStart) == .unavailable)
        #expect(profile.support(for: .reducedGuardLock) == .unavailable)
    }

    @Test
    func volvoDoesNotOfferClimateTimersOrChargingSchedules() {
        // Neither resource nor write exists in Volvo's public API. Leaving these at
        // `.backendDependent` rendered a climate-timer button and a dimmed Charging Controls
        // card whose every command the catalog refuses.
        for modelName in ["XC40", "EX30", "EX90", "ES90", "V90"] {
            let profile = VehicleCapabilityProfile(modelName: modelName)
            #expect(profile.support(for: .climateTimers) == .unavailable, "\(modelName) climate timers")
            #expect(profile.support(for: .chargingSchedule) == .unavailable, "\(modelName) charging schedule")
        }
    }
}
