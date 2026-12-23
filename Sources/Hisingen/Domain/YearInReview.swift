import Foundation
@testable import HisingenSupport

/// One calendar year in figures, built from the same monthly reports as the report card.
///
/// It is made to be shared, so it carries totals only: no car name or VIN, no place, no
/// coordinate, no trip or maintenance title.
struct YearInReview: Equatable, Sendable {
    let year: Int
    /// The months of the year that have started, oldest first.
    let months: [PeriodReportInput]

    /// The first day of each month of `year` that has started by `now`.
    static func months(of year: Int, now: Date, calendar: Calendar = .current) -> [ReportPeriod] {
        (1...12).compactMap { month in
            guard let start = calendar.date(from: DateComponents(year: year, month: month, day: 1)), start <= now
            else { return nil }
            return ReportCadence.monthly.period(containing: start, calendar: calendar)
        }
    }

    /// Months with no trip, charge or maintenance entry. Nothing says whether the car stood
    /// still or Hisingen saw none of it.
    var missingMonths: [Date] { months.filter(\.isEmpty).map(\.period.start) }

    var distanceKm: Double { months.reduce(0) { $0 + $1.distanceKm } }
    var trips: Int { months.reduce(0) { $0 + $1.trips.count } }
    var charges: Int { months.reduce(0) { $0 + $1.charges.count } }
    var chargingEnergyKwh: Double { months.reduce(0) { $0 + $1.chargingEnergyKwh } }
    var chargingCost: Double { months.reduce(0) { $0 + $1.chargingCost } }
    var chargesWithCost: Int { months.reduce(0) { $0 + $1.chargingCostCoverage } }
    var maintenanceCost: Double { months.reduce(0) { $0 + $1.maintenanceCost } }
    private var hasMaintenanceCost: Bool {
        months.contains { $0.maintenance.contains { $0.kind != .insurance && $0.cost != nil } }
    }
    var furthestMonth: PeriodReportInput? {
        months.filter { !$0.trips.isEmpty }.max { $0.distanceKm < $1.distanceKm }
    }

    func text() -> String {
        var lines = [L10n.format("Year in review %@", String(year)), ""]
        func row(_ label: String, _ value: String) { lines.append("\(label): \(value)") }
        let unit = months.first?.distanceUnit ?? .kilometers
        let symbol = months.first?.currencySymbol ?? ""
        let none = L10n.text("Not reported")

        row(L10n.text("Distance"), trips > 0 ? Format.distance(km: distanceKm, decimals: 0, unit: unit) : none)
        row(L10n.text("Trips"), "\(trips)")
        if let furthest = furthestMonth {
            row(L10n.text("Furthest month"), L10n.format("%@, %@", furthest.period.titleText(),
                                                        Format.distance(km: furthest.distanceKm, decimals: 0, unit: unit)))
        }
        row(L10n.text("Charges"), "\(charges)")
        row(L10n.text("Energy Delivered"), charges > 0 ? Format.energyKwh(chargingEnergyKwh) : none)
        row(L10n.text("Charging Cost"), chargesWithCost > 0 ? Format.currency(chargingCost, symbol: symbol) : none)
        if charges > 0, chargesWithCost < charges {
            lines.append(L10n.format("Cost known for %d of %d charges.", chargesWithCost, charges))
        }
        row(L10n.text("Maintenance"), hasMaintenanceCost ? Format.currency(maintenanceCost, symbol: symbol) : none)

        lines.append("")
        if !missingMonths.isEmpty {
            let formatter = DateFormatter()
            formatter.locale = L10n.displayLocale
            formatter.setLocalizedDateFormatFromTemplate("MMMM")
            row(L10n.text("No records for"), missingMonths.map(formatter.string).joined(separator: ", "))
        }
        if months.count < 12 { lines.append(L10n.text("The year is not over, so later months are not included.")) }
        if months.contains(where: \.incompleteHistory) { lines.append(L10n.text("Incomplete history")) }
        return lines.joined(separator: "\n")
    }
}
