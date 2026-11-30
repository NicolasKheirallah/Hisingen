import Foundation

/// A Gregorian UTC month. The key stays stable when the Mac's time zone or calendar changes.
struct MonthlyVehicleRollup: Codable, Equatable, Sendable {
    let vin: String
    let month: String
    var distanceKm: Double?
    var chargingEnergyKwh: Double?
    var temperatureSum = 0.0
    var temperatureCount = 0
    private var recordedCharges: [String: Double] = [:]
    private var automaticCharges: [String: Double] = [:]
    private var spotCost = 0.0
    private var spotEnergyKwh = 0.0
    private var spotSessions = 0
    private var missingRecordedPrice = 0
    private var missingAutomaticPrice = 0

    init(vin: String, month: String) {
        self.vin = vin
        self.month = month
    }

    static let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT: 0)!
        return calendar
    }()

    static func monthKey(for date: Date) -> String {
        let parts = calendar.dateComponents([.year, .month], from: date)
        return String(format: "%04d-%02d", parts.year ?? 0, parts.month ?? 0)
    }

    var ambientTemperatureCelsius: Double? {
        temperatureCount > 0 ? temperatureSum / Double(temperatureCount) : nil
    }

    mutating func add(_ session: HistoricalChargingSession) {
        let energy = session.energyDeliveredKwh
        if energy.isFinite, energy > 0 {
            chargingEnergyKwh = (chargingEnergyKwh ?? 0) + energy
        }
        let cost = session.resolvedCost(policy: .fixed, fallbackPricePerKwh: 0)
        let currency = Self.currencyKey(session.manualCost == nil && session.wallbox?.cost != nil
            ? session.wallbox?.currency : session.currencyCode ?? session.currencySymbol)
        let hasRecordedPrice = !cost.usedFallback && cost.amount.isFinite && currency != nil
        if hasRecordedPrice, let currency {
            recordedCharges[currency, default: 0] += cost.amount
        } else {
            missingRecordedPrice += 1
        }

        // Keep the affine spot inputs so the report can apply the current markup and VAT.
        if session.place == .home, !session.costManuallyEdited, session.wallbox?.cost == nil,
           energy.isFinite, energy > 0, let spot = session.spotEstimatedCost, spot.isFinite {
            spotCost += spot
            spotEnergyKwh += energy
            spotSessions += 1
        } else if hasRecordedPrice, let currency {
            automaticCharges[currency, default: 0] += cost.amount
        } else {
            missingAutomaticPrice += 1
        }
    }

    mutating func accumulate(_ other: Self) {
        if let distance = other.distanceKm { distanceKm = (distanceKm ?? 0) + distance }
        if let energy = other.chargingEnergyKwh { chargingEnergyKwh = (chargingEnergyKwh ?? 0) + energy }
        temperatureSum += other.temperatureSum
        temperatureCount += other.temperatureCount
        recordedCharges.merge(other.recordedCharges, uniquingKeysWith: +)
        automaticCharges.merge(other.automaticCharges, uniquingKeysWith: +)
        spotCost += other.spotCost
        spotEnergyKwh += other.spotEnergyKwh
        spotSessions += other.spotSessions
        missingRecordedPrice += other.missingRecordedPrice
        missingAutomaticPrice += other.missingAutomaticPrice
    }

    func chargingCosts(policy: ElectricityRatePolicy) -> [String: Double] {
        guard policy.isAutomatic else { return recordedCharges }
        var costs = automaticCharges
        if spotSessions > 0 {
            costs["SEK", default: 0] += policy.retailCost(spotCost: spotCost, energyKwh: spotEnergyKwh)
        }
        return costs
    }

    func unpricedSessions(policy: ElectricityRatePolicy) -> Int {
        policy.isAutomatic ? missingAutomaticPrice : missingRecordedPrice
    }

    private static func currencyKey(_ raw: String?) -> String? {
        guard let value = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !value.isEmpty else { return nil }
        switch value {
        case "€": return "EUR"
        case "£": return "GBP"
        default: return value.count == 3 && value.allSatisfy(\.isASCII) && value.allSatisfy(\.isLetter)
            ? value.uppercased() : value
        }
    }

    static func csv(_ months: [Self], policy: ElectricityRatePolicy) -> String {
        var rows = ["Month (UTC),Distance (km),Battery Charging Energy (kWh),Average Ambient Temperature (°C),Charging Cost,Currency,Unpriced Sessions"]
        for month in months {
            let costs = month.chargingCosts(policy: policy).sorted { $0.key < $1.key }
            let first = costs.first
            rows.append([
                month.month,
                month.distanceKm.map { HistoryCSVRows.posix($0, 2) } ?? "",
                month.chargingEnergyKwh.map { HistoryCSVRows.posix($0, 2) } ?? "",
                month.ambientTemperatureCelsius.map { HistoryCSVRows.posix($0, 1) } ?? "",
                first.map { HistoryCSVRows.posix($0.value, 2) } ?? "",
                first?.key ?? "",
                String(month.unpricedSessions(policy: policy))
            ].map(CSV.field).joined(separator: ","))
            for (currency, amount) in costs.dropFirst() {
                rows.append([month.month, "", "", "", HistoryCSVRows.posix(amount, 2), currency, ""]
                    .map(CSV.field).joined(separator: ","))
            }
        }
        return rows.joined(separator: "\n") + "\n"
    }
}
