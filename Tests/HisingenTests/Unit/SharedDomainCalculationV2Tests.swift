import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private enum VectorValue: Decodable {
    case null
    case bool(Bool)
    case number(Double)
    case string(String)
    case array([VectorValue])
    case object([String: VectorValue])

    init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if container.decodeNil() {
            self = .null
        } else if let value = try? container.decode(Bool.self) {
            self = .bool(value)
        } else if let value = try? container.decode(Double.self) {
            self = .number(value)
        } else if let value = try? container.decode(String.self) {
            self = .string(value)
        } else if let value = try? container.decode([VectorValue].self) {
            self = .array(value)
        } else if let value = try? container.decode([String: VectorValue].self) {
            self = .object(value)
        } else {
            throw DecodingError.dataCorruptedError(in: container, debugDescription: "Unsupported vector value")
        }
    }
}

private extension VectorValue {
    var stringValue: String? {
        if case .string(let value) = self { return value }
        return nil
    }

    var doubleValue: Double? {
        if case .number(let value) = self { return value }
        return nil
    }

    var intValue: Int? { doubleValue.map(Int.init) }

    var boolValue: Bool? {
        if case .bool(let value) = self { return value }
        return nil
    }

    var arrayValue: [VectorValue]? {
        if case .array(let value) = self { return value }
        return nil
    }

    var objectValue: [String: VectorValue]? {
        if case .object(let value) = self { return value }
        return nil
    }
}

private struct DomainVectorFixture: Decodable {
    let epoch: Double
    let cases: [DomainVectorCase]
}

private struct DomainVectorCase: Decodable {
    let group: String
    let name: String
    let input: [String: VectorValue]
    let expected: [String: VectorValue]
}

private struct ExpectedVector {
    let raw: VectorValue

    var isNull: Bool {
        switch raw {
        case .null: return true
        case .object(let fields):
            if case .bool(true)? = fields["isNull"] { return true }
            return false
        default: return false
        }
    }

    func value(_ key: String) -> VectorValue? {
        guard case .object(let fields) = raw else { return raw }
        return fields[key]
    }

    func text(_ key: String = "value") -> String? {
        isNull ? nil : value(key)?.stringValue
    }

    func number(_ key: String = "value") -> Double? {
        isNull ? nil : value(key)?.doubleValue
    }

    func bool(_ key: String = "bool") -> Bool? {
        isNull ? nil : value(key)?.boolValue
    }

    func epoch(_ key: String = "epoch") -> Double? {
        isNull ? nil : value(key)?.doubleValue
    }

    func values(_ key: String = "values") -> [String]? {
        guard !isNull, let array = value(key)?.arrayValue else { return nil }
        return array.compactMap(\.stringValue)
    }
}

