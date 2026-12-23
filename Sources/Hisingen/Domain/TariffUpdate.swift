import Foundation
@testable import HisingenSupport

/// Per-kWh rates that were replaced by a tariff update: they applied before `until`.
struct EarlierGridRates: Codable, Equatable, Sendable {
    var until: Date
    var peakOrePerKwh: Double
    var offPeakOrePerKwh: Double
    var peakMonths: Set<Int>
    var peakStartHour: Int
    var peakEndHour: Int
    var peakWeekdaysOnly: Bool
    var extraPeriods: [TariffPeriod]?
}

/// A grid tariff published as a file, so new rates do not wait for an app release. An invalid file
/// changes nothing, and the rates it replaces stay in force for the days before it starts.
struct TariffUpdate: Codable, Equatable, Sendable {
    static let formatVersion = 1
    static let sizeLimit = 64 * 1_024

    var formatVersion: Int
    var region: GridTariffRegion
    /// `YYYY-MM-DD` on the market's own calendar.
    var validFrom: String
    var peakOrePerKwh: Double
    var offPeakOrePerKwh: Double
    var peakMonths: Set<Int>
    var peakStartHour: Int
    var peakEndHour: Int
    var peakWeekdaysOnly: Bool
    var fixedKrPerYear: Double?
    var capacityPeak: CapacityPeakTariff?
    var extraPeriods: [TariffPeriod]?

    enum Rejection: Error, Equatable {
        case unreadable, unknownVersion, otherMarket, badDate, older, badValues

        var message: String {
            switch self {
            case .unreadable: L10n.text("The file is not a tariff file.")
            case .unknownVersion: L10n.text("The file needs a newer Hisingen.")
            case .otherMarket: L10n.text("The tariff is for another country.")
            case .badDate: L10n.text("The start date is missing or out of range.")
            case .older: L10n.text("The file starts no later than the rates already replaced.")
            case .badValues: L10n.text("A rate, hour or month in the file is out of range.")
            }
        }
    }

    /// `current` with this update in force from its start date.
    static func apply(_ data: Data, to current: GridTariff, now: Date = Date()) -> Result<(GridTariff, Date), Rejection> {
        guard data.count <= sizeLimit, let update = try? JSONDecoder().decode(TariffUpdate.self, from: data) else {
            return .failure(.unreadable)
        }
        guard update.formatVersion == formatVersion else { return .failure(.unknownVersion) }
        guard update.region == current.region else { return .failure(.otherMarket) }
        let calendar = current.region.calendar
        let parts = update.validFrom.split(separator: "-").compactMap { Int($0) }
        let components = DateComponents(year: parts.first, month: parts.dropFirst().first, day: parts.last)
        guard parts.count == 3, components.isValidDate(in: calendar), let start = calendar.date(from: components),
              (2020...calendar.component(.year, from: now) + 2).contains(parts[0])
        else { return .failure(.badDate) }
        guard start > current.earlierRates?.last?.until ?? .distantPast else { return .failure(.older) }
        guard update.hasSaneValues else { return .failure(.badValues) }

        var next = current
        next.earlierRates = (current.earlierRates ?? []) + [EarlierGridRates(
            until: start, peakOrePerKwh: current.peakOrePerKwh, offPeakOrePerKwh: current.offPeakOrePerKwh,
            peakMonths: current.peakMonths, peakStartHour: current.peakStartHour, peakEndHour: current.peakEndHour,
            peakWeekdaysOnly: current.peakWeekdaysOnly, extraPeriods: current.extraPeriods)]
        next.kind = .custom
        next.priceYear = parts[0]
        next.peakOrePerKwh = update.peakOrePerKwh
        next.offPeakOrePerKwh = update.offPeakOrePerKwh
        next.peakMonths = update.peakMonths
        next.peakStartHour = update.peakStartHour
        next.peakEndHour = update.peakEndHour
        next.peakWeekdaysOnly = update.peakWeekdaysOnly
        next.fixedKrPerYear = update.fixedKrPerYear
        next.capacityPeak = update.capacityPeak
        next.extraPeriods = update.extraPeriods
        return .success((next.keepingPeakRules(of: current, from: start), start))
    }

    private var hasSaneValues: Bool {
        func rate(_ value: Double) -> Bool { value.isFinite && value >= 0 && value <= 1_000 }
        func months(_ set: Set<Int>) -> Bool { set.allSatisfy { (1...12).contains($0) } }
        let periods = extraPeriods ?? []
        let peak = capacityPeak.map {
            $0.ratePerKw.isFinite && $0.ratePerKw >= 0 && $0.ratePerKw <= 10_000 && (1...31).contains($0.topPeaksCount)
                && (0...1).contains($0.nightDiscountFactor) && (0...23).contains($0.nightStartHour)
                && (0...23).contains($0.nightEndHour)
        } ?? true
        return rate(peakOrePerKwh) && rate(offPeakOrePerKwh) && months(peakMonths)
            && (0...23).contains(peakStartHour) && (1...24).contains(peakEndHour) && peakStartHour < peakEndHour
            && (peakOrePerKwh == offPeakOrePerKwh || !peakMonths.isEmpty)
            && (fixedKrPerYear.map { $0.isFinite && $0 >= 0 && $0 <= 1_000_000 } ?? true) && peak
            && periods.count <= 20 && periods.allSatisfy {
                rate($0.orePerKwh) && months($0.months) && !$0.months.isEmpty
                    && (0...23).contains($0.startHour) && (1...24).contains($0.endHour)
            }
    }
}
