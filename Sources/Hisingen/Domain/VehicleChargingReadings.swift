import Foundation

struct ChargingSession: Codable, Equatable, Sendable {
    let id: UUID
    let vin: String
    let startDate: Date
    let endDate: Date
    let startBatteryPercentage: Double
    let endBatteryPercentage: Double
    let kwhDelivered: Double
    let peakPowerWatts: Int?
    let cost: Double?
    let targetPercentage: Int?
    let samples: [ChargingSample]
    let energySource: ChargingSessionEnergySource
    let confidence: ChargingSessionConfidence
    let sampleCoverage: Double?
    let tariffPricePerKwh: Double?
    let currencySymbol: String?
    let completionReason: ChargingSessionCompletionReason?
    let summaryVersion: Int
    /// Market-price cost from recorded samples against hourly spot prices, when coverage
    /// allows. Distinct from `cost`, which uses the user's flat day/night tariff.
    var spotCost: Double? = nil
    /// What the home charger metered, when a paired charger recorded this session. Kept apart
    /// from `kwhDelivered`, which is the battery-side estimate.
    var wallbox: WallboxMeasurement? = nil
    var place: ChargingSessionPlace = .home
    var costManuallyEdited: Bool = false
    var contractCost: Double? = nil
    var contractCurrency: String? = nil
    var receiptCost: Double? = nil
    var receiptCurrency: String? = nil

    init(
        id: UUID, vin: String, startDate: Date, endDate: Date,
        startBatteryPercentage: Double, endBatteryPercentage: Double,
        kwhDelivered: Double, peakPowerWatts: Int?, cost: Double?,
        targetPercentage: Int? = nil, samples: [ChargingSample] = [],
        energySource: ChargingSessionEnergySource = .legacyEstimate,
        confidence: ChargingSessionConfidence = .low,
        sampleCoverage: Double? = nil, tariffPricePerKwh: Double? = nil,
        currencySymbol: String? = nil,
        completionReason: ChargingSessionCompletionReason? = nil,
        summaryVersion: Int = 1, spotCost: Double? = nil,
        wallbox: WallboxMeasurement? = nil,
        place: ChargingSessionPlace = .home,
        costManuallyEdited: Bool = false,
        contractCost: Double? = nil, contractCurrency: String? = nil,
        receiptCost: Double? = nil, receiptCurrency: String? = nil
    ) {
        self.id = id
        self.vin = vin
        self.startDate = startDate
        self.endDate = endDate
        self.startBatteryPercentage = startBatteryPercentage
        self.endBatteryPercentage = endBatteryPercentage
        self.kwhDelivered = kwhDelivered
        self.peakPowerWatts = peakPowerWatts
        self.cost = cost
        self.targetPercentage = targetPercentage
        self.samples = samples
        self.energySource = energySource
        self.confidence = confidence
        self.sampleCoverage = sampleCoverage
        self.tariffPricePerKwh = tariffPricePerKwh
        self.currencySymbol = currencySymbol
        self.completionReason = completionReason
        self.summaryVersion = summaryVersion
        self.spotCost = spotCost
        self.wallbox = wallbox
        self.place = place
        self.costManuallyEdited = costManuallyEdited
        self.contractCost = contractCost
        self.contractCurrency = contractCurrency
        self.receiptCost = receiptCost
        self.receiptCurrency = receiptCurrency
    }

