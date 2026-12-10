import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Surfacing gates for the raw-output coverage review: pending charge settings, setting
/// source, climate start reason, ventilation, sub-kilometre odometer, per-domain ingest
/// freshness, availability check-in, and the already-shipped arrival/digital-key rows.
/// Every endpoint payload is inline so a fixture edit in the main portal suite cannot
/// silently move these assertions.
@Suite(.serialized)
@MainActor
struct PolestarPortalCoverageSurfacingTests {

    // MARK: - Inline portal payloads

    private func json(_ string: String) -> Data { Data(string.utf8) }

    private func timestamp(_ seconds: Int) -> String {
        """
        {"seconds": "\(seconds)", "nanos": 0}
        """
    }

    private let vin = "YSMTEST0000000001"

    private func endpointPayloads(
        targetSocSource: String = "RCS",
        startReason: String = "START_REASON_REMOTE",
        pendingTarget: Int? = 85,
        pendingAmps: Int? = 20
    ) -> [String: (Int, Data)] {
        var payload: [String: (Int, Data)] = [:]

        payload["/telemetry/battery"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "batteryChargeLevelPercentage": 78.5,
         "chargingStatusV2": "CHARGING_STATUS_V2_CHARGING",
         "estimatedChargingTimeToFullMinutes": 35,
         "metaReceivedAt": "2024-05-21T14:01:40Z"}
        """))

        payload["/telemetry/exterior"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_090)),
         "centralLock": "CENTRAL_LOCK_STATUS_LOCKED",
         "metaReceivedAt": "2024-05-21T14:01:40Z"}
        """))

        payload["/telemetry/health"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_080)),
         "metaReceivedAt": "2024-05-21T14:01:40Z"}
        """))

        payload["/telemetry/availability"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_000)),
         "availabilityStatus": "AVAILABLE", "usageMode": "INACTIVE",
         "metaReceivedAt": "2024-05-21T14:00:30Z"}
        """))

        payload["/telemetry/odometer"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_080)),
         "odometerMeters": 42150800, "tripMeterManualKm": 128.4,
         "metaReceivedAt": "2024-05-21T14:01:20Z"}
        """))

        payload["/telemetry/location"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_299_570)),
         "coordinate": {"latitude": 57.708870, "longitude": 11.938900},
         "metaReceivedAt": "2024-05-21T14:01:20Z"}
        """))

        payload["/telemetry/parking-climatization"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "runningStatus": "RUNNING_STATUS_ON",
         "ventilation": "VENTILATION_HEATING",
         "runtimeLeftMinutes": 18,
         "startReason": "\(startReason)",
         "metaReceivedAt": "2024-05-21T14:41:40Z"}
        """))

        payload["/telemetry/pre-cleaning"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_299_000)),
         "runningStatus": "RUNNING_STATUS_OFF",
         "metaReceivedAt": "2024-05-21T14:01:20Z"}
        """))

        let pendingTargetField = pendingTarget.map {
            """
            , "pendingTargetSoc": {"batteryChargeTargetLevel": \($0), "source": "RCS"}
            """
        } ?? ""
        payload["/charging/target-soc"] = (200, json("""
        {"vin": "\(vin)",
         "targetSoc": {"batteryChargeTargetLevel": 80, "source": "\(targetSocSource)"}\(pendingTargetField),
         "metaReceivedAt": "2024-05-21T14:01:35Z"}
        """))

        let pendingAmpField = pendingAmps.map {
            """
            , "pendingAmpLimit": {"ampLimit": \($0), "source": "RCS"}
            """
        } ?? ""
        payload["/charging/amp-limit"] = (200, json("""
        {"vin": "\(vin)",
         "ampLimit": {"ampLimit": 16, "source": "\(targetSocSource)"}\(pendingAmpField),
         "metaReceivedAt": "2024-05-21T14:01:35Z"}
        """))

        payload["/charging/charge-locations"] = (200, json("""
        {"vin": "\(vin)", "utc0": false,
         "chargeLocations": [{"locationId": "loc-home-01", "locationAlias": "Home Garage",
                              "ampLimit": 16, "minimumSoc": 40,
                              "isOptimizedChargingEnabled": true}]}
        """))

        payload["/charging/global-charge-timer"] = (200, json("""
        {"vin": "\(vin)", "utc0": false}
        """))

        payload["/charging/parking-climate-timer"] = (200, json("""
        {"vin": "\(vin)", "utc0": false, "parkingClimateTimers": []}
        """))

        payload["/charging/charge-now"] = (200, json("""
        {"vin": "\(vin)", "syncedOverrideChargeTimer": {"override": false},
         "metaReceivedAt": "2024-05-21T14:01:35Z"}
        """))

        return payload
    }

    /// Fetches one full portal state against the stubbed transport.
    private func fetchState() async throws -> VehicleState {
        try await fetchState(payloads: endpointPayloads())
    }

    private func fetchState(
        payloads: [String: (Int, Data)]
    ) async throws -> VehicleState {
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [CoverageSurfacingTransport.self]
        let session = URLSession(configuration: config)

        let date = Date(timeIntervalSince1970: 1_716_300_100)
        let api = PolestarDataPortalAPI(preferences: .shared, now: { date })
        await api.setSessionForTesting(session)
        await api.configure(clientID: "client-id", clientSecret: "client-secret")
        await api.setAccessTokenForTesting("test-token", expiry: date.addingTimeInterval(3_600))
        // The quota counter backs onto process-global defaults when no store is injected, so
        // every portal test run all day shares one number. Past a few thousand calls the
        // refresh plan starts rotating endpoints out and this suite fails on whichever
        // domain the hour puts last. A private always-fresh store keeps the plan at full
        // breadth and keeps this suite's calls off the shared counter.
        let quotaBox = QuotaBox()
        PolestarDataPortalAPI.quotaStateStore = QuotaStateStore(
            get: { quotaBox.value },
            set: { count, date in quotaBox.value = (count, date) })
        defer { PolestarDataPortalAPI.quotaStateStore = nil }

        CoverageSurfacingTransport.requestHandler = { request in
            let path = request.url?.path ?? ""
            for (fragment, response) in payloads where path.contains(fragment) {
                return response
            }
            return (404, Data())
        }

        return try await api.fetchVehicleState(
            vin: vin,
            features: FeatureSelection(enabled: Set(AppFeature.allCases))
        )
    }

    // MARK: - G1 pending charge settings

    @Test
    func pendingChargeSettingsSurfaceAsUnapplied() async throws {
        let state = try await fetchState()
        let diagnostics = try #require(state.energy.diagnostics)
        #expect(diagnostics.pendingTargetPercentage == 85)
        #expect(diagnostics.pendingLimitAmps == 20)
        // Synced values stay untouched by the pending copies.
        #expect(state.energy.targetPercentage == 80)
        #expect(state.energy.currentLimitAmps == 16)
        // Differing pending values read as unapplied.
        #expect(diagnostics.unappliedTargetPercentage(current: state.energy.targetPercentage) == 85)
        #expect(diagnostics.unappliedLimitAmps(current: state.energy.currentLimitAmps) == 20)
        // The wire keeps a pending copy even after the car applies it; equality reads as applied.
        #expect(diagnostics.unappliedTargetPercentage(current: 85) == nil)
        #expect(diagnostics.unappliedLimitAmps(current: 20) == nil)
        #expect(diagnostics.unappliedTargetPercentage(current: Int?.none) == 85)
    }

    // MARK: - G2 setting source

    @Test
    func chargingSettingSourceIsRetainedAndLabelled() async throws {
        let state = try await fetchState()
        let diagnostics = try #require(state.energy.diagnostics)
        #expect(diagnostics.targetSource == "RCS")
        #expect(diagnostics.limitSource == "RCS")

        // Verified vocabulary gets labels; unknown tokens render raw; silence stays silent.
        #expect(VehicleChargingCard.chargingSourceSuffix("RCS") == L10n.text("Set remotely"))
        #expect(VehicleChargingCard.chargingSourceSuffix("app") == L10n.text("Set from app"))
        #expect(VehicleChargingCard.chargingSourceSuffix("FUTURE_SOURCE") == "FUTURE_SOURCE")
        #expect(VehicleChargingCard.chargingSourceSuffix(nil) == nil)

        let carSource = try await fetchState(payloads: endpointPayloads(targetSocSource: "APP"))
        #expect(carSource.energy.diagnostics?.targetSource == "APP")
    }

    // MARK: - G9 charge-target mode + the time it was set

    @Test
    func chargeTargetModeAndSetTimeReachTheSnapshot() async throws {
        var payloads = endpointPayloads(pendingTarget: nil, pendingAmps: nil)
        payloads["/charging/target-soc"] = (200, json("""
        {"vin": "\(vin)",
         "targetSoc": {"batteryChargeTargetLevel": 80, "chargeTargetLevelSettingType": "DAILY",
                       "updatedAt": "2024-05-21T13:58:20Z", "source": "RCS"},
         "metaReceivedAt": "2024-05-21T14:01:35Z"}
        """))
        let state = try await fetchState(payloads: payloads)
        #expect(state.energy.targetPercentage == 80)
        #expect(state.energy.chargeTargetSettingMode == .daily)
        // The mode's own `updatedAt` is the time the target was set, and it fills the slot
        // the shared "Last changed" note reads, which the portal path never filled before.
        #expect(state.energy.targetPercentageReportedAt == Date(timeIntervalSince1970: 1_716_299_900))

        // A token outside the vocabulary shows nothing new; the value itself still arrives.
        payloads["/charging/target-soc"] = (200, json("""
        {"vin": "\(vin)",
         "targetSoc": {"batteryChargeTargetLevel": 80, "chargeTargetLevelSettingType": "FUTURE_MODE"},
         "metaReceivedAt": "2024-05-21T14:01:35Z"}
        """))
        let unknown = try await fetchState(payloads: payloads)
        #expect(unknown.energy.targetPercentage == 80)
        #expect(unknown.energy.chargeTargetSettingMode == nil)
        #expect(unknown.energy.targetPercentageReportedAt == nil)

        // The short labels the charging card writes beside the target.
        #expect(ChargeTargetSettingMode.daily.displayName == L10n.text("Daily"))
        #expect(ChargeTargetSettingMode.longTrip.displayName == L10n.text("Long trip"))
        #expect(ChargeTargetSettingMode.custom.displayName == L10n.text("Custom"))
        #expect(ChargeTargetSettingMode(wireToken: "daily") == .daily)
        #expect(ChargeTargetSettingMode(wireToken: nil) == nil)

        // The shared note: a setting over a month old names its date on every surface that
        // shows the value; a fresh one, or none reported, says nothing.
        let now = Date(timeIntervalSince1970: 1_770_000_000)
        let stale = now.addingTimeInterval(-31 * 86_400)
        #expect(VehicleChargingCard.staleSettingNote(reportedAt: stale, now: now)
            == L10n.format("Last changed %@", Format.dateFormatter.string(from: stale)))
        #expect(VehicleChargingCard.staleSettingNote(reportedAt: now.addingTimeInterval(-29 * 86_400), now: now) == nil)
        #expect(VehicleChargingCard.staleSettingNote(reportedAt: nil, now: now) == nil)

        // The steppers' note: a queued change and the top of the range keep their place,
        // and the stale date shows only when they do not.
        #expect(NowInstrument.limitControlNote(queued: 85, base: 80, upperBound: 100,
                changedAt: stale, format: { "\($0)%" }, now: now)
            == L10n.format("%@ queued · applies when the car wakes", "85%"))
        #expect(NowInstrument.limitControlNote(queued: nil, base: 100, upperBound: 100,
                changedAt: stale, format: { "\($0)%" }, now: now) == L10n.text("Maximum"))
        #expect(NowInstrument.limitControlNote(queued: nil, base: 80, upperBound: 100,
                changedAt: stale, format: { "\($0)%" }, now: now)
            == L10n.format("Last changed %@", Format.dateFormatter.string(from: stale)))
        #expect(NowInstrument.limitControlNote(queued: nil, base: 80, upperBound: 100,
                changedAt: now, format: { "\($0)%" }, now: now) == nil)
    }

    // MARK: - G10 amp-limit set time + discharge increase

    @Test
    func ampLimitSetTimeAndDischargeIncreaseReachTheSnapshot() async throws {
        var payloads = endpointPayloads(pendingTarget: nil, pendingAmps: nil)
        payloads["/charging/amp-limit"] = (200, json("""
        {"vin": "\(vin)",
         "ampLimit": {"ampLimit": 16, "source": "RCS", "updatedAt": "2024-05-21T12:03:20Z"},
         "metaReceivedAt": "2024-05-21T14:01:35Z"}
        """))
        payloads["/telemetry/battery"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "batteryChargeLevelPercentage": 78.5,
         "chargingStatusV2": "CHARGING_STATUS_V2_CHARGING",
         "dischargeInfo": {"energyAvailable": 6.5, "energyAvailableIncrease": 1.2, "powerLimit": 8},
         "metaReceivedAt": "2024-05-21T14:01:40Z"}
        """))
        let state = try await fetchState(payloads: payloads)
        // The synced amp limit's own `updatedAt` fills the slot the shared "Last changed"
        // note reads, the same way the target's did.
        #expect(state.energy.currentLimitReportedAt == Date(timeIntervalSince1970: 1_716_293_000))
        let diagnostics = try #require(state.energy.diagnostics)
        // Discharge energy and the conditioning increase both reach the diagnostics the
        // charging card reads; the increase was decoded but never copied before.
        #expect(diagnostics.energyAvailableKwh == 6.5)
        #expect(diagnostics.energyAvailableIncreaseKwh == 1.2)
        #expect(diagnostics.powerLimitKw == 8)
    }

    // MARK: - G11 main climate word + air-quality cycle markers + raw portal keys

    @Test
    func mainClimateWordAndAirQualityMarkersSurface() async throws {
        var payloads = endpointPayloads()
        payloads["/telemetry/parking-climatization"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "runningStatus": "RUNNING_STATUS_ON",
         "mainClimateRunningStatus": "MAIN_CLIMATE_RUNNING_STATUS_ON",
         "ventilation": "VENTILATION_HEATING",
         "runtimeLeftMinutes": 18,
         "startReason": "START_REASON_REMOTE",
         "metaReceivedAt": "2024-05-21T14:41:40Z"}
        """))
        payloads["/telemetry/pre-cleaning"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_299_000)),
         "runningStatus": "RUNNING_STATUS_OFF",
         "startedAt": \(timestamp(1_716_160_800)),
         "lastCycleCompleted": \(timestamp(1_716_169_200)),
         "futureField": "some-value",
         "futureNested": {"intensity": 2, "active": true},
         "emptyField": null,
         "metaReceivedAt": "2024-05-21T14:01:20Z"}
        """))
        let state = try await fetchState(payloads: payloads)
        // The main climate's own running word reaches the climate surface beside the
        // ventilation mode; the spec vocabulary renders as plain words.
        #expect(state.climateStatus?.mainClimateRunningStatus == "MAIN_CLIMATE_RUNNING_STATUS_ON")
        #expect(state.climateStatus?.mainClimateRunningName == L10n.text("On"))
        // The cycle markers the air-quality card reads: when the running cycle started
        // and when the previous one finished.
        let air = try #require(state.airQuality)
        #expect(air.startedAt?.timeIntervalSince1970 == 1_716_160_800)
        #expect(air.lastCycleCompleted?.timeIntervalSince1970 == 1_716_169_200)
        // A portal key this build does not decode stays visible raw; null carries no report.
        let raw = try #require(air.unknownPortalFields)
        let keys = raw.map(\.key)
        #expect(keys.contains("futureField"))
        #expect(raw.first { $0.key == "futureField" }?.value == "some-value")
        #expect(keys.contains("futureNested"))
        #expect(raw.first { $0.key == "futureNested" }?.value == "{\"active\": true, \"intensity\": 2}")
        #expect(!keys.contains("emptyField"))
        #expect(!keys.contains("vin") && !keys.contains("timestamp"))

        // The name helper: spec words map, unspecified and absent hide, an unknown token
        // renders cleaned-up instead of guessed.
        func mainName(_ token: String?) -> String? {
            VehicleClimateStatus(activity: .active, timeRemainingMinutes: nil,
                                 timerTriggered: false, mainClimateRunningStatus: token).mainClimateRunningName
        }
        #expect(mainName("MAIN_CLIMATE_RUNNING_STATUS_OFF") == L10n.text("Off"))
        #expect(mainName("MAIN_CLIMATE_RUNNING_STATUS_UNSPECIFIED") == nil)
        #expect(mainName(nil) == nil)
        #expect(mainName("MAIN_CLIMATE_RUNNING_STATUS_FUTURE") == "Future")
    }

    // MARK: - Climate state on the portal path

    @Test
    func pendingClimateReadsAsStarting() async throws {
        var payloads = endpointPayloads()
        payloads["/telemetry/parking-climatization"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "runningStatus": "RUNNING_STATUS_PENDING",
         "metaReceivedAt": "2024-05-21T14:41:40Z"}
        """))
        let state = try await fetchState(payloads: payloads)
        let climate = try #require(state.climateStatus)
        // The car accepted a start and the HVAC has not ramped. The Polestar ID path reports
        // the same moment as starting, and every surface treats it as a running session.
        #expect(climate.activity == .starting)
        #expect(climate.activity.isActiveSession)
    }

    @Test
    func batteryPreconditioningIsNotACabinClimateReading() async throws {
        var payloads = endpointPayloads()
        // This vehicle answers the climate read with a miss and reports a battery that is
        // preconditioning for a fast charge.
        payloads["/telemetry/parking-climatization"] = nil
        payloads["/telemetry/battery"] = preconditioningBattery
        let state = try await fetchState(payloads: payloads)
        // The battery keeps its own status and end time for the charging card.
        #expect(state.energy.diagnostics?.batteryPreconditioningStatus == "MANUAL_PRECONDITIONING_STATUS_ON")
        #expect(state.energy.diagnostics?.batteryPreconditioningEndsAt?.timeIntervalSince1970 == 1_716_330_600)
        // The cabin was not read, so no climate state is claimed for it.
        #expect(state.climateStatus == nil)
    }

    @Test
    func preconditioningWindowStaysOffTheCabinCycleRows() async throws {
        var payloads = endpointPayloads()
        payloads["/telemetry/parking-climatization"] = (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "runningStatus": "RUNNING_STATUS_OFF",
         "metaReceivedAt": "2024-05-21T14:41:40Z"}
        """))
        payloads["/telemetry/battery"] = preconditioningBattery
        let state = try await fetchState(payloads: payloads)
        let climate = try #require(state.climateStatus)
        #expect(climate.activity == .idle)
        // An idle cabin has no cycle, and the battery's window is not shown as the cabin's.
        #expect(climate.sessionStartedAt == nil)
        #expect(climate.sessionEndsAt == nil)
    }

    private var preconditioningBattery: (Int, Data) {
        (200, json("""
        {"vin": "\(vin)", "timestamp": \(timestamp(1_716_300_100)),
         "batteryChargeLevelPercentage": 78.5,
         "manualPreconditioning": {"preconditioningStatus": "MANUAL_PRECONDITIONING_STATUS_ON",
                                   "startedAt": \(timestamp(1_716_300_000)),
                                   "endingAt": \(timestamp(1_716_330_600))},
         "metaReceivedAt": "2024-05-21T14:01:40Z"}
        """))
    }

    // MARK: - G3 climate start reason

    @Test
    func climateStartReasonUsesTheSharedStartVocabulary() async throws {
        let state = try await fetchState()
        #expect(state.climateStatus?.startReason == .remote)
        #expect(state.climateStatus?.timerTriggered == false)

        // The wire vocabulary is shared with pre-cleaning; every token maps, unknown and
        // unspecified stay nil so "the car did not say" remains distinguishable.
        #expect(VehicleStartReason(wireToken: "START_REASON_TIMER") == .timer)
        #expect(VehicleStartReason(wireToken: "START_REASON_MANUALLY_FROM_CAR") == .manuallyFromCar)
        #expect(VehicleStartReason(wireToken: "START_REASON_KEEP_CLIMATE") == .keepClimate)
        #expect(VehicleStartReason(wireToken: "START_REASON_UNSPECIFIED") == nil)
        #expect(VehicleStartReason(wireToken: "START_REASON_SOMETHING_NEW") == nil)
        #expect(VehicleStartReason(wireToken: nil) == nil)

        let timerStarted = try await fetchState(payloads: endpointPayloads(startReason: "START_REASON_TIMER"))
        #expect(timerStarted.climateStatus?.startReason == .timer)
        #expect(timerStarted.climateStatus?.timerTriggered == true)
        #expect(timerStarted.climateStatus?.startReason?.displayName == L10n.text("Departure timer"))
    }

    // MARK: - G4 ventilation

    @Test
    func ventilationModeRendersFromTheSpecVocabulary() async throws {
        let state = try await fetchState()
        #expect(state.climateStatus?.ventilation == "VENTILATION_HEATING")
        #expect(state.climateStatus?.ventilationName == L10n.text("Heating"))

        func name(for token: String?) -> String? {
            VehicleClimateStatus(
                activity: .active, timeRemainingMinutes: nil, timerTriggered: false, ventilation: token
            ).ventilationName
        }
        #expect(name(for: "VENTILATION_COOLING") == L10n.text("Cooling"))
        #expect(name(for: "VENTILATION_NEUTRAL") == L10n.text("Neutral"))
        #expect(name(for: "VENTILATION_UNSPECIFIED") == nil)
        #expect(name(for: nil) == nil)
        // A token outside the known set renders cleaned-up, never as a guessed mode.
        #expect(name(for: "VENTILATION_FUTURE_MODE") == "Future Mode")
    }

    // MARK: - G5 odometer precision

    @Test
    func odometerMetresPreserveSubKilometrePrecision() async throws {
        let state = try await fetchState()
        // 42,150,800 m is 42,150.8 km; the rounded integer keeps its own slot.
        #expect(state.maintenance.odometerKm == 42151)
        #expect(state.maintenance.odometerKmPrecise == 42150.8)
        // Separator-agnostic: the formatter is locale-aware, this pins precision, not locale.
        #expect(Format.distance(km: 42150.8, decimals: 1, unit: .kilometers)
            .replacingOccurrences(of: ",", with: ".") == "42150.8 km")
    }

    // MARK: - G6 freshness + availability check-in

    @Test
    func perDomainFreshnessAndAvailabilityCheckInReachTheCards() async throws {
        let state = try await fetchState()
        // The availability frame carries its own reading row with the check-in time.
        #expect(state.freshness.readingDates[.availability] == Date(timeIntervalSince1970: 1_716_300_000))
        #expect(state.identity.availabilityReportedAt == Date(timeIntervalSince1970: 1_716_300_000))
        #expect(state.reportedDate(for: .availability) == state.identity.availabilityReportedAt)

        // Portal ingest times are retained per domain.
        let received = try #require(state.freshness.metaReceivedDates)
        #expect(received[.battery] == Date(timeIntervalSince1970: 1_716_300_100))
        #expect(received[.availability] == Date(timeIntervalSince1970: 1_716_300_030))

        // Sub-minute jitter stays hidden; a queued pipeline gap is named in whole minutes.
        #expect(InfoTabView.portalIngestLagMinutes(receivedAt: nil, reportedAt: Date()) == nil)
        #expect(InfoTabView.portalIngestLagMinutes(
            receivedAt: Date(timeIntervalSince1970: 1_716_300_090),
            reportedAt: Date(timeIntervalSince1970: 1_716_300_000)) == 1)
        #expect(InfoTabView.portalIngestLagMinutes(
            receivedAt: Date(timeIntervalSince1970: 1_716_300_050),
            reportedAt: Date(timeIntervalSince1970: 1_716_300_000)) == nil)
        #expect(InfoTabView.portalIngestLagMinutes(
            receivedAt: Date(timeIntervalSince1970: 1_716_300_100),
            reportedAt: Date(timeIntervalSince1970: 1_716_297_700)) == 40)
    }

    // MARK: - G7 digital key / NFC rows

    @Test
    func digitalKeyAndNfcStayNamedSpecRows() {
        let equipment = VehicleEquipment(
            digitalKey: "Polestar 2",
            nfcReader: "Door handle",
            compatiblePhones: ["iPhone 15"]
        )
        let titles = equipment.details.map(\.title)
        #expect(titles.contains("Digital Key Type"))
        #expect(titles.contains("NFC Reader Location"))
        #expect(titles.contains("Compatible Phones"))
        #expect(equipment.details.first { $0.title == "Digital Key Type" }?.value == "Polestar 2")
    }

    // MARK: - G8 queued backend changes + per-location schedules

    @Test
    func queuedLocationAndTimerChangesSurfaceAsPending() async throws {
        var payloads = endpointPayloads()
        payloads["/charging/charge-locations"] = (200, json("""
        {"vin": "\(vin)", "utc0": false,
         "chargeLocations": [{"locationId": "loc-home-01", "locationAlias": "Home Garage",
                              "ampLimit": 16, "minimumSoc": 40,
                              "isOptimizedChargingEnabled": true,
                              "chargeTimers": [{"id": "t1", "activated": true,
                                                "start": {"hour": 1, "minute": 0},
                                                "stop": {"hour": 5, "minute": 30},
                                                "activeDays": ["MONDAY"]}],
                              "departureTimes": [{"id": "d1", "activated": true,
                                                  "departureTime": {"hour": 7, "minute": 45},
                                                  "activeDays": ["MONDAY"]}]}],
         "pendingChargeLocations": [{"locationId": "loc-new", "locationAlias": "Work"}],
         "pendingDeleteChargeLocations": [{"locationId": "loc-old", "locationAlias": "Old"}]}
        """))
        payloads["/charging/global-charge-timer"] = (200, json("""
        {"vin": "\(vin)", "utc0": false,
         "globalChargeTimer": {"start": {"hour": 23, "minute": 0},
                               "stop": {"hour": 6, "minute": 0}, "activated": true},
         "pendingGlobalChargeTimer": {"start": {"hour": 22, "minute": 0},
                                      "stop": {"hour": 6, "minute": 0}, "activated": true}}
        """))
        payloads["/charging/charge-now"] = (200, json("""
        {"vin": "\(vin)", "syncedOverrideChargeTimer": {"override": false},
         "pendingOverrideChargeTimer": {"override": true}}
        """))
        payloads["/charging/parking-climate-timer"] = (200, json("""
        {"vin": "\(vin)", "utc0": false, "parkingClimateTimers": [],
         "pendingParkingClimateTimers": [{"timerId": "c1", "readyAt": {"hour": 7, "minute": 30},
                                           "activated": true, "repeat": false}],
         "pendingDeleteParkingClimateTimers": [],
         "pendingTimerSettings": {"requestedCompartmentTemperatureCelsius": 21}}
        """))
        let state = try await fetchState(payloads: payloads)
        #expect(state.energy.pendingChargeLocationCount == 1)
        #expect(state.energy.pendingChargeLocationDeletionCount == 1)
        #expect(state.energy.hasPendingLocationChanges)
        #expect(state.energy.pendingGlobalChargeTimer == true)
        #expect(state.energy.pendingChargeNowOverride == true)
        #expect(state.energy.unappliedChargeNowOverride(current: false) == true)
        #expect(state.energy.unappliedChargeNowOverride(current: true) == nil)
        #expect(state.energy.pendingClimateTimerCount == 1)
        #expect(state.energy.pendingTimerSettings == true)
        #expect(state.energy.hasPendingScheduleChanges)
        let location = try #require(state.energy.locations.first)
        #expect(location.chargeTimers.count == 1)
        #expect(location.departureTimes.count == 1)
        #expect(location.chargeTimers.first?.kind == .locationCharging)
    }

    @Test
    func appliedPendingValuesReadAsAppliedNotQueued() async throws {
        let state = try await fetchState()
        #expect(state.energy.pendingChargeLocationCount == nil)
        #expect(state.energy.pendingGlobalChargeTimer == nil)
        #expect(state.energy.pendingClimateTimerCount == nil)
        #expect(!state.energy.hasPendingLocationChanges)
        #expect(state.energy.unappliedChargeNowOverride(current: nil) == nil)
    }

    @Test
    func locationDepartureTimesCapabilityIsRetained() {
        let settings = VehicleControlSettings(locationDepartureTimes: true)
        #expect(settings.locationDepartureTimes == true)
        let absent = VehicleControlSettings()
        #expect(absent.locationDepartureTimes == nil)
    }
}

final class CoverageSurfacingTransport: URLProtocol {
    nonisolated(unsafe) static var requestHandler: ((URLRequest) -> (Int, Data))?

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        guard let handler = Self.requestHandler else {
            client?.urlProtocol(self, didFailWithError: URLError(.badServerResponse))
            return
        }
        let (status, data) = handler(request)
        let response = HTTPURLResponse(
            url: request.url ?? URL(string: "https://polestar.com")!,
            statusCode: status,
            httpVersion: "HTTP/1.1",
            headerFields: ["Content-Type": "application/json"]
        )!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: data)
        client?.urlProtocolDidFinishLoading(self)
    }
}
