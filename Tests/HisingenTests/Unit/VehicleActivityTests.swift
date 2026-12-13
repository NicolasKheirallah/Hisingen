import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct VehicleActivityTests {
    private func state(at date: Date, odometer: Int = 1000) -> VehicleState {
        // TESTS-12: thin wrapper over the shared TestSupport fixture builder.
        vehicle(
            vin: "TEST-VIN", battery: 60, rangeKm: 250,
            odometerKm: odometer,
            fetchedAt: date, reportedAt: date
        )
    }

    @Test func readingFreshnessDoesNotBorrowAnotherSensorsTimestamp() throws {
        let now = Date()
        var current = state(at: now)
        current.freshness.readingDates = [.battery: now, .locks: now.addingTimeInterval(-3600)]
        #expect(current.hasFreshReading(.battery, now: now))
        #expect(!current.hasFreshReading(.locks, now: now))
        #expect(!current.hasFreshReading(.health, now: now))
        let decoded = try JSONDecoder().decode(VehicleState.self, from: JSONEncoder().encode(current.cacheableCopy))
        #expect(decoded.freshness.readingDates == current.freshness.readingDates)
        current.freshness.isCached = true
        #expect(!current.hasFreshReading(.battery, now: now))
    }

    @Test func departureAssessmentKeepsTargetAndFullEstimatesDistinct() {
        let now = Date()
        var current = state(at: now)
        current.energy.chargingState = .charging
        current.energy.connection = .connected
        current.freshness.readingDates = [.battery: now, .charging: now]
        current.energy.targetPercentageReportedAt = now
        current.energy.estimatedTimeToTargetMinutes = 20
        current.energy.estimatedTimeToFullMinutes = 90
        #expect(current.remainingChargingMinutes == 20)
        #expect(VehicleReadiness.assessDeparture(current, departure: now.addingTimeInterval(1800), now: now).message
            == L10n.text("The current vehicle estimate finishes before departure."))
        current.energy.estimatedTimeToTargetMinutes = nil
        #expect(current.remainingChargingMinutes == 90)
        #expect(current.chargingEstimateDestination == L10n.text("Full charge"))
        #expect(VehicleReadiness.assessDeparture(current, departure: now.addingTimeInterval(1800), now: now).message
            == L10n.text("The current vehicle estimate finishes after departure."))
        current.freshness.readingDates[.charging] = now.addingTimeInterval(-3600)
        #expect(VehicleReadiness.assessDeparture(current, departure: now.addingTimeInterval(1800), now: now).message
            == L10n.text("No current charging estimate is available for this departure."))
    }

    @Test func creatingLocationValidatesEmbeddedSettings() {
        var settings = VehicleControlSettings()
        let command = RemoteCommand.createChargeLocationAtCar(alias: "Home", ampLimit: 16,
                                                              minimumSoc: 40, optimisedCharging: true)
        #expect(settings.rejection(for: command) == nil)
        settings.locationOptimization = false
        #expect(settings.rejection(for: command) != nil)
        settings.locationOptimization = true
        settings.locationAmperage = false
        #expect(settings.rejection(for: command) != nil)
    }

    @Test func readinessDoesNotTreatEmptyHealthCoverageAsHealthy() {
        let now = Date()
        var current = state(at: now)
        current.freshness.readingDates[.health] = now
        current.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [], reportedWarnings: [])
        #expect(VehicleReadiness.checks(current, lowBatteryThreshold: 20, now: now)
            .first { $0.id == "health" }?.status == .unknown)
        current.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [], reportedWarnings: [.washerFluid])
        #expect(VehicleReadiness.checks(current, lowBatteryThreshold: 20, now: now)
            .first { $0.id == "health" }?.status == .reported)
    }

    @Test func pendingReceiptDoesNotRequireAnOptimisticSensorLock() {
        var current = state(at: Date())
        current.commandState.receipt = CommandReceipt(commandIdentifier: "lock", issuedAt: Date())
        #expect(current.commandState.optimisticLockUntil == nil)
        #expect(current.isAwaitingVehicleConfirmation)
        current.commandState.receipt?.issuedAt = Date().addingTimeInterval(-121)
        #expect(current.isAwaitingVehicleConfirmation)
        current.commandState.receipt?.status = .timedOut(at: Date())
        #expect(!current.isAwaitingVehicleConfirmation)

        current.commandState.receipts = [
            current.commandState.receipt!,
            CommandReceipt(commandIdentifier: "unlock", issuedAt: Date())
        ]
        #expect(current.isAwaitingVehicleConfirmation)
    }

    @Test func awaitingTelemetryConfirmationRequiresSupportedPendingReceipt() {
        let now = Date()
        let volvoClimate = CommandReceipt(commandIdentifier: RemoteCommand.stopClimate.identifier,
                                          issuedAt: now, command: .stopClimate, providerBrand: .volvo)
        let confirmedLock = CommandReceipt(commandIdentifier: RemoteCommand.lock.identifier,
                                           issuedAt: now, command: .lock, status: .confirmed(at: now))
        let pendingLock = CommandReceipt(commandIdentifier: RemoteCommand.lock.identifier,
                                         issuedAt: now, command: .lock)
        let state = CommandPresentationState(receipts: [volvoClimate, confirmedLock])
        #expect(!state.hasAwaitingTelemetryConfirmation)
        #expect(CommandPresentationState(receipts: state.receipts + [pendingLock]).hasAwaitingTelemetryConfirmation)
    }

    @Test func commandConfirmationRequiresMatchingNewVehicleReading() {
        let now = Date()
        let pending = CommandReceipt(commandIdentifier: "lock", issuedAt: now.addingTimeInterval(-10), command: .lock)
        var current = state(at: now)
        current.exteriorStatus = ExteriorSnapshot(openings: [], isLocked: true, alarmTriggered: nil,
                                                  reportedAt: now.addingTimeInterval(-20))
        // A live post-command read that shows the goal state confirms even when the vehicle's
        // own reading timestamp predates the command (no-op writes never advance it).
        #expect(pending.updatingConfirmation(from: current).status.isConfirmed)
        current.exteriorStatus?.reportedAt = now
        #expect(pending.updatingConfirmation(from: current).status == .confirmed(at: now))
        current.exteriorStatus?.isLocked = false
        #expect(pending.updatingConfirmation(from: current).status == .awaiting)
        current.exteriorStatus?.isLocked = true
        current.freshness.isCached = true
        // A cached frame is not a fresh read of the car and must never confirm.
        #expect(pending.updatingConfirmation(from: current).status == .awaiting)
        let unobservable = CommandReceipt(commandIdentifier: "honk", issuedAt: now.addingTimeInterval(-10), command: .honkHorn)
        #expect(unobservable.updatingConfirmation(from: current).status == .awaiting)
        #expect(!unobservable.supportsTelemetryConfirmation)
    }

    @Test func climateCommandConfirmationMatchesFreshClimateState() {
        let now = Date()
        var current = state(at: now)
        current.climateStatus = VehicleClimateStatus(
            activity: .ventilating,
            timeRemainingMinutes: 28,
            timerTriggered: false,
            interiorTemperatureCelsius: nil,
            requestedTemperatureCelsius: 22
        )
        current.freshness.readingDates[.climateStatus] = now
        let start = CommandReceipt(
            commandIdentifier: RemoteCommand.startClimate(
                temperatureCelsius: 0,
                frontLeftSeat: .off,
                frontRightSeat: .off,
                rearLeftSeat: .off,
                rearRightSeat: .off,
                steeringWheel: .off
            ).identifier,
            issuedAt: now.addingTimeInterval(-10),
            command: .startClimate(
                temperatureCelsius: 0,
                frontLeftSeat: .off,
                frontRightSeat: .off,
                rearLeftSeat: .off,
                rearRightSeat: .off,
                steeringWheel: .off
            )
        )

        #expect(start.updatingConfirmation(from: current, now: now).status.isConfirmed)

        current.climateStatus = VehicleClimateStatus(
            activity: .idle,
            timeRemainingMinutes: nil,
            timerTriggered: false,
            interiorTemperatureCelsius: nil,
            requestedTemperatureCelsius: 22
        )
        current.freshness.readingDates[.climateStatus] = now
        let stop = CommandReceipt(
            commandIdentifier: RemoteCommand.stopClimate.identifier,
            issuedAt: now.addingTimeInterval(-10),
            command: .stopClimate
        )
        #expect(stop.updatingConfirmation(from: current, now: now).status.isConfirmed)
    }

    @Test func climateConfirmationIsProviderAware() {
        let command = RemoteCommand.startClimate(
            temperatureCelsius: 22,
            frontLeftSeat: .off,
            frontRightSeat: .off,
            rearLeftSeat: .off,
            rearRightSeat: .off,
            steeringWheel: .off
        )
        let polestar = CommandReceipt(
            commandIdentifier: command.identifier,
            issuedAt: Date(),
            command: command,
            providerBrand: .polestar
        )
        let volvo = CommandReceipt(
            commandIdentifier: command.identifier,
            issuedAt: Date(),
            command: command,
            providerBrand: .volvo
        )
        #expect(polestar.supportsTelemetryConfirmation)
        #expect(!volvo.supportsTelemetryConfirmation)
        #expect(polestar.confirmationConflictKey == volvo.confirmationConflictKey)
        #expect(command.confirmationConflictKey == RemoteCommand.stopClimate.confirmationConflictKey)
    }

    @Test func polestar2AutoClimateEndToEndWireAndConfirmation() throws {
        let profile = VehicleCapabilityProfile(modelName: "Polestar 2")
        #expect(!profile.hasSelectableClimateTemperature)

        // 1. User dispatches climate start
        let userCommand = RemoteCommand.startClimate(
            temperatureCelsius: 21.0,
            frontLeftSeat: .level2,
            frontRightSeat: .off,
            rearLeftSeat: .off,
            rearRightSeat: .off,
            steeringWheel: .off
        )

        // 2. Adapted for Polestar 2: temperature becomes 0 (auto), seats become unspecified
        let adapted = userCommand.adapted(to: profile)
        guard case .startClimate(let temp, let fl, let fr, let rl, let rr, let sw) = adapted else {
            Issue.record("Expected adapted to be startClimate")
            return
        }
        #expect(temp == 0)
        #expect(fl == .unspecified)
        #expect(fr == .unspecified)
        #expect(sw == .unspecified)

        // 3. Wire payload verification: field 3 must contain 22.0 comfort default
        let wire = PolestarGRPC.climateStartRequest(
            vin: "TESTVIN0000000000",
            temperature: temp,
            frontLeft: fl,
            frontRight: fr,
            rearLeft: rl,
            rearRight: rr,
            steeringWheel: sw
        )
        let fields = Protobuf.fields(wire)
        let tempField = try #require(fields.first { $0.number == 3 })
        #expect(Protobuf.float(from: tempField.data) == 22.0)

        // 4. Optimistic state patch reflects 22.0
        var currentState = state(at: Date())
        userCommand.descriptor.optimisticPatch(&currentState, Date(), VehicleBrand.polestar)
        #expect(currentState.climateStatus?.requestedTemperatureCelsius == 21.0)

        var adaptedState = state(at: Date())
        adapted.descriptor.optimisticPatch(&adaptedState, Date(), VehicleBrand.polestar)
        #expect(adaptedState.climateStatus?.requestedTemperatureCelsius == 22.0)

        // 5. Receipt confirmation via live telemetry
        let now = Date()
        let receipt = CommandReceipt(
            commandIdentifier: adapted.identifier,
            issuedAt: now.addingTimeInterval(-5),
            command: adapted,
            providerBrand: .polestar
        )
        #expect(receipt.status.isAwaiting)

        var activeTelemetry = state(at: now)
        activeTelemetry.climateStatus = VehicleClimateStatus(
            activity: .heating,
            timeRemainingMinutes: 28,
            timerTriggered: false,
            interiorTemperatureCelsius: 18.0,
            requestedTemperatureCelsius: 22.0
        )
        activeTelemetry.freshness.readingDates[.climateStatus] = now

        let confirmed = receipt.updatingConfirmation(from: activeTelemetry, now: now)
        #expect(confirmed.status.isConfirmed)
    }

    @Test func commandConfirmationAllowsOnlyBoundedProviderTimestampSkew() {
        let now = Date(timeIntervalSince1970: 1_750_000_010)
        let issuedAt = Date(timeIntervalSince1970: 1_750_000_000)
        let receipt = CommandReceipt(
            commandIdentifier: RemoteCommand.lock.identifier,
            issuedAt: issuedAt,
            command: .lock
        )
        var current = state(at: now)
        current.exteriorStatus = ExteriorSnapshot(
            openings: [],
            isLocked: true,
            alarmTriggered: false,
            reportedAt: issuedAt.addingTimeInterval(-1.5)
        )

        #expect(receipt.updatingConfirmation(from: current, now: now).status.isConfirmed)
        current.exteriorStatus?.reportedAt = issuedAt.addingTimeInterval(-2.1)
        // Beyond the bounded skew the vehicle-stamped proof no longer applies, but a fresh
        // post-command fetch that shows the goal state still confirms (no-op writes).
        #expect(receipt.updatingConfirmation(from: current, now: now).status.isConfirmed)
        current.exteriorStatus?.reportedAt = issuedAt
        #expect(receipt.updatingConfirmation(
            from: current,
            now: now,
            timestampTolerance: 0
        ).status.isConfirmed)
    }

    @Test func terminalCommandConfirmationStatusCannotBeRewrittenByTelemetry() {
        let now = Date()
        let timedOutAt = now.addingTimeInterval(-1)
        let timedOut = CommandReceipt(
            commandIdentifier: RemoteCommand.lock.identifier,
            issuedAt: now.addingTimeInterval(-10),
            command: .lock,
            status: .timedOut(at: timedOutAt)
        )
        var current = state(at: now)
        current.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: true, alarmTriggered: false, reportedAt: now
        )
        current.freshness.readingDates[.locks] = now

        #expect(timedOut.status.isTerminal)
        #expect(!timedOut.status.isConfirmed)
        #expect(timedOut.updatingConfirmation(from: current) == timedOut)
    }

    @Test func reducedGuardLockIsNotTelemetryConfirmable() {
        let now = Date()
        let pending = CommandReceipt(
            commandIdentifier: RemoteCommand.lockReducedGuard.identifier,
            issuedAt: now.addingTimeInterval(-10),
            command: .lockReducedGuard
        )
        var current = state(at: now)
        current.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: true, alarmTriggered: false, reportedAt: now
        )
        current.freshness.readingDates[.locks] = now

        #expect(!pending.supportsTelemetryConfirmation)
        #expect(pending.updatingConfirmation(from: current).status == .awaiting)
        let ordinaryLock = CommandReceipt(
            commandIdentifier: RemoteCommand.lock.identifier,
            issuedAt: pending.issuedAt,
            command: .lock
        )
        #expect(ordinaryLock.supportsTelemetryConfirmation)
        #expect(ordinaryLock.updatingConfirmation(from: current).status == .confirmed(at: now))
    }

    @Test func commandConfirmationSelectsOnlyItsRequiredTelemetry() {
        let issuedAt = Date()
        let cases: [(RemoteCommand, Set<AppFeature>)] = [
            (.lock, [.remoteLocks]),
            (.openTailgate, [.remoteLocks]),
            (.openWindows, [.remoteWindows]),
            (.startPreCleaning, [.remotePreCleaning]),
            (.setChargeTarget(80), [.remoteCharging]),
            (.setAmpLimit(16), [.remoteCharging]),
            (.startChargingOverride, [.remoteCharging])
        ]

        for (command, expected) in cases {
            let pending = CommandReceipt(
                commandIdentifier: command.identifier,
                issuedAt: issuedAt,
                command: command
            )
            #expect(pending.confirmationFeatures?.enabled == expected)
        }
        let unobservable = CommandReceipt(
            commandIdentifier: RemoteCommand.lockReducedGuard.identifier,
            issuedAt: issuedAt,
            command: .lockReducedGuard
        )
        #expect(unobservable.confirmationFeatures == nil)
    }

    @Test func narrowConfirmationMergePreservesUnrequestedStateWithoutNewStaleLabels() {
        let now = Date()
        var previous = state(at: now)
        previous.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: true, alarmTriggered: false, reportedAt: now
        )
        previous.maintenance.service.serviceWarning = true
        previous.freshness.unavailableFeatures = [.vehicleWeather]
        previous.freshness.retainedDataCategories = [.vehicleWeather]
        previous.freshness.retainedDataAt = now

        var chargingRead = state(at: now.addingTimeInterval(10))
        chargingRead.energy.targetPercentage = 90
        chargingRead.exteriorStatus = nil
        chargingRead.maintenance.service.serviceWarning = false
        var enabledFeatures = FeatureSelection.default
        enabledFeatures.set(.vehicleHealth, enabled: true)
        let merged = chargingRead.mergingLastKnown(
            from: previous,
            features: enabledFeatures,
            refreshedFeatures: [.remoteCharging]
        )

        #expect(merged.energy.targetPercentage == 90)
        #expect(merged.exteriorStatus == previous.exteriorStatus)
        #expect(merged.maintenance.service.serviceWarning)
        #expect(merged.freshness.unavailableFeatures == [.vehicleWeather])
        #expect(merged.freshness.retainedDataCategories == [.vehicleWeather])
        #expect(merged.freshness.retainedDataAt == now)
    }

    @Test func olderLiveFrameDoesNotRegressVehicleState() {
        let now = Date()
        let older = now.addingTimeInterval(-60)
        func batteryUpdate(reportedAt: Date) -> GrpcBatteryExtras {
            GrpcBatteryExtras(
                reportedAt: reportedAt,
                batteryPercentage: 20,
                rangeKm: 50,
                estimatedChargingTimeToFullMinutes: 120,
                chargingState: .charging,
                chargerConnection: .connected,
                chargingType: .dc,
                chargingPowerWatts: 50_000,
                chargingCurrentAmps: 100,
                chargingVoltageVolts: 500,
                diagnostics: BatteryDiagnostics(
                    timeToTargetMinutes: nil,
                    timeToMinimumSOCMinutes: nil,
                    chargerPowerState: .available,
                    averageConsumption: nil,
                    averageConsumptionSinceCharge: nil,
                    energyUsedSinceChargeWh: nil
                ),
                reportedBatteryCapacityKwh: nil,
                unknownFields: []
            )
        }
        func exteriorUpdate(reportedAt: Date) -> VehicleLiveUpdate {
            .exterior(
                ExteriorSnapshot(
                    openings: [OpeningReading(opening: .tailgate, state: .open)],
                    isLocked: false,
                    alarmTriggered: true,
                    reportedAt: reportedAt
                ),
                reportedAt: reportedAt
            )
        }
        var current = state(at: now)
        current.energy.batteryPercentage = 60
        current.energy.rangeKm = 250
        current.energy.chargingState = .idle
        current.energy.powerWatts = 0
        current.freshness.readingDates = [
            .battery: now, .range: now, .charging: now, .locks: now, .openings: now
        ]
        current.exteriorStatus = ExteriorSnapshot(
            openings: [OpeningReading(opening: .tailgate, state: .closed)],
            isLocked: true,
            alarmTriggered: false,
            reportedAt: now
        )

        current.applyLiveUpdate(.battery(batteryUpdate(reportedAt: older)),
                                receivedAt: now.addingTimeInterval(1))
        current.applyLiveUpdate(exteriorUpdate(reportedAt: older),
                                receivedAt: now.addingTimeInterval(2))

        #expect(current.energy.batteryPercentage == 60)
        #expect(current.energy.rangeKm == 250)
        #expect(current.energy.chargingState == .idle)
        #expect(current.energy.powerWatts == 0)
        #expect(current.exteriorStatus?.isLocked == true)
        #expect(current.exteriorStatus?.alarmTriggered == false)
        #expect(current.exteriorStatus?.isTailgateOpen == false)
        #expect(current.freshness.vehicleReportedAt == now)

        let newer = now.addingTimeInterval(60)
        current.applyLiveUpdate(.battery(batteryUpdate(reportedAt: newer)), receivedAt: newer)
        current.applyLiveUpdate(exteriorUpdate(reportedAt: newer), receivedAt: newer)
        #expect(current.energy.batteryPercentage == 20)
        #expect(current.energy.rangeKm == 50)
        #expect(current.energy.chargingState == .charging)
        #expect(current.energy.powerWatts == 50_000)
        #expect(current.exteriorStatus?.isLocked == false)
        #expect(current.exteriorStatus?.alarmTriggered == true)
        #expect(current.exteriorStatus?.isTailgateOpen == true)
        #expect(current.freshness.vehicleReportedAt == newer)
    }

    @Test func chargingAndTailgateCommandsRequireFreshMatchingTelemetry() {
        let now = Date()
        var current = state(at: now)
        current.freshness.readingDates[.charging] = now
        current.energy.targetPercentage = 90
        current.energy.currentLimitAmps = 16

        let target = CommandReceipt(
            commandIdentifier: "set-charge-target", issuedAt: now.addingTimeInterval(-1),
            command: .setChargeTarget(90)
        )
        let amps = CommandReceipt(
            commandIdentifier: "set-amp-limit", issuedAt: now.addingTimeInterval(-1),
            command: .setAmpLimit(16)
        )
        #expect(target.supportsTelemetryConfirmation)
        #expect(target.updatingConfirmation(from: current).status == .confirmed(at: now))
        #expect(amps.updatingConfirmation(from: current).status == .confirmed(at: now))

        current.exteriorStatus = ExteriorSnapshot(
            openings: [OpeningReading(opening: .tailgate, state: .open)],
            isLocked: true, alarmTriggered: nil, reportedAt: now
        )
        let tailgate = CommandReceipt(
            commandIdentifier: "open-tailgate", issuedAt: now.addingTimeInterval(-1),
            command: .openTailgate
        )
        #expect(tailgate.supportsTelemetryConfirmation)
        #expect(tailgate.updatingConfirmation(from: current).status == .confirmed(at: now))
    }

    @Test func parkedLossRequiresContinuousFreshStationaryObservations() throws {
        let start = Date().addingTimeInterval(-3600)
        func sample(_ minutes: Double, battery: Double = 60, odometer: Int = 1000) -> VehicleState {
            let date = start.addingTimeInterval(minutes * 60)
            var current = state(at: date, odometer: odometer)
            current.energy.batteryPercentage = battery
            current.freshness.readingDates = [.battery: date, .charging: date, .odometer: date]
            return current
        }
        var detector = ParkedChargeLossDetector()
        #expect(detector.ingest(sample(0)) == nil)
        #expect(detector.ingest(sample(15)) == nil)
        let detected = detector.ingest(sample(30, battery: 58))
        let loss = try #require(detected)
        #expect(loss.kind == .parkedChargeLoss)
        #expect(loss.before == "60.0")
        #expect(loss.after == "58.0")
        #expect(loss.intervalStart == start)
        let database = VehicleDatabase.inMemory()
        database.history.recordActivities([loss])
        #expect(database.history.recentActivities(for: loss.vin).first == loss)
        #expect(detector.ingest(sample(30, battery: 58)) == nil)
        detector.reset()
        #expect(detector.ingest(sample(0)) == nil)
        #expect(detector.ingest(sample(30, battery: 58)) == nil)
        #expect(detector.ingest(sample(45, battery: 58, odometer: 1001)) == nil)
        #expect(detector.ingest(sample(60, battery: 57, odometer: 1001)) == nil)
        var stale = sample(75, battery: 56, odometer: 1001)
        stale.freshness.readingDates[.odometer] = start
        #expect(detector.ingest(stale) == nil)
        #expect(detector.ingest(sample(90, battery: 55, odometer: 1001)) == nil)
    }

    @Test func conditioningAndColdSoakStaySeparateFromStandbyLoss() throws {
        let start = Date(timeIntervalSince1970: 1_780_000_000)
        func sample(_ minute: Int, battery: Double, heating: Bool = false, ambient: Double? = nil) -> VehicleState {
            let date = start.addingTimeInterval(Double(minute * 60))
            var sample = state(at: date, odometer: 1_000)
            sample.energy.batteryPercentage = battery
            sample.freshness.readingDates = [.battery: date, .charging: date, .odometer: date, .climateStatus: date]
            if heating {
                sample.climateStatus = .init(activity: .heating, timeRemainingMinutes: 15, timerTriggered: false)
            }
            if let ambient { sample.weather = .init(temperatureCelsius: ambient, timestamp: date) }
            return sample
        }

        var detector = ParkedChargeLossDetector()
        #expect(detector.ingest(sample(0, battery: 70)) == nil)
        #expect(detector.ingest(sample(15, battery: 69, heating: true)) == nil)
        let conditioned = detector.ingest(sample(25, battery: 68, heating: true))
        let cabin = try #require(conditioned)
        #expect(cabin.subject == "cabinPreconditioning")
        #expect(cabin.title == L10n.text("Cabin Preconditioning"))
        #expect(cabin.intervalStart == start.addingTimeInterval(15 * 60))

        #expect(detector.ingest(sample(30, battery: 67, ambient: 8)) == nil)
        #expect(detector.ingest(sample(45, battery: 67, ambient: 5)) == nil)
        let cooled = detector.ingest(sample(60, battery: 65, ambient: 3))
        let cold = try #require(cooled)
        #expect(cold.subject == "coldSoak")
        #expect(cold.summary.contains(L10n.text("Some apparent loss may reverse as the battery warms.")))
    }

    @Test func retainedBatteryConditioningCannotConfirmAChargeLossInterval() throws {
        let start = Date(timeIntervalSince1970: 1_780_000_000)
        func sample(_ minute: Int, battery: Double, retained: Bool = false) -> VehicleState {
            let date = start.addingTimeInterval(Double(minute * 60))
            var current = state(at: date)
            current.energy.batteryPercentage = battery
            current.energy.diagnostics = BatteryDiagnostics(
                timeToTargetMinutes: nil, timeToMinimumSOCMinutes: nil, chargerPowerState: .noPower,
                averageConsumption: nil, averageConsumptionSinceCharge: nil, energyUsedSinceChargeWh: nil,
                batteryPreconditioningStatus: "MANUAL_PRECONDITIONING_STATUS_ON"
            )
            current.freshness.readingDates = [.battery: date, .charging: date, .odometer: date]
            if retained { current.freshness.retainedDataCategories.append(.batteryDiagnostics) }
            return current
        }

        var detector = ParkedChargeLossDetector()
        #expect(detector.ingest(sample(0, battery: 70)) == nil)
        #expect(detector.ingest(sample(10, battery: 68, retained: true)) == nil)
        #expect(detector.ingest(sample(15, battery: 68)) == nil)
        let detected = detector.ingest(sample(25, battery: 67))
        let loss = try #require(detected)
        #expect(loss.subject == "batteryPreconditioning")
        #expect(loss.intervalStart == start.addingTimeInterval(15 * 60))
    }

    @Test func fleetTotalsExcludeStaleAndUnknownReadings() {
        let now = Date()
        var fresh = state(at: now)
        fresh.freshness.readingDates = [.range: now, .odometer: now, .charging: now]
        var stale = state(at: now)
        stale.energy.chargingState = .charging
        stale.freshness.readingDates = [.range: now.addingTimeInterval(-3600), .charging: now.addingTimeInterval(-3600)]
        let summary = VehicleFleetSummary(states: [fresh, stale], now: now)
        #expect(summary.rangeKm == fresh.primaryRangeKm)
        #expect(summary.odometerKm == fresh.maintenance.odometerKm)
        #expect(summary.chargingCount == 0)
        #expect(summary.chargingCoverage == 1)
        fresh.energy.chargingState = .unknown("NEW_STATE")
        #expect(VehicleFleetSummary(states: [fresh], now: now).chargingCoverage == 0)
        #expect(VehicleFleetSummary(states: [], now: now).rangeKm == nil)
    }

    @Test func airCleaningReportsOnlyPairedRunsForTheSelectedVehicle() {
        let now = Date()
        func event(_ minutes: Double, _ before: String, _ after: String, vin: String = "VIN") -> VehicleActivity {
            VehicleActivity(vin: vin, timestamp: now.addingTimeInterval(minutes * 60), kind: .airCleaning,
                            subject: "state", before: before, after: after)
        }
        let events = [event(0, "off", "on"), event(10, "on", "off"),
                      event(20, "off", "on"), event(200, "on", "off"),
                      event(210, "on", "off"), event(220, "off", "on", vin: "OTHER")]
        let cycles = HistoryInsights.airCleaningCycles(from: events.reversed(), vin: "VIN")
        #expect(cycles.count == 1)
        #expect(cycles.first?.observedMinutes == 10)
    }

    @Test func warningTransitionsRequireKnownFreshOrderedObservations() {
        let now = Date()
        var previous = state(at: now.addingTimeInterval(-60))
        previous.freshness.readingDates[.health] = previous.freshness.fetchedAt
        previous.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [], reportedWarnings: [.washerFluid])
        var current = state(at: now)
        current.freshness.readingDates[.health] = now
        current.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [.washerFluid], reportedWarnings: [.washerFluid])
        let events = VehicleActivity.changes(from: previous, to: current)
        #expect(events.count == 1)
        #expect(events.first?.after == "Active")
        current.maintenance.details = VehicleHealthDetails(tyres: [], warnings: [], reportedWarnings: [])
        #expect(VehicleActivity.changes(from: previous, to: current).isEmpty)
        current.freshness.readingDates[.health] = now.addingTimeInterval(-3600)
        #expect(VehicleActivity.changes(from: previous, to: current).isEmpty)
    }

    @Test func versionsAndChargingChangesAreRecordedOnceAndIsolatedByVIN() throws {
        let now = Date()
        var previous = state(at: now.addingTimeInterval(-60))
        previous.softwareInfo = VehicleSoftwareInfo(version: nil, state: .unknown, installedVersion: "4.2")
        previous.freshness.readingDates[.charging] = previous.freshness.fetchedAt
        var current = state(at: now)
        current.softwareInfo = VehicleSoftwareInfo(version: nil, state: .unknown, installedVersion: "5.1")
        current.energy.chargingState = .charging
        current.freshness.readingDates[.charging] = now
        let events = VehicleActivity.changes(from: previous, to: current)
        #expect(events.count == 2)
        #expect(VehicleActivity.changes(from: current, to: current).isEmpty)
let raw = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: raw)
        database.history.recordActivities(events)
        database.history.recordActivities(events)
        #expect(database.history.recentActivities(for: current.identity.vin).count == 2)
        #expect(database.history.recentActivities(for: "OTHER-VIN").isEmpty)
        let version = try raw.query(sql: "PRAGMA user_version;") { statement in
            (try statement.stepOrThrow()) ? statement.columnInt64(at: 0) : nil
        }
        #expect(version == Int64(VehicleDatabase.latestSchemaVersion))
    }
}