    private enum CodingKeys: String, CodingKey {
        case id, vin, startDate, endDate, startBatteryPercentage, endBatteryPercentage
        case kwhDelivered, peakPowerWatts, cost, targetPercentage, samples
        case energySource, confidence, sampleCoverage, tariffPricePerKwh, currencySymbol
        case completionReason, summaryVersion, spotCost, wallbox, place, costManuallyEdited
        case contractCost, contractCurrency, receiptCost, receiptCurrency
    }


    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.init(
            id: try c.decode(UUID.self, forKey: .id),
            vin: try c.decode(String.self, forKey: .vin),
            startDate: try c.decode(Date.self, forKey: .startDate),
            endDate: try c.decode(Date.self, forKey: .endDate),
            startBatteryPercentage: try c.decode(Double.self, forKey: .startBatteryPercentage),
            endBatteryPercentage: try c.decode(Double.self, forKey: .endBatteryPercentage),
            kwhDelivered: try c.decode(Double.self, forKey: .kwhDelivered),
            peakPowerWatts: try c.decodeIfPresent(Int.self, forKey: .peakPowerWatts),
            cost: try c.decodeIfPresent(Double.self, forKey: .cost),
            targetPercentage: try c.decodeIfPresent(Int.self, forKey: .targetPercentage),
            samples: try c.decodeIfPresent([ChargingSample].self, forKey: .samples) ?? [],
            energySource: try c.decodeIfPresent(ChargingSessionEnergySource.self, forKey: .energySource) ?? .legacyEstimate,
            confidence: try c.decodeIfPresent(ChargingSessionConfidence.self, forKey: .confidence) ?? .low,
            sampleCoverage: try c.decodeIfPresent(Double.self, forKey: .sampleCoverage),
            tariffPricePerKwh: try c.decodeIfPresent(Double.self, forKey: .tariffPricePerKwh),
            currencySymbol: try c.decodeIfPresent(String.self, forKey: .currencySymbol),
            completionReason: try c.decodeIfPresent(ChargingSessionCompletionReason.self, forKey: .completionReason),
            summaryVersion: try c.decodeIfPresent(Int.self, forKey: .summaryVersion) ?? 1,
            spotCost: try c.decodeIfPresent(Double.self, forKey: .spotCost),
            wallbox: try c.decodeIfPresent(WallboxMeasurement.self, forKey: .wallbox),
            place: try c.decodeIfPresent(ChargingSessionPlace.self, forKey: .place) ?? .home,
            costManuallyEdited: try c.decodeIfPresent(Bool.self, forKey: .costManuallyEdited) ?? false,
            contractCost: try c.decodeIfPresent(Double.self, forKey: .contractCost),
            contractCurrency: try c.decodeIfPresent(String.self, forKey: .contractCurrency),
            receiptCost: try c.decodeIfPresent(Double.self, forKey: .receiptCost),
            receiptCurrency: try c.decodeIfPresent(String.self, forKey: .receiptCurrency)
        )
    }

    /// False for a session the charger recorded while no battery reading was available; the
    /// battery percentages then carry a placeholder and must not be shown.
    var hasBatteryReading: Bool { startBatteryPercentage >= 0 }

    var durationMinutes: Int {
        Int(max(0, endDate.timeIntervalSince(startDate)) / 60)
    }

    var percentageAdded: Double {
        max(0, endBatteryPercentage - startBatteryPercentage)
    }

    func estimatedCost(tariff: Double? = nil) -> Double? {
        cost ?? (tariffPricePerKwh ?? tariff).map { $0 * kwhDelivered }
    }

    static func completed(
        previous: VehicleState?,
        current: VehicleState,
        pricePerKwh: Double,
        usableCapacityKwh: Double? = nil
    ) -> ChargingSession? {
        guard let previous, previous.identity.vin == current.identity.vin,
              previous.isCharging, !current.isCharging,
              let first = previous.energy.samples.first,
              let endBattery = current.energy.batteryPercentage,
              endBattery > first.batteryPercentage else { return nil }
        let percentageAdded = endBattery - first.batteryPercentage
        // Prefer an explicitly supplied (user-calibrated) usable capacity; the model-table
        // fallback is only a nominal estimate. The caller resolved the user's override, so no
        // specification is re-read here.
        let capacity = usableCapacityKwh ?? current.configuredCapacityReference(specification: nil).kwh
        let estimatedKwh = percentageAdded / 100 * capacity
        guard estimatedKwh > 0 else { return nil }
        return ChargingSession(
            id: UUID(),
            vin: current.identity.vin,
            startDate: first.timestamp,
            endDate: current.freshness.fetchedAt,
            startBatteryPercentage: first.batteryPercentage,
            endBatteryPercentage: endBattery,
            kwhDelivered: estimatedKwh,
            peakPowerWatts: previous.energy.samples.compactMap(\.powerWatts).max(),
            cost: pricePerKwh > 0 ? estimatedKwh * pricePerKwh : nil,
            targetPercentage: previous.energy.targetPercentage ?? current.energy.targetPercentage,
            samples: previous.energy.samples
        )
    }
}


struct ChargingSample: Codable, Equatable, Sendable {
    let timestamp: Date
    let batteryPercentage: Double
    let powerWatts: Int?
    /// AC/DC/wireless, when the provider reported it for this reading. Defaults to `.unknown`
    /// for samples recorded before this field existed or when the provider omitted the type.
    let chargingType: ChargingType
    /// True when Hisingen derived this point from a single snapshot rather than observing it.
    /// The charging chart drew such a point like any other sample, so an inferred reading looked
    /// like a measurement.
    let isSynthesised: Bool

    init(timestamp: Date = Date(), batteryPercentage: Double, powerWatts: Int? = nil,
         chargingType: ChargingType = .unknown, isSynthesised: Bool = false) {
        self.timestamp = timestamp
        self.batteryPercentage = batteryPercentage
        self.powerWatts = powerWatts
        self.chargingType = chargingType
        self.isSynthesised = isSynthesised
    }

    private enum CodingKeys: String, CodingKey {
        case timestamp, batteryPercentage, powerWatts, chargingType, isSynthesised
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        timestamp = try c.decode(Date.self, forKey: .timestamp)
        batteryPercentage = try c.decode(Double.self, forKey: .batteryPercentage)
        powerWatts = try c.decodeIfPresent(Int.self, forKey: .powerWatts)
        // Absent key = sample recorded before this field existed.
        chargingType = try c.decodeIfPresent(ChargingType.self, forKey: .chargingType) ?? .unknown
        // Absent in anything recorded before the flag existed, and an older sample was observed
        // rather than derived, so the default is the safe direction.
        isSynthesised = try c.decodeIfPresent(Bool.self, forKey: .isSynthesised) ?? false
    }
}