struct SharedDomainCalculationV2Tests {
    @Test func matchesSharedDomainV2Contract() throws {
        let repository = (0..<4).reduce(URL(fileURLWithPath: #filePath)) { url, _ in
            url.deletingLastPathComponent()
        }
        let source = repository.appendingPathComponent("Shared/Fixtures/domain-calculations-v2.json")
        let fixture = try JSONDecoder().decode(DomainVectorFixture.self, from: Data(contentsOf: source))
        let epoch = fixture.epoch
        let referenceNow = Date(timeIntervalSince1970: epoch)
        var checkedCases = 0

        for item in fixture.cases {
            let group = item.group
            let name = item.name
            let input = item.input
            let expected = ExpectedVector(raw: .object(item.expected))

            switch group {
            case "charging-state":
                let token = input["raw"]?.stringValue?.uppercased()
                let state = ChargingState(apiValue: token)
                expectTextCaseInsensitive(chargingStateName(state), expected.text(), name)

            case "charging-active":
                let state = chargingState(named: input["state"]?.stringValue)
                expectBool(state.isActivelyCharging, expected.bool(), name)

            case "charging-completion":
                let chargeState = chargingState(named: input["state"]?.stringValue)
                var energy = EnergyAndChargingSnapshot(chargingState: chargeState)
                if let minutes = input["target"]?.intValue, minutes > 0 {
                    energy.estimatedTimeToTargetMinutes = minutes
                }
                if let minutes = input["diagnostics"]?.intValue, minutes > 0 {
                    energy.diagnostics = BatteryDiagnostics(
                        timeToTargetMinutes: minutes,
                        timeToMinimumSOCMinutes: nil,
                        chargerPowerState: .unknown,
                        averageConsumption: nil,
                        averageConsumptionSinceCharge: nil,
                        energyUsedSinceChargeWh: nil
                    )
                }
                if let minutes = input["full"]?.intValue, minutes > 0 {
                    energy.estimatedTimeToFullMinutes = minutes
                }
                if let battery = input["battery"]?.doubleValue { energy.batteryPercentage = battery }
                if let target = input["chargeTarget"]?.intValue { energy.targetPercentage = target }

                let now = Date()
                var readingDates: [VehicleReading: Date] = [:]
                if let offset = input["chargingAt"]?.doubleValue {
                    readingDates[.charging] = now.addingTimeInterval(offset)
                }
                let vehicleReportedAt = input["vehicleAt"]?.doubleValue.map { now.addingTimeInterval($0) }
                let fetchedAt = now.addingTimeInterval(input["fetchedAt"]?.doubleValue ?? 0)
                let freshness = SnapshotFreshness(
                    isCached: input["isCached"]?.boolValue ?? false,
                    fetchedAt: fetchedAt,
                    vehicleReportedAt: vehicleReportedAt,
                    readingDates: readingDates
                )
                let state = makeState(freshness: freshness, energy: energy)

                switch input["field"]?.stringValue ?? "" {
                case "remainingMinutes":
                    expectNumber(state.remainingChargingMinutes.map(Double.init), expected.number(), name)
                case "isComplete":
                    expectBool(state.isComplete, expected.bool(), name)
                case "estimateIsTargetBased":
                    expectBool(state.chargingEstimateDestination != L10n.text("Full charge"), expected.bool(), name)
                case "hasOldData":
                    expectBool(state.hasOldData(at: now), expected.bool(), name)
                case "isStale":
                    expectBool(state.isStale(at: now), expected.bool(), name)
                case "hasFreshReading":
                    expectBool(state.hasFreshReading(.charging, now: now), expected.bool(), name)
                case "estimatedCompletion":
                    let completion = state.estimatedChargingCompletion
                    if expected.isNull {
                        #expect(completion == nil, Comment(rawValue: name))
                    } else if let completion {
                        expectNumber(completion.timeIntervalSince(now), expected.epoch().map { $0 - epoch }, name)
                    } else {
                        #expect(Bool(false), Comment(rawValue: "\(name): expected completion, got nil"))
                    }
                default:
                    unsupported(group, name, "unknown charging-completion field")
                }

            case "readiness":
                let hasElectric = input["hasElectricRange"]?.boolValue == true
                let hasFuel = input["hasFuelRange"]?.boolValue == true
                let powertrain: PowertrainType
                if hasElectric && hasFuel {
                    powertrain = .phev
                } else if hasElectric {
                    powertrain = .bev
                } else if hasFuel {
                    powertrain = .ice
                } else {
                    powertrain = .unknown
                }
                var energy = EnergyAndChargingSnapshot()
                if let battery = input["battery"]?.doubleValue { energy.batteryPercentage = battery }
                var fuelSystem = FuelSystemSnapshot()
                if let fuel = input["fuel"]?.doubleValue { fuelSystem.levelPercent = fuel }
                let readingAt: (String) -> Date? = { key in
                    input[key]?.doubleValue.map { referenceNow.addingTimeInterval($0) }
                }
                var readingDates: [VehicleReading: Date] = [:]
                readingDates[.battery] = readingAt("batteryAt") ?? referenceNow
                readingDates[.fuel] = readingAt("fuelAt") ?? referenceNow
                readingDates[.locks] = readingAt("locksAt") ?? referenceNow
                readingDates[.openings] = readingAt("openingsAt") ?? referenceNow
                readingDates[.health] = readingAt("healthAt") ?? referenceNow
                let exterior = ExteriorSnapshot(
                    openings: openingReadings(input["openings"]?.arrayValue),
                    isLocked: input["locked"]?.boolValue,
                    alarmTriggered: nil,
                    reportedAt: readingDates[.locks]
                )
                let health = VehicleHealthDetails(
                    tyres: [],
                    warnings: warnings(input["warnings"]?.arrayValue),
                    reportedWarnings: warnings(input["reportedWarnings"]?.arrayValue)
                )
                let state = makeState(
                    freshness: SnapshotFreshness(fetchedAt: referenceNow, readingDates: readingDates),
                    energy: energy,
                    powertrain: powertrain,
                    exterior: exterior,
                    health: health,
                    fuel: fuelSystem
                )
                let checks = VehicleReadiness.checks(
                    state,
                    lowBatteryThreshold: input["lowBatteryThreshold"]?.intValue ?? 15,
                    now: referenceNow
                )
                let status = checks.first { $0.id == (input["id"]?.stringValue ?? "") }?.status
                if expected.isNull {
                    #expect(status == nil, Comment(rawValue: name))
                } else {
                    expectTextCaseInsensitive(readinessName(status), expected.text("status"), name)
                }

            case "schedule-validation":
                guard let kind = scheduleKind(input["kind"]?.stringValue) else {
                    unsupported(group, name, "unknown schedule kind")
                    checkedCases += 1
                    continue
                }
                let expectedKind = scheduleKind(input["expectedKind"]?.stringValue) ?? kind
                let startHour = input.keys.contains("startHour") ? input["startHour"]?.intValue : 7
                let startMinute = input.keys.contains("startMinute") ? input["startMinute"]?.intValue : 30
                let schedule = VehicleSchedule(
                    index: input["index"]?.intValue,
                    kind: kind,
                    startHour: startHour,
                    startMinute: startMinute,
                    endHour: input["endHour"]?.intValue,
                    endMinute: input["endMinute"]?.intValue,
                    weekdays: (input["weekdayCount"]?.intValue ?? 0) > 0 ? [.monday] : [],
                    isActive: true
                )
                expectTextCaseInsensitive(
                    scheduleCode(schedule.validationMessage(expectedKind: expectedKind)),
                    expected.text(),
                    name
                )

            case "battery-health-range":
                var energy = EnergyAndChargingSnapshot()
                if let battery = input["battery"]?.doubleValue { energy.batteryPercentage = battery }
                if let range = input["range"]?.intValue { energy.rangeKm = range }
                if let capacity = input["capacity"]?.doubleValue { energy.reportedBatteryCapacityKwh = capacity }
                let state = makeState(
                    freshness: SnapshotFreshness(fetchedAt: referenceNow),
                    energy: energy,
                    powertrain: input["powertrain"]?.stringValue == "PlugInHybrid" ? .phev : .bev,
                    modelName: input["model"]?.stringValue == "VolvoXC40" ? "Volvo XC40" : "Polestar 2",
                    modelYear: input["modelYear"]?.stringValue
                )
                let specification = VehicleSpecificationOverride(
                    usableBatteryCapacityKwh: input["overrideCapacity"]?.doubleValue,
                    wltpRangeKm: input["overrideWltp"]?.doubleValue
                )
                expectHealth(BatteryHealthEstimator.estimate(state: state, specification: specification), expected, name)

            case "battery-health-session":
                let startedAt = referenceNow.addingTimeInterval(input["startAt"]?.doubleValue ?? 0)
                let endedAt = input["endAt"]?.doubleValue.map { referenceNow.addingTimeInterval($0) }
                let session = HistoricalChargingSession(
                    id: name,
                    vin: "VECTOR",
                    startedAt: startedAt,
                    endedAt: endedAt,
                    startSoc: input["startSoc"]?.doubleValue ?? 0,
                    endSoc: input["endSoc"]?.doubleValue,
                    energyDeliveredKwh: input["energy"]?.doubleValue ?? 0,
                    peakPowerKw: input["peakKw"]?.doubleValue ?? 0,
                    averagePowerKw: 0,
                    locationName: nil,
                    createdAt: startedAt,
                    lifecycleState: ChargingSessionLifecycleState(
                        rawValue: input["lifecycle"]?.stringValue ?? "completed"
                    ) ?? .completed,
                    completionReason: .legacy,
                    energySource: ChargingSessionEnergySource(
                        rawValue: input["source"]?.stringValue ?? "observed_power_integration"
                    ) ?? .observedPowerIntegration,
                    confidence: ChargingSessionConfidence(
                        rawValue: input["confidence"]?.stringValue ?? "high"
                    ) ?? .high,
                    sampleCoverage: nil,
                    usableCapacityKwh: nil,
                    tariffPricePerKwh: nil,
                    nightTariffEnabled: false,
                    nightTariffPricePerKwh: nil,
                    nightTariffStartHour: nil,
                    nightTariffEndHour: nil,
                    currencySymbol: nil,
                    targetSoc: nil,
                    lastObservedAt: nil,
                    summaryVersion: 1,
                    pendingStopCount: 0,
                    estimatedCost: nil
                )
                let estimate = BatteryHealthEstimator.estimateFromChargingSession(
                    session: session,
                    referenceCapacityKwh: input["reference"]?.doubleValue ?? 0,
                    recordedAt: input["recordedAt"]?.doubleValue.map { referenceNow.addingTimeInterval($0) }
                )
                expectHealth(estimate, expected, name)

            case "battery-health-fusion":
                switch input["op"]?.stringValue ?? "" {
                case "fused":
                    let value = BatteryHealthEstimator.fusedSoH(
                        rangeSoH: input["range"]?.doubleValue,
                        sessionSoH: input["session"]?.doubleValue,
                        tolerance: input["tolerance"]?.doubleValue ?? 5
                    )
                    expectNumber(value, expected.number(), name)
                case "median":
                    let records = (input["records"]?.arrayValue ?? []).enumerated().compactMap { index, row -> BatteryHealthRecord? in
                        guard let fields = row.objectValue,
                              let at = fields["at"]?.doubleValue,
                              let soh = fields["soh"]?.doubleValue else { return nil }
                        return BatteryHealthRecord(
                            id: Int64(index),
                            vin: "VECTOR",
                            timestamp: referenceNow.addingTimeInterval(at),
                            odometerKm: 0,
                            stateOfHealthPct: soh,
                            degradationPct: 100 - soh,
                            effectiveUsableKwh: 0
                        )
                    }
                    let value = BatteryHealthEstimator.stableMedianSoH(
                        from: records,
                        limit: input["limit"]?.intValue ?? 3
                    )
                    expectNumber(value, expected.number(), name)
                default:
                    unsupported(group, name, "unknown battery-health-fusion operation")
                }

            case "cost-split":
                let mode = ElectricityRateMode.allCases.first {
                    $0.rawValue.caseInsensitiveCompare(input["mode"]?.stringValue ?? "") == .orderedSame
                } ?? .fixed
                let policy = ElectricityRatePolicy(
                    mode: mode,
                    provider: .other,
                    contract: .quarterHour,
                    markupOrePerKwh: input["markup"]?.doubleValue ?? 0,
                    otherChargesOrePerKwh: input["other"]?.doubleValue ?? 0,
                    includesVAT: input["includesVat"]?.boolValue ?? false
                )
                let sessions = (input["sessions"]?.arrayValue ?? []).enumerated().compactMap { index, row -> HistoricalChargingSession? in
                    guard let fields = row.objectValue else { return nil }
                    let wallboxCost = fields["wallboxCost"]?.doubleValue
                    let hasWallbox = fields["hasWallbox"]?.boolValue == true
                    var wallbox: WallboxMeasurement?
                    if hasWallbox || wallboxCost != nil {
                        wallbox = WallboxMeasurement(
                            chargerID: "",
                            sessionKey: "",
                            keyKind: "",
                            energyKwh: 0,
                            energySource: "",
                            measuredAt: referenceNow,
                            startedAt: nil,
                            endedAt: nil,
                            peakPowerKw: nil,
                            cost: wallboxCost,
                            partialCost: nil,
                            costMethod: nil,
                            priceSource: nil,
                            costAssumptions: [],
                            missingKwh: nil,
                            currency: fields["currency"]?.stringValue
                                ?? input["defaultCurrency"]?.stringValue,
                            attribution: nil,
                            startReason: nil,
                            stopReason: nil
                        )
                    }
                    return HistoricalChargingSession(
                        id: fields["id"]?.stringValue ?? "\(index)",
                        vin: "VECTOR",
                        startedAt: referenceNow,
                        endedAt: referenceNow,
                        startSoc: 0,
                        endSoc: nil,
                        energyDeliveredKwh: fields["energy"]?.doubleValue ?? 0,
                        peakPowerKw: 0,
                        averagePowerKw: 0,
                        locationName: nil,
                        createdAt: referenceNow,
                        lifecycleState: .completed,
                        completionReason: .legacy,
                        energySource: .legacyEstimate,
                        confidence: .low,
                        tariffPricePerKwh: fields["tariff"]?.doubleValue,
                        currencySymbol: fields["currency"]?.stringValue,
                        estimatedCost: fields["storedCost"]?.doubleValue,
                        spotEstimatedCost: fields["spotCost"]?.doubleValue,
                        wallbox: wallbox,
                        place: sessionPlace(fields["place"]?.stringValue)
                    )
                }
                let split = ChargingCostSplit.resolve(
                    sessions: sessions,
                    policy: policy,
                    fallbackPricePerKwh: input["fallbackPrice"]?.doubleValue ?? 0,
                    defaultCurrency: input["defaultCurrency"]?.stringValue ?? ""
                )
                if expected.isNull {
                    #expect(split == nil, Comment(rawValue: name))
                } else if let split {
                    expectText(
                        split.currency,
                        expected.text("currency").flatMap(chargingCurrency),
                        name + " currency"
                    )
                    expectNumber(split.home.amount, expected.number("home"), name + " home")
                    expectNumber(split.publicCharging.amount, expected.number("public"), name + " public")
                    expectNumber(split.totalAmount, expected.number("total"), name + " total")
                    expectNumber(split.totalEnergyKwh, expected.number("energy"), name + " energy")
                    expectNumber(Double(split.totalSessionCount), expected.number("count"), name + " count")
                    expectNumber(Double(split.fallbackSessions), expected.number("fallback"), name + " fallback")
                } else {
                    #expect(Bool(false), Comment(rawValue: "\(name): expected a cost split, got nil"))
                }

            case "planner-energy":
                switch input["op"]?.stringValue ?? "" {
                case "needed":
                    let value = ChargingPlannerSupport.neededEnergyKwh(
                        batteryPercentage: input["battery"]?.doubleValue,
                        targetPercentage: input["target"]?.intValue,
                        usableCapacityKwh: input["capacity"]?.doubleValue ?? 0
                    )
                    expectNumber(value, expected.number(), name)
                case "power":
                    let value = ChargingPlannerSupport.powerKw(
                        liveWatts: input["liveWatts"]?.intValue,
                        isCharging: input["isCharging"]?.boolValue ?? false,
                        configuredKw: input["configured"]?.doubleValue ?? 0
                    )
                    expectNumber(value, expected.number(), name)
                default:
                    unsupported(group, name, "unknown planner-energy operation")
                }

            case "planner-zone":
                let zone = ChargingPlannerSupport.suggestedZone(
                    latitude: input["latitude"]?.doubleValue ?? 0
                )
                expectTextCaseInsensitive(zone.rawValue, expected.text(), name)

            case "planner-price":
                let prices = priceSlots(input["slots"]?.arrayValue, now: referenceNow)
                switch input["op"]?.stringValue ?? "" {
                case "current":
                    let at = referenceNow.addingTimeInterval(input["at"]?.doubleValue ?? 0)
                    expectNumber(ChargingPlanner.currentPrice(prices: prices, at: at), expected.number(), name)
                case "horizon":
                    expectEpoch(ChargingPlanner.dataHorizonEnd(prices: prices), expected.epoch(), name)
                default:
                    unsupported(group, name, "unknown planner-price operation")
                }

            case "planner-window":
                let now = referenceNow.addingTimeInterval(input["now"]?.doubleValue ?? 0)
                let granularity = input["granularitySeconds"]?.doubleValue
                let plan = ChargingPlanner.cheapestWindow(
                    prices: priceSlots(input["slots"]?.arrayValue, now: referenceNow),
                    now: now,
                    energyKwh: input["energy"]?.doubleValue ?? 0,
                    chargerPowerKw: input["power"]?.doubleValue ?? 0,
                    granularity: granularity ?? 3_600
                )
                if expected.isNull {
                    #expect(plan == nil, Comment(rawValue: name))
                } else if let plan {
                    expectNumber(plan.start.timeIntervalSince(referenceNow), expected.number("startOffset"), name + " start")
                    expectNumber(plan.end.timeIntervalSince(referenceNow), expected.number("endOffset"), name + " end")
                    expectNumber(plan.hours, expected.number("hours"), name + " hours")
                    expectNumber(plan.averagePrice, expected.number("average"), name + " average")
                    expectNumber(plan.currentPrice, expected.number("current"), name + " current")
                    expectNumber(plan.savings, expected.number("savings"), name + " savings")
                } else {
                    #expect(Bool(false), Comment(rawValue: "\(name): expected a charging plan, got nil"))
                }

            case "history-period-days":
                guard let period = historyPeriod(input["period"]?.stringValue) else {
                    unsupported(group, name, "unknown history period")
                    checkedCases += 1
                    continue
                }
                expectNumber(period.days.map(Double.init), expected.number(), name)

            case "history-period-key":
                guard let period = historyPeriod(input["period"]?.stringValue),
                      let range = historyRange(
                        period,
                        now: referenceNow,
                        start: input["start"]?.doubleValue.map { referenceNow.addingTimeInterval($0) },
                        end: input["end"]?.doubleValue.map { referenceNow.addingTimeInterval($0) }
                      ) else {
                    unsupported(group, name, "history period has no finite range")
                    checkedCases += 1
                    continue
                }
                let token = period == .custom ? "custom" : "\(period.days ?? 0)d"
                expectText(
                    "\(token)|\(Int(range.lowerBound.timeIntervalSince1970))|\(Int(range.upperBound.timeIntervalSince1970))",
                    expected.text(),
                    name
                )

            case "history-range":
                guard let period = historyPeriod(input["period"]?.stringValue),
                      let range = historyRange(
                        period,
                        now: referenceNow,
                        start: input["start"]?.doubleValue.map { referenceNow.addingTimeInterval($0) },
                        end: input["end"]?.doubleValue.map { referenceNow.addingTimeInterval($0) }
                      ),
                      let offset = input["instant"]?.doubleValue else {
                    unsupported(group, name, "invalid history range vector")
                    checkedCases += 1
                    continue
                }
                expectBool(range.contains(referenceNow.addingTimeInterval(offset)), expected.bool(), name)

            case "history-group":
                let op = input["op"]?.stringValue ?? ""
                if op == "forSection" {
                    let section = input["section"]?.stringValue ?? ""
                    let sectionGroup = HistoryDashboardView.HistorySectionGroup.allCases
                        .filter { $0 != .all }
                        .first { $0.contains(section) }
                    expectTextCaseInsensitive(sectionGroup.flatMap(historyGroupName), expected.text(), name)
                } else if op == "contains" {
                    guard let selectedGroup = historyGroup(input["group"]?.stringValue) else {
                        unsupported(group, name, "unknown history group")
                        checkedCases += 1
                        continue
                    }
                    expectBool(selectedGroup.contains(input["section"]?.stringValue ?? ""), expected.bool(), name)
                } else {
                    unsupported(group, name, "unknown history-group operation")
                }

            case "report-period":
                guard let cadence = ReportCadence.allCases.first(where: {
                    $0.rawValue.caseInsensitiveCompare(input["cadence"]?.stringValue ?? "") == .orderedSame
                }) else {
                    unsupported(group, name, "unknown report cadence")
                    checkedCases += 1
                    continue
                }
                var calendar = Calendar(identifier: .gregorian)
                calendar.timeZone = TimeZone(secondsFromGMT: 0) ?? .gmt
                calendar.firstWeekday = 2
                let date = referenceNow.addingTimeInterval(input["date"]?.doubleValue ?? 0)
                let period: ReportPeriod?
                switch input["op"]?.stringValue ?? "" {
                case "periodContaining":
                    period = cadence.period(containing: date, calendar: calendar)
                case "completedPeriodEndingAt":
                    period = cadence.completedPeriod(endingAt: date, calendar: calendar)
                default:
                    period = nil
                    unsupported(group, name, "unknown report-period operation")
                }
                if let period {
                    expectNumber(period.start.timeIntervalSince(referenceNow), expected.number("startOffset"), name + " start")
                    expectNumber(period.end.timeIntervalSince(referenceNow), expected.number("endOffset"), name + " end")
                }

            case "tab-id":
                let id = TabItemID(rawValue: input["id"]?.stringValue ?? "")
                switch input["op"]?.stringValue ?? "" {
                case "canonical":
                    guard let id else {
                        unsupported(group, name, "unknown tab id")
                        checkedCases += 1
                        continue
                    }
                    expectTextCaseInsensitive(TabItemCatalog.canonicalID(id).rawValue, expected.text(), name)
                case "resolve":
                    expectTextCaseInsensitive(id?.rawValue, expected.text(), name)
                case "isRetired":
                    guard let id else {
                        unsupported(group, name, "unknown tab id")
                        checkedCases += 1
                        continue
                    }
                    expectBool(TabItemCatalog.retiredVehicleDetailItems.contains(id), expected.bool(), name)
                default:
                    unsupported(group, name, "unknown tab-id operation")
                }

            case "tab-availability":
                if let item = TabItemID(rawValue: input["id"]?.stringValue ?? "") {
                    let features: Set<AppFeature> = input["feature"]?.boolValue == true
                        ? Set(AppFeature.allCases)
                        : []
                    let availability: TabItemAvailability
                    if input["signedIn"]?.boolValue == false {
                        availability = .notSignedIn
                    } else if input["placement"]?.stringValue == "NotReported" {
                        availability = .notReported
                    } else {
                        availability = TabItemAvailability.of(
                            item,
                            state: nil,
                            enabledFeatures: features,
                            plannerAvailable: input["capability"]?.boolValue ?? true,
                            homeChargerSignedIn: true
                        )
                    }
                    expectTextCaseInsensitive(availabilityName(availability), expected.text(), name)
                } else {
                    unsupported(group, name, "unknown tab id")
                }

            case "tab-view":
                guard let item = TabItemID(rawValue: input["id"]?.stringValue ?? ""),
                      let tab = tabRef(input["tab"]?.stringValue) else {
                    unsupported(group, name, "unknown tab view input")
                    checkedCases += 1
                    continue
                }
                let view = CardViewSupport.defaultType(for: item, on: tab)
                expectTextCaseInsensitive(view.rawValue, expected.text(), name)

            case "tab-composition":
                guard let json = input["json"]?.stringValue,
                      let tab = tabRef(input["tab"]?.stringValue) else {
                    unsupported(group, name, "unknown tab composition input")
                    checkedCases += 1
                    continue
                }
                let composition: TabComposition
                do {
                    composition = try JSONDecoder().decode(TabComposition.self, from: Data(json.utf8))
                } catch {
                    #expect(Bool(false), Comment(rawValue: "\(name): failed to decode tab composition: \(error)"))
                    checkedCases += 1
                    continue
                }
                switch input["op"]?.stringValue ?? "" {
                case "items":
                    expectValues(composition.items(for: tab).map(\.rawValue), expected.values(), name)
                case "isHidden":
                    guard let item = TabItemID(rawValue: input["item"]?.stringValue ?? "") else {
                        unsupported(group, name, "unknown tab item")
                        checkedCases += 1
                        continue
                    }
                    expectBool(composition.isHidden(item, on: tab), expected.bool(), name)
                default:
                    unsupported(group, name, "unknown tab-composition operation")
                }

            default:
                Issue.record("Unknown vector group \(group)")
            }

            checkedCases += 1
        }

        #expect(fixture.cases.count == 89, Comment(rawValue: "fixture has \(fixture.cases.count) cases, expected 89"))
        #expect(checkedCases == 89, Comment(rawValue: "checked \(checkedCases) cases, expected 89"))
    }

    private func makeState(
        freshness: SnapshotFreshness,
        energy: EnergyAndChargingSnapshot = EnergyAndChargingSnapshot(),
        powertrain: PowertrainType = .bev,
        modelName: String? = nil,
        modelYear: String? = nil,
        exterior: ExteriorSnapshot? = nil,
        health: VehicleHealthDetails? = nil,
        fuel: FuelSystemSnapshot = FuelSystemSnapshot()
    ) -> VehicleState {
        VehicleState(
            energy: energy,
            identity: VehicleIdentitySnapshot(
                availability: .unknown,
                modelName: modelName,
                modelYear: modelYear,
                vin: "VECTOR"
            ),
            maintenance: MaintenanceAndHealthSnapshot(details: health),
            freshness: freshness,
            exteriorStatus: exterior,
            powertrain: powertrain,
            fuelSystem: fuel
        )
    }

    private func chargingState(named name: String?) -> ChargingState {
        switch name {
        case "Charging": return .charging
        case "SmartCharging": return .smartCharging
        case "Paused": return .paused
        case "Scheduled": return .scheduled
        case "Idle": return .idle
        case "Complete": return .complete
        case "Discharging": return .discharging
        case "Fault": return .fault
        default: return .unknown(name ?? "UNSPECIFIED")
        }
    }

    private func chargingStateName(_ state: ChargingState) -> String? {
        switch state {
        case .charging: return "Charging"
        case .smartCharging: return "SmartCharging"
        case .paused: return "Paused"
        case .scheduled: return "Scheduled"
        case .idle: return "Idle"
        case .complete: return "Complete"
        case .discharging: return "Discharging"
        case .fault: return "Fault"
        case .unknown: return "Unknown"
        }
    }

    private func readinessName(_ status: VehicleReadiness.Status?) -> String? {
        guard let status else { return nil }
        switch status {
        case .reported: return "Reported"
        case .attention: return "Attention"
        case .unknown: return "Unknown"
        }
    }

    private func scheduleCode(_ message: String?) -> String? {
        guard let message else { return "Valid" }
        if message == L10n.text("The schedule type does not match this command.") { return "KindMismatch" }
        if message == L10n.text("Choose a valid start time for the schedule.") { return "InvalidStart" }
        if message == L10n.text("Choose a valid end time for the charging window.") { return "InvalidEnd" }
        if message == L10n.text("Global charging windows repeat daily and do not support selected weekdays.") {
            return "WeekdaysNotAllowed"
        }
        if message == L10n.text("The schedule index must not be negative.") { return "NegativeIndex" }
        return "UnknownValidation"
    }

    private func warnings(_ values: [VectorValue]?) -> [VehicleWarning] {
        (values ?? []).compactMap { value in
            guard let text = value.stringValue else { return nil }
            let compact = text.filter { !$0.isWhitespace }
            return VehicleWarning.allCases.first {
                $0.displayName.caseInsensitiveCompare(text) == .orderedSame
                    || $0.rawValue.caseInsensitiveCompare(compact) == .orderedSame
            }
        }
    }

    private func openingReadings(_ values: [VectorValue]?) -> [OpeningReading] {
        (values ?? []).enumerated().compactMap { index, value in
            guard let raw = value.intValue,
                  let state = OpeningState(rawValue: raw),
                  index < VehicleOpening.allCases.count else { return nil }
            return OpeningReading(opening: VehicleOpening.allCases[index], state: state)
        }
    }

    private func sessionPlace(_ text: String?) -> ChargingSessionPlace {
        switch text {
        case "Home": return .home
        case "PublicCharging": return .publicCharging
        default: return ChargingSessionPlace(rawValue: (text ?? "").lowercased()) ?? .home
        }
    }

    private func priceSlots(_ values: [VectorValue]?, now: Date) -> [ElectricityPricePoint] {
        (values ?? []).compactMap { value in
            guard let row = value.arrayValue, row.count >= 3,
                  let start = row[0].doubleValue,
                  let duration = row[1].doubleValue,
                  let price = row[2].doubleValue else { return nil }
            let startDate = now.addingTimeInterval(start)
            return ElectricityPricePoint(
                startDate: startDate,
                endDate: startDate.addingTimeInterval(duration),
                sekPerKwh: price
            )
        }
    }

    private func historyPeriod(_ name: String?) -> HistoryDashboardView.HistoryPeriod? {
        switch name {
        case "SevenDays": return .week
        case "ThirtyDays": return .month
        case "NinetyDays": return .quarter
        case "OneYear": return .year
        case "All": return .all
        case "Custom": return .custom
        default: return nil
        }
    }

    private func scheduleKind(_ name: String?) -> ScheduleKind? {
        guard let name else { return nil }
        let kinds: [ScheduleKind] = [.globalCharging, .locationCharging, .departure, .climate]
        return kinds.first {
            $0.rawValue.caseInsensitiveCompare(name) == .orderedSame
        }
    }

    private func historyRange(
        _ period: HistoryDashboardView.HistoryPeriod,
        now: Date,
        start: Date?,
        end: Date?
    ) -> Range<Date>? {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        if period == .custom {
            guard let start, let end else { return nil }
            let lowDay = calendar.startOfDay(for: min(start, end))
            let highDay = calendar.startOfDay(for: max(start, end))
            guard let upper = calendar.date(byAdding: .day, value: 1, to: highDay) else { return nil }
            return lowDay..<upper
        }
        guard let days = period.days,
              let lower = calendar.date(byAdding: .day, value: -days, to: now) else {
            return nil
        }
        return lower..<now
    }

    private func historyGroup(_ name: String?) -> HistoryDashboardView.HistorySectionGroup? {
        switch name {
        case "All": return .all
        case "Charging": return .charging
        case "Driving": return .driving
        case "EnergyAndFuel": return .energy
        case "Cabin": return .climate
        case "Activity": return .activity
        case "Status": return .status
        default: return nil
        }
    }

    private func historyGroupName(_ group: HistoryDashboardView.HistorySectionGroup) -> String? {
        switch group {
        case .all: return "All"
        case .charging: return "Charging"
        case .driving: return "Driving"
        case .energy: return "EnergyAndFuel"
        case .climate: return "Cabin"
        case .activity: return "Activity"
        case .status: return "Status"
        }
    }

    private func availabilityName(_ availability: TabItemAvailability) -> String? {
        switch availability {
        case .drawable: return "Drawable"
        case .switchedOff: return "SwitchedOff"
        case .notReported: return "NotReported"
        case .notSupported: return "Unsupported"
        case .notSignedIn: return "NotSignedIn"
        }
    }

    private func tabRef(_ text: String?) -> TabRef? {
        guard let text else { return nil }
        if text.hasPrefix("custom:") {
            return .custom(String(text.dropFirst("custom:".count)))
        }
        return BuiltInTab(rawValue: text).map(TabRef.builtIn)
    }

    private func expectHealth(_ estimate: BatteryHealthEstimate?, _ expected: ExpectedVector, _ name: String) {
        if expected.isNull {
            #expect(estimate == nil, Comment(rawValue: name))
            return
        }
        guard let estimate else {
            #expect(Bool(false), Comment(rawValue: "\(name): expected a battery health estimate, got nil"))
            return
        }
        expectNumber(estimate.stateOfHealthPercent, expected.number("soh"), name + " soh")
        expectNumber(estimate.rawStateOfHealthPercent, expected.number("raw"), name + " raw")
        expectNumber(estimate.degradationPercent, expected.number("degradation"), name + " degradation")
        expectNumber(estimate.estimatedUsableCapacityKwh, expected.number("usable"), name + " usable")
        expectNumber(estimate.referenceUsableCapacityKwh, expected.number("reference"), name + " reference")
        if let method = expected.text("method") {
            expectText(estimate.method, method, name + " method")
        }
    }

    private func expectNumber(_ actual: Double?, _ wanted: Double?, _ name: String) {
        guard let wanted else {
            #expect(actual == nil, Comment(rawValue: "\(name): expected null number, got \(String(describing: actual))"))
            return
        }
        guard let actual else {
            #expect(Bool(false), Comment(rawValue: "\(name): expected \(wanted), got nil"))
            return
        }
        #expect(abs(actual - wanted) <= 1e-9, Comment(rawValue: "\(name): expected \(wanted), got \(actual)"))
    }

    private func expectBool(_ actual: Bool?, _ wanted: Bool?, _ name: String) {
        guard let wanted else {
            #expect(actual == nil, Comment(rawValue: "\(name): expected null bool, got \(String(describing: actual))"))
            return
        }
        #expect(actual == wanted, Comment(rawValue: "\(name): expected \(wanted), got \(String(describing: actual))"))
    }

    private func expectText(_ actual: String?, _ wanted: String?, _ name: String) {
        guard let wanted else {
            #expect(actual == nil, Comment(rawValue: "\(name): expected null text, got \(String(describing: actual))"))
            return
        }
        #expect(actual == wanted, Comment(rawValue: "\(name): expected \(wanted), got \(String(describing: actual))"))
    }

    private func expectTextCaseInsensitive(_ actual: String?, _ wanted: String?, _ name: String) {
        guard let wanted else {
            #expect(actual == nil, Comment(rawValue: "\(name): expected null text, got \(String(describing: actual))"))
            return
        }
        #expect(
            actual?.caseInsensitiveCompare(wanted) == .orderedSame,
            Comment(rawValue: "\(name): expected \(wanted), got \(String(describing: actual))")
        )
    }

    private func expectEpoch(_ actual: Date?, _ wanted: Double?, _ name: String) {
        guard let wanted else {
            #expect(actual == nil, Comment(rawValue: "\(name): expected null epoch, got \(String(describing: actual))"))
            return
        }
        guard let actual else {
            #expect(Bool(false), Comment(rawValue: "\(name): expected epoch \(wanted), got nil"))
            return
        }
        #expect(Int(actual.timeIntervalSince1970) == Int(wanted),
                Comment(rawValue: "\(name): expected epoch \(wanted), got \(actual.timeIntervalSince1970)"))
    }

    private func expectValues(_ actual: [String], _ wanted: [String]?, _ name: String) {
        guard let wanted else {
            #expect(Bool(false), Comment(rawValue: "\(name): missing expected values"))
            return
        }
        #expect(actual == wanted, Comment(rawValue: "\(name): expected \(wanted), got \(actual)"))
    }

    private func unsupported(_ group: String, _ name: String, _ reason: String) {
        #expect(Bool(false), Comment(rawValue: "unsupported-case \(group)/\(name): \(reason)"))
    }
}
