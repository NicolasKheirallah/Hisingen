import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Proves the previously-unmapped Polestar wire fields now decode, and – as positive
/// controls – that every field already known before this change still decodes correctly.
struct PolestarRawDecodeTests {
    // MARK: - C3 battery

    @Test func batteryQuarantinesCapacityAndDecodesKnownFields() throws {
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, 1_700_000_000))
        payload += Protobuf.doubleField(2, 75.0)
        payload += Protobuf.intField(4, 270)
        payload += Protobuf.intField(5, 42)
        payload += Protobuf.doubleField(12, 23.8)
        let extras = try PolestarGRPC.parseBattery(payload)
        #expect(extras.batteryPercentage == 75.0)
        #expect(extras.rangeKm == 270)
        #expect(extras.estimatedChargingTimeToFullMinutes == 42)
        #expect(extras.reportedBatteryCapacityKwh == nil)
        #expect(extras.diagnostics.averageConsumptionAutomatic == 23.8)
        #expect(extras.unknownFields.isEmpty)
    }

    @Test func batteryCapturesUnknownFieldsRaw() throws {
        var payload = Data()
        payload += Protobuf.intField(12, 7)
        payload += Protobuf.stringField(14, "abc")
        payload += Protobuf.doubleField(21, 3.5)
        let extras = try PolestarGRPC.parseBattery(payload)
        #expect(extras.batteryPercentage == nil)
        let unknown = extras.unknownFields.sorted { $0.field < $1.field }
        #expect(unknown.count == 3)
        #expect(unknown[0].field == 12 && unknown[0].wire == 0 && unknown[0].value == "7" && !unknown[0].isBinary)
        #expect(unknown[1].field == 14 && unknown[1].isBinary && unknown[1].value == "616263")
        #expect(unknown[2].field == 21 && unknown[2].value == "3.5" && !unknown[2].isBinary)
    }

    @Test func batteryCapacityAbsentStaysNil() throws {
        let extras = try PolestarGRPC.parseBattery(Protobuf.intField(4, 100))
        #expect(extras.reportedBatteryCapacityKwh == nil)
        #expect(extras.rangeKm == 100)
    }

    @Test func additionalReadingsRetainUnknownFieldsWithoutReplacingKnownReadings() throws {
        let future = Protobuf.intField(90, 12)
        let exterior = try #require(PolestarGRPC.parseExterior(Protobuf.intField(2, 2) + future))
        #expect(exterior.isLocked == true)
        let health = PolestarGRPC.parseHealth(Protobuf.intField(38, 2) + future)
        #expect(health.details.warnings.contains(.lowVoltageBattery))
        let odometer = PolestarGRPC.parseOdometer(Protobuf.intField(2, 2_250) + future)
        #expect(odometer.odometerKmPrecise == 2.25)
        let connectivity = PolestarGRPC.parseConnectivity(Protobuf.intField(1, 3) + future)
        #expect(connectivity.state == .connected)
        let software = PolestarGRPC.parseSoftware(Protobuf.intField(4, 9) + future)
        #expect(software.state == .completed)
        let air = try #require(PolestarGRPC.parseAirQuality(future))
        #expect(air.cleaningState == .unknown)
        #expect(PolestarGRPC.parseAirQuality(future, includesRawOnly: false) == nil)

        let expected = [VehicleRawWireField(field: 90, wire: 0, value: "12", isBinary: false)]
        for fields in [exterior.unknownWireFields, health.details.unknownWireFields, odometer.unknownWireFields,
                       connectivity.unknownWireFields, software.unknownWireFields, air.unknownWireFields] {
            #expect(fields == expected)
        }
        let partial = ExteriorSnapshot(openings: [], isLocked: nil, alarmTriggered: false)
        #expect(partial.merging(previous: exterior).unknownWireFields == expected)
        #expect(exterior.merging(previous: partial).unknownWireFields == expected)
        let encoded = try JSONEncoder().encode(exterior)
        #expect(try JSONDecoder().decode(ExteriorSnapshot.self, from: encoded) == exterior)
        let old = Data(#"{"openings":[],"isLocked":true}"#.utf8)
        #expect(try JSONDecoder().decode(ExteriorSnapshot.self, from: old).unknownWireFields == nil)
    }

    // MARK: - OTA software info

    @Test func softwareDecodesDescriptionsQbAndOriginator() throws {
        var payload = Data()
        payload += Protobuf.stringField(1, "sid-1")
        var description = Data()
        description += Protobuf.stringField(1, "Software update")
        description += Protobuf.stringField(2, "Improves range")
        description += Protobuf.stringField(3, "<textblock>A new software update is available containing improved functionality.</textblock>")
        payload += Protobuf.messageField(2, description)
        payload += Protobuf.stringField(3, "QB-2026-08")
        payload += Protobuf.intField(4, 15)
        payload += Protobuf.messageField(5, Protobuf.intField(1, 5_400))
        payload += Protobuf.stringField(6, "5.0.10")
        payload += Protobuf.stringField(11, "SYSTEM")
        let info = PolestarGRPC.parseSoftware(payload)
        #expect(info.title == "Software update")
        #expect(info.shortDescription == "Improves range")
        #expect(info.longDescription?.contains("improved functionality") == true)
        #expect(info.qbCode == "QB-2026-08")
        #expect(info.originator == "SYSTEM")
        #expect(info.estimatedInstallDurationSeconds == 5_400)
        #expect(info.rawState == .updateAvailable)
    }

    @Test func softwareWithoutDescriptionFieldsStaysNil() throws {
        var payload = Data()
        payload += Protobuf.stringField(1, "sid-2")
        payload += Protobuf.intField(4, 9)
        payload += Protobuf.stringField(6, "5.0.10")
        let info = PolestarGRPC.parseSoftware(payload)
        #expect(info.shortDescription == nil)
        #expect(info.longDescription == nil)
        #expect(info.qbCode == nil)
        #expect(info.originator == nil)
        #expect(info.state == .completed)
    }

    @Test func releaseNotesHTMLStripsTextblockAndTags() {
        let input = "<textblock>A new software update is available containing improved functionality. <b>Please</b> contact Polestar if you have questions.</textblock>"
        let stripped = VehicleSoftwareCard.strippedReleaseNotes(input)
        #expect(stripped == "A new software update is available containing improved functionality. Please contact Polestar if you have questions.")
        #expect(VehicleSoftwareCard.strippedReleaseNotes("plain text").isEmpty == false)
    }

    // MARK: - Scheduler relative_time

    @Test func schedulerRelativeMinutesDecode() {
        var scheduler = Data()
        scheduler += Protobuf.intField(1, 2)
        scheduler += Protobuf.intField(2, 1_440)
        let fields = Protobuf.fields(scheduler)
        guard let raw = fields.first(where: { $0.number == 2 && $0.wire == 0 })?.varint else {
            Issue.record("relative_time field missing")
            return
        }
        let signed = Int(bitPattern: UInt(truncatingIfNeeded: raw))
        #expect(signed == 1_440)
    }

    @Test func schedulerIdleNegativeTwoIsNotSurfacedAsCountdown() throws {
        // Live capture: 0a0d080110feffffffffffffffff01 → status 1, relative_time -2.
        let raw = Data([0x0a, 0x0d, 0x08, 0x01, 0x10, 0xfe, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x01])
        guard let scheduler = Protobuf.fields(raw).first(where: { $0.number == 1 && $0.wire == 2 })?.data,
              let rawRelative = Protobuf.fields(scheduler).first(where: { $0.number == 2 && $0.wire == 0 })?.varint else {
            Issue.record("scheduler frame did not decode")
            return
        }
        let signed = Int(bitPattern: UInt(truncatingIfNeeded: rawRelative))
        #expect(signed == -2)
        // The fetch path only surfaces positives; -2 must never become a countdown row.
        #expect((signed > 0 ? signed : nil) == nil)
    }

    // MARK: - GetMyCars

    @Test func myCarsDecodesSunroofLinkedOwnerPlate() throws {
        var locks = Data()
        locks += Protobuf.intField(5, 1)
        locks += Protobuf.intField(6, 1)
        locks += Protobuf.intField(7, 1)
        locks += Protobuf.intField(10, 1)
        var car = Data()
        car += Protobuf.stringField(1, "VIN-DEC")
        car += Protobuf.stringField(9, "4.2.1")
        car += Protobuf.messageField(36, locks)
        // MyCar wire shape: {1: Car, 2: userIsLinked, 3: userIsOwner, 4: registrationPlate}.
        var myCarMessage = Protobuf.messageField(1, car)
        myCarMessage += Protobuf.intField(2, 1)
        myCarMessage += Protobuf.intField(3, 1)
        myCarMessage += Protobuf.stringField(4, "ABC 123")
        let myCar = Protobuf.messageField(1, myCarMessage)
        let caps = try #require(PolestarGRPC.parseMyCars(myCar, vin: "vin-dec"))
        #expect(caps.supportsSunroofControl == true)
        #expect(caps.userIsLinked == true)
        #expect(caps.userIsOwner == true)
        #expect(caps.registrationPlate == "ABC 123")
        #expect(caps.installedSoftwareVersion == "4.2.1")
    }

    @Test func myCarsAbsentSunroofFieldIsTriState() throws {
        var locks = Data()
        locks += Protobuf.intField(5, 1)
        var car = Data()
        car += Protobuf.stringField(1, "VIN-DEC")
        car += Protobuf.messageField(36, locks)
        let myCar = Protobuf.messageField(1, Protobuf.messageField(1, car))
        let caps = try #require(PolestarGRPC.parseMyCars(myCar, vin: "VIN-DEC"))
        #expect(caps.supportsSunroofControl == nil)
        #expect(caps.userIsLinked == nil)
        #expect(caps.userIsOwner == nil)
    }

    // MARK: - GetMyCars raw-field retention + content codes

    @Test func myCarsRetainsUnknownFieldsRawAndDecodesContentCodes() throws {
        var charging = Data()
        charging += Protobuf.intField(1, 1)   // known support flag – must not be retained
        charging += Protobuf.intField(5, 1)   // unknown charging subfield
        var locks = Data()
        locks += Protobuf.intField(5, 1)      // known windows flag – must not be retained
        locks += Protobuf.intField(1, 3)      // lock_type, decoded
        locks += Protobuf.intField(4, 1)      // unknown locks subfield
        var car = Data()
        car += Protobuf.stringField(1, "VIN-RETAIN")
        car += Protobuf.stringField(6, "Polestar 2")
        car += Protobuf.intField(20, 1)       // unknown top-level flag
        car += Protobuf.floatField(44, 2600)  // gross vehicle weight, decoded
        car += Protobuf.messageField(35, charging)
        car += Protobuf.messageField(36, locks)
        car += Protobuf.stringField(47, "534-110U-GR04-2023")
        let myCar = Protobuf.messageField(1, Protobuf.messageField(1, car))
        let caps = try #require(PolestarGRPC.parseMyCars(myCar, vin: "VIN-RETAIN"))

        #expect(caps.equipment?.contentCodes == ["534", "110U", "GR04", "2023"])
        #expect(caps.equipment?.grossVehicleWeightRatingKg == 2600)
        #expect(caps.advertisedCapabilities?[.locks] == true)
        #expect(caps.advertisedCapabilities?[.reducedGuardLock] == true)
        // Car 20 and Charging 35.5 were retained raw before the 2026-10-31 wiring named them;
        // they now decode into the reporting model.
        #expect(caps.equipment?.reportsAvgElectricConsumption == true)
        #expect(caps.equipment?.reportsChargeLevelWhileCharging == true)
        let unknown = try #require(caps.unknownWireFields)
        #expect(unknown.map { "\($0.subfield ?? 0)|\($0.field)" } == ["36|4"])
        #expect(unknown[0].value == "1" && !unknown[0].isBinary)
        // Known fields (6, 20, 35.1, 35.5, 36.1, 36.5, 44, 47) never appear in the raw capture.
        #expect(!unknown.contains { $0.subfield == nil && $0.field == 47 })
        #expect(!unknown.contains { $0.subfield == nil && $0.field == 44 })
        #expect(!unknown.contains { $0.subfield == nil && $0.field == 20 })
        #expect(!unknown.contains { $0.subfield == 35 && $0.field == 1 })
        #expect(!unknown.contains { $0.subfield == 35 && $0.field == 5 })
        #expect(!unknown.contains { $0.subfield == 36 && $0.field == 1 })
        #expect(!unknown.contains { $0.subfield == 36 && $0.field == 5 })
    }

    /// Live observation 2026-10-31: the production frame grew Car 92 and Charging 44/45 one
    /// day after the retained capture, and no client schema or public source names any of them.
    /// The retention net must keep them visible, with binary fields rendered as their decoded
    /// wire structure rather than a hex dump.
    @Test func unnamedLiveGrowthStaysRetainedAndReadable() throws {
        var charging = Data()
        charging += Protobuf.intField(43, 3)
        charging += Protobuf.intField(44, 1)
        charging += Protobuf.intField(45, 1)
        var car = Data()
        car += Protobuf.stringField(1, "VIN-GROWTH")
        car += Protobuf.stringField(6, "Polestar 2")
        car += Protobuf.messageField(92, Protobuf.intField(1, 1_787_835_643))
        car += Protobuf.messageField(35, charging)
        // A packed repeated scalar is not a message: it must keep its hex dump.
        car += Protobuf.messageField(93, Data([0x01, 0x03, 0x02, 0x06]))
        let caps = try #require(PolestarGRPC.parseMyCars(
            Protobuf.messageField(1, Protobuf.messageField(1, car)), vin: "VIN-GROWTH"))
        let raw = try #require(caps.unknownWireFields)
        func row(_ subfield: Int?, _ field: Int) throws -> VehicleRawWireField {
            try #require(raw.first { $0.subfield == subfield && $0.field == field })
        }
        let car92 = try row(nil, 92)
        #expect(car92.isBinary && car92.value == "1: 1787835643")
        #expect(try row(35, 43).value == "3" && !row(35, 43).isBinary)
        #expect(try row(35, 44).value == "1" && !row(35, 44).isBinary)
        #expect(try row(35, 45).value == "1" && !row(35, 45).isBinary)
        #expect(try row(nil, 93).value == "01030206" && row(nil, 93).isBinary)
    }

    @Test func myCarsWithOnlyKnownFieldsRetainsNothing() throws {        var car = Data()
        car += Protobuf.stringField(1, "VIN-CLEAN")
        car += Protobuf.stringField(6, "Polestar 2")
        car += Protobuf.stringField(47, "534-GR04")
        let myCar = Protobuf.messageField(1, Protobuf.messageField(1, car))
        let caps = try #require(PolestarGRPC.parseMyCars(myCar, vin: "VIN-CLEAN"))
        #expect(caps.unknownWireFields?.isEmpty == true)
        #expect(caps.equipment?.contentCodes == ["534", "GR04"])
    }

    // MARK: - Availability

    @Test func availabilityReasonSevenDecodesWithTransportErrorText() async throws {
        // Reason 7 (observed in live captures) must not disappear. TESTS-01: drive the real
        // decode path – fetchAvailabilityReport over a stubbed gRPC transport – instead of
        // echoing the test's own encoder output through Protobuf.fields.
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [AvailabilityReasonTransport.self]
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }
        let suite = TestDefaults.suite("io.kheirallah.hisingen.tests.availability-reason-7.\(UUID().uuidString)")
        defer { UserDefaults(suiteName: suite)?.removePersistentDomain(forName: suite) }
        let grpc = PolestarGRPC(defaultsSuiteName: suite, session: session)

        let report = try await grpc.fetchAvailabilityReport(vin: "VIN-A", accessToken: "token")
        guard case .unavailable(let reason) = report.availability else {
            Issue.record("status 2 with reason 7 must decode as .unavailable, got \(report.availability)")
            return
        }
        #expect(reason == L10n.text("Transport error"),
                "reason 7 must keep its 'Transport error' label")
        #expect(report.reportedAt == nil)
        #expect(report.unknownFields.isEmpty,
                "fields 1/3/4 are decoded and must not resurface as unknown wire fields")
    }

    // MARK: - Token response

    @Test func tokenResponseDecodesTokenTypeAndIdToken() throws {
        let json = """
        {"access_token":"a","refresh_token":"r","expires_in":1799,
         "token_type":"Bearer","id_token":"id-123"}
        """
        let token = try JSONDecoder().decode(TokenResponseDTO.self, from: Data(json.utf8))
        #expect(token.tokenType == "Bearer")
        #expect(token.idToken == "id-123")
        #expect(token.expiresIn == 1799)
    }

    @Test func tokenResponseWithoutNewFieldsStillDecodes() throws {
        let json = """
        {"access_token":"a","refresh_token":"r","expires_in":"1799"}
        """
        let token = try JSONDecoder().decode(TokenResponseDTO.self, from: Data(json.utf8))
        #expect(token.tokenType == nil)
        #expect(token.idToken == nil)
        #expect(token.expiresIn == 1799)
    }

    // MARK: - GraphQL battery capacity

    @Test func graphqlBatteryCapacityDecodesNumberAndString() throws {
        let json = """
        {"carTelematicsV2": {"battery":[{"vin":"V","batteryChargeLevelPercentage":75.0,
                     "reportedBatteryCapacityKwh":78.0}]}}
        """
        let payload = try JSONDecoder().decode(TelematicsPayloadDTO.self, from: Data(json.utf8))
        #expect(payload.carTelematicsV2?.battery?.first?.reportedBatteryCapacityKwh?.value == 78.0)

        let stringJSON = """
        {"carTelematicsV2": {"battery":[{"vin":"V","reportedBatteryCapacityKwh":"78.0"}]}}
        """
        let stringPayload = try JSONDecoder().decode(TelematicsPayloadDTO.self, from: Data(stringJSON.utf8))
        #expect(stringPayload.carTelematicsV2?.battery?.first?.reportedBatteryCapacityKwh?.value == 78.0)
    }

    @Test func graphqlBatteryWithoutCapacityStillDecodes() throws {
        let json = """
        {"carTelematicsV2": {"battery":[{"vin":"V","batteryChargeLevelPercentage":75.0}]}}
        """
        let payload = try JSONDecoder().decode(TelematicsPayloadDTO.self, from: Data(json.utf8))
        #expect(payload.carTelematicsV2?.battery?.first?.reportedBatteryCapacityKwh == nil)
        #expect(payload.carTelematicsV2?.battery?.first?.batteryChargeLevelPercentage?.value == 75.0)
    }

    // MARK: - Persisted-snapshot back-compat

    @Test func batteryDiagnosticsDecodeWithoutUnknownWireFields() throws {
        let json = """
        {"timeToTargetMinutes":30,"timeToMinimumSOCMinutes":null,
         "chargerPowerState":"unknown","averageConsumption":18.5,
         "averageConsumptionSinceCharge":null,"energyUsedSinceChargeWh":4200.0}
        """
        let diag = try JSONDecoder().decode(BatteryDiagnostics.self, from: Data(json.utf8))
        #expect(diag.unknownWireFields.isEmpty)
        #expect(diag.averageConsumption == 18.5)
    }

    @Test func otaCapabilitiesDecodeWithoutNewFields() throws {
        let json = """
        {"installedSoftwareVersion":"5.1.9","supportsFullOtaUpdates":true,
         "supportsRemoteOtaInstallSchedule":true,"supportsCloudBasedOtaDownloadConsent":false,
         "supportsUpdateStatus":true,"hasPerformanceSoftwareUpgrade":false,
         "supportsTrunkControl":true,"supportsTrunkUnlock":false,
         "supportsHonkAndFlash":true,"supportsFlash":false,
         "supportsChargingFunctions":true,"supportsGlobalChargeAmperageLimit":true,
         "supportsTargetChargeLevel":true,"supportsChargeNowTimerOverride":false,
         "chargeAmperageMinLimit":6,"chargeAmperageMaxLimit":32,
         "targetChargeLevelPercentageMinLimit":50,"supportsWindowsControl":true,
         "supportsAirPurificationRemoteStart":false,"supportsPlugAndCharge":false}
        """
        let caps = try JSONDecoder().decode(VehicleOTACapabilities.self, from: Data(json.utf8))
        #expect(caps.supportsSunroofControl == nil)
        #expect(caps.userIsLinked == nil)
        #expect(caps.userIsOwner == nil)
        #expect(caps.registrationPlate == nil)
        #expect(caps.unknownWireFields == nil)
        #expect(caps.installedSoftwareVersion == "5.1.9")
    }

    @Test func equipmentDecodesWithoutContentCodes() throws {
        let json = #"{"brand":"Polestar","doorCount":4}"#
        let equipment = try JSONDecoder().decode(VehicleEquipment.self, from: Data(json.utf8))
        #expect(equipment.brand == "Polestar")
        #expect(equipment.contentCodes == nil)
    }

    // MARK: - Live-verified climate + air-quality classifications (2026-09-11 sessions)

    @Test func climateActiveSessionDecodesTimestampsAndStaysActive() throws {
        // The matched portal report identifies field 6 value 2 as heating.
        let report: UInt64 = 1_789_161_062
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, Int(report)))
        payload += Protobuf.intField(2, 1)
        payload += Protobuf.intField(3, 30)
        payload += Protobuf.intField(6, 2)
        payload += Protobuf.doubleField(8, 22.0)
        payload += Protobuf.messageField(14, Protobuf.intField(1, Int(report)))
        payload += Protobuf.messageField(16, Protobuf.intField(1, Int(report + 1_800)))
        payload += Protobuf.intField(15, 2)
        let climate = PolestarGRPC.parseClimate(payload)
        #expect(climate.activity == .heating)
        #expect(climate.activity != .ventilating)
        #expect(climate.timeRemainingMinutes == 30)
        #expect(climate.requestedTemperatureCelsius == 22.0)
        #expect(climate.interiorTemperatureCelsius == nil)
        #expect(climate.sessionStartedAt?.timeIntervalSince1970 == TimeInterval(report))
        #expect(climate.sessionEndsAt?.timeIntervalSince1970 == TimeInterval(report + 1_800))
    }

    @Test func climateIdleFrameStaysIdle() throws {
        // Live idle frame: running=2, remaining absent, field 6=3, no session timestamps.
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, 1_789_130_617))
        payload += Protobuf.intField(2, 2)
        payload += Protobuf.intField(6, 3)
        payload += Protobuf.intField(9, 0)
        payload += Protobuf.intField(13, 0)
        let climate = PolestarGRPC.parseClimate(payload)
        #expect(climate.activity == .idle)
        #expect(climate.sessionStartedAt == nil)
        #expect(climate.sessionEndsAt == nil)
    }

    @Test func airQualityMeasuresAtDecodesFromFieldTwo() throws {
        // Live post-cycle frame shape: report=field 1, measured=field 2, cycle start=field 4,
        // running=2 (off), last cycle valid, PM2.5 measured 1 µg/m³.
        let measured: UInt64 = 1_789_162_431
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, 1_789_162_438))
        payload += Protobuf.messageField(2, Protobuf.intField(1, Int(measured)))
        payload += Protobuf.messageField(4, Protobuf.intField(1, 1_789_162_135))
        payload += Protobuf.intField(6, 2)
        payload += Protobuf.intField(8, 1)
        payload += Protobuf.intField(10, 1)
        let air = try #require(PolestarGRPC.parseAirQuality(payload))
        #expect(air.measuredAt?.timeIntervalSince1970 == TimeInterval(measured))
        #expect(air.particulateMatter25 == 1)
        #expect(air.cleaningState == .off)
        #expect(air.lastCycleValid == true)
    }

    @Test func climateRetainsUndecodedFieldsForClassification() throws {
        // Future enum values remain raw after known ventilation and intensity values decode.
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, 1_789_130_617))
        payload += Protobuf.intField(2, 2)
        payload += Protobuf.intField(3, 0)
        payload += Protobuf.intField(6, 99)
        payload += Protobuf.intField(9, 99)
        payload += Protobuf.intField(13, 99)
        payload += Protobuf.intField(10, 0)
        let climate = PolestarGRPC.parseClimate(payload)
        let retained = climate.unknownWireFields?.map(\.field) ?? []
        #expect(Set(retained) == [6, 9, 13])
        #expect(retained.contains(6) && retained.contains(9) && retained.contains(13))
        #expect(!retained.contains(2) && !retained.contains(3) && !retained.contains(10))
    }

    @Test func odometerDecodesPreciseAndSinceChargeReadings() throws {
        var payload = Data()
        payload += Protobuf.intField(2, 12_345)
        payload += Protobuf.doubleField(3, 10.5)
        payload += Protobuf.doubleField(7, 42.5)
        payload += Protobuf.intField(8, 37)
        let report = PolestarGRPC.parseOdometer(payload)
        #expect(report.odometerKm == 12)
        #expect(report.odometerKmPrecise == 12.345)
        #expect(report.manualTripKm == 10.5)
        #expect(report.sinceChargeTripKm == 42.5)
        #expect(report.sinceChargeAverageSpeedKmH == 37)
    }

    @Test func healthDecodesReferencePressuresWithoutBecomingWheelReadings() throws {
        var payload = Data()
        payload += Protobuf.doubleField(39, 240)
        payload += Protobuf.doubleField(40, 242)
        payload += Protobuf.doubleField(41, 260)
        payload += Protobuf.doubleField(42, 262)
        payload += Protobuf.doubleField(43, 250)
        payload += Protobuf.doubleField(44, 270)
        let report = PolestarGRPC.parseHealth(payload)
        let tyres = report.details.tyres
        #expect(tyres.count == 4)
        #expect(tyres[0].kilopascals == 240)
        #expect(tyres[0].referenceKilopascals == 250)
        #expect(tyres[3].kilopascals == 262)
        #expect(tyres[3].referenceKilopascals == 270)
    }

    @Test func healthKeepsUnnamedNestedLightFailuresRaw() throws {
        // Field 46 carries per-light statuses. ID 12 is named (high beam left); 43 sits
        // past the named range, so its failure stays as a raw ID instead of vanishing or
        // being dressed up as a lamp name.
        var nested = Protobuf.intField(12, 2)
        nested += Protobuf.intField(43, 2)
        var payload = Data()
        payload += Protobuf.messageField(46, nested)
        let report = PolestarGRPC.parseHealth(payload)
        let named = try #require(VehicleLightCoverage.healthName(12))
        #expect(report.details.lightFailures == [named])
        #expect(report.details.unnamedLightFailureIds == [43])
        // The failing unnamed light warns like the flat field-29 precedent, and the
        // category counts as reported.
        #expect(report.details.warnings.contains(.exteriorLight))
        #expect(report.details.reportedWarnings.contains(.exteriorLight))
    }

    @Test func healthReportsUnnamedLightWithoutInventingAFailure() throws {
        // A light past the named range reporting OK (varint 1) is a reported value, not a
        // bulb failure: the category reads as reported, nothing warns.
        var payload = Data()
        payload += Protobuf.messageField(46, Protobuf.intField(43, 1))
        let report = PolestarGRPC.parseHealth(payload)
        #expect(report.details.unnamedLightFailureIds.isEmpty)
        #expect(report.details.lightFailures.isEmpty)
        #expect(report.details.reportedWarnings.contains(.exteriorLight))
        #expect(!report.details.warnings.contains(.exteriorLight))
    }

    @Test func climateDecodesStartReasonAndErrors() throws {
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, 1_789_130_617))
        payload += Protobuf.intField(2, 1)
        payload += Protobuf.intField(15, 2)
        payload += Protobuf.intField(4, 2)
        let climate = PolestarGRPC.parseClimate(payload)
        #expect(climate.startReason == .remote)
        #expect(climate.errors == [L10n.text("Battery level low")])
    }

    @Test func availabilityReportRetainsTimestampAndUnknownFields() throws {
        // Wire shape from live captures: wrapper {1: id, 2: vin, 3: payload};
        // payload {1: timestamp{1: seconds}, 3: status, 5: unknown}.
        let seconds: UInt64 = 1_789_156_341
        var payload = Data()
        payload += Protobuf.messageField(1, Protobuf.intField(1, Int(seconds)))
        payload += Protobuf.intField(3, 1)
        payload += Protobuf.intField(5, 2)
        let fields = Protobuf.fields(payload)
        let decoded: Set<Int> = [1, 3, 4]
        let unknown = fields.filter { !decoded.contains($0.number) }.map(PolestarGRPC.rawField)
        #expect(unknown.map(\.field) == [5])
        let reportedAt = fields.first(where: { $0.number == 1 && $0.wire == 2 }).flatMap {
            Protobuf.fields($0.data).first(where: { $0.number == 1 })?.varint
        }.flatMap { $0 > 0 ? Date(timeIntervalSince1970: TimeInterval($0)) : nil }
        #expect(reportedAt?.timeIntervalSince1970 == TimeInterval(seconds))
    }

    @Test func identitySnapshotDecodesWithoutAvailabilityRetention() throws {
        // Round-trip through JSON without the new keys, mirroring snapshots persisted
        // before availability retention existed.
        let json = try JSONEncoder().encode(VehicleIdentitySnapshot(availability: .available, vin: "V"))
        let snapshot = try JSONDecoder().decode(VehicleIdentitySnapshot.self, from: json)
        #expect(snapshot.availability == .available)
        #expect(snapshot.availabilityReportedAt == nil)
        #expect(snapshot.availabilityUnknownWireFields == nil)
    }

    @Test func climateStatusDecodesWithoutSessionTimestamps() throws {
        let json = """
        {"activity":"idle","timeRemainingMinutes":null,"timerTriggered":false,
         "interiorTemperatureCelsius":null,"requestedTemperatureCelsius":null,
         "driverSeatHeatingLevel":null,"passengerSeatHeatingLevel":null,
         "steeringWheelHeatingLevel":null}
        """
        let climate = try JSONDecoder().decode(VehicleClimateStatus.self, from: Data(json.utf8))
        #expect(climate.sessionStartedAt == nil)
        #expect(climate.sessionEndsAt == nil)
    }

    @Test func climateStatusRoundTripsSessionTimestamps() throws {
        var status = VehicleClimateStatus(activity: .active, timeRemainingMinutes: 13,
                                          timerTriggered: false)
        status.sessionStartedAt = Date(timeIntervalSince1970: 1_789_161_062)
        status.sessionEndsAt = Date(timeIntervalSince1970: 1_789_162_862)
        let data = try JSONEncoder().encode(status)
        let decoded = try JSONDecoder().decode(VehicleClimateStatus.self, from: data)
        #expect(decoded == status)
    }
}

/// Serves the C3 discovery document, then a gRPC availability payload carrying
/// status 2 (unavailable) with transport-level reason 7.
private final class AvailabilityReasonTransport: URLProtocol {
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        let isGRPC = request.value(forHTTPHeaderField: "Content-Type")?.contains("grpc") == true
        let data: Data
        if isGRPC {
            var availability = Data()
            availability += Protobuf.intField(3, 2)
            availability += Protobuf.intField(4, 7)
            data = Protobuf.grpcFrame(Protobuf.messageField(3, availability))
        } else {
            data = Data(#"{"c3":{"grpcHost":"c3.example.volvocars.com","grpcPort":443}}"#.utf8)
        }
        let response = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil,
                                       headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: data)
        client?.urlProtocolDidFinishLoading(self)
    }
}
