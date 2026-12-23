import Foundation
@testable import HisingenSupport

/// A tax authority's published tax-free mileage rate for a stated period. Choosing one only fills
/// the rate field: the reader's stored rate changes by their own action, and files already exported
/// keep the figures they were written with. Read from the sources on 2026-12-23.
struct MileageRatePreset: Identifiable, Equatable, Sendable {
    enum Country: String, Sendable {
        case sweden, norway, denmark, finland, unitedKingdom
    }

    enum Vehicle: Sendable {
        case ownCar, electricCompanyCar
    }

    var country: Country
    var vehicle = Vehicle.ownCar
    /// First and last day the rate applies, as `YYYY-MM-DD`.
    var from: String
    var through: String
    /// In the country's currency, per kilometre or per mile.
    var rate: Double
    var perMile = false
    var currencyCode: String
    /// Set where the rate drops after a yearly distance. The log applies the first rate only.
    var reducedRate: (above: Int, rate: Double)? = nil
    var source: URL

    var id: String { "\(country.rawValue)/\(vehicle)/\(from)" }

    var ratePerKm: Double { perMile ? rate * UnitConversion.milesPerKilometer : rate }

    /// The figure the rate field shows in the reader's distance unit.
    func rate(per unit: DistanceUnit) -> Double { ratePerKm / unit.convert(km: 1.0) }

    static func == (lhs: MileageRatePreset, rhs: MileageRatePreset) -> Bool {
        lhs.id == rhs.id && lhs.rate == rhs.rate && lhs.through == rhs.through
    }

    /// Presets in force on `day` (`YYYY-MM-DD`). Nothing is offered for a period without a
    /// verified rate.
    static func inForce(on day: String) -> [MileageRatePreset] {
        all.filter { $0.from <= day && day <= $0.through }
    }

    /// Presets whose period touches the month that starts at `month`.
    static func forMonth(_ month: Date, calendar: Calendar = .current) -> [MileageRatePreset] {
        let parts = calendar.dateComponents([.year, .month], from: month)
        guard let year = parts.year, let number = parts.month else { return [] }
        return inForce(on: String(format: "%04d-%02d-15", year, number))
    }

    private static func url(_ text: String) -> URL { URL(string: text) ?? URL(fileURLWithPath: "/") }

    static let all: [MileageRatePreset] = {
        let se2025 = url("https://www.skatteverket.se/privat/skatter/beloppochprocent/2025.4.262c54c219391f2e96342eb.html")
        let se2026 = url("https://www.skatteverket.se/privat/skatter/beloppochprocent/2026.4.1522bf3f19aea8075ba21.html")
        let norway = url("https://www.skatteetaten.no/en/rates/car-allowance-distance-based-allowance/")
        let denmark = url("https://skat.dk/en-us/businesses/employees-and-pay/transport-allowance/taxable-and-tax-free-transport-allowance")
        let finland2026 = url("https://www.vero.fi/en/About-us/newsroom/news/uutiset/2025/tax-exempt-allowances-in-2026-for-business-travel/")
        let finland2027 = url("https://www.vero.fi/en/About-us/newsroom/news/uutiset/2026/tax-exempt-allowances-in-2027-for-business-travel/")
        let britain = url("https://www.gov.uk/government/publications/rates-and-allowances-travel-mileage-and-fuel-allowances/travel-mileage-and-fuel-rates-and-allowances")
        var presets: [MileageRatePreset] = []
        for (year, source) in [(2025, se2025), (2026, se2026)] {
            presets.append(MileageRatePreset(country: .sweden, from: "\(year)-01-01", through: "\(year)-12-31",
                                             rate: 2.5, currencyCode: "SEK", source: source))
            presets.append(MileageRatePreset(country: .sweden, vehicle: .electricCompanyCar, from: "\(year)-01-01",
                                             through: "\(year)-12-31", rate: 0.95, currencyCode: "SEK", source: source))
        }
        presets.append(MileageRatePreset(country: .norway, from: "2026-01-01", through: "2026-12-31",
                                         rate: 3.5, currencyCode: "NOK", source: norway))
        presets.append(MileageRatePreset(country: .denmark, from: "2026-01-01", through: "2026-12-31",
                                         rate: 3.94, currencyCode: "DKK", reducedRate: (20_000, 2.28), source: denmark))
        presets.append(MileageRatePreset(country: .denmark, from: "2027-01-01", through: "2027-12-31",
                                         rate: 4.13, currencyCode: "DKK", reducedRate: (20_000, 2.44), source: denmark))
        presets.append(MileageRatePreset(country: .finland, from: "2026-01-01", through: "2026-12-31",
                                         rate: 0.55, currencyCode: "EUR", source: finland2026))
        presets.append(MileageRatePreset(country: .finland, from: "2027-01-01", through: "2027-12-31",
                                         rate: 0.58, currencyCode: "EUR", source: finland2027))
        presets.append(MileageRatePreset(country: .unitedKingdom, from: "2025-04-06", through: "2026-04-05",
                                         rate: 0.45, perMile: true, currencyCode: "GBP",
                                         reducedRate: (10_000, 0.25), source: britain))
        presets.append(MileageRatePreset(country: .unitedKingdom, from: "2026-04-06", through: "2027-04-05",
                                         rate: 0.55, perMile: true, currencyCode: "GBP",
                                         reducedRate: (10_000, 0.25), source: britain))
        return presets
    }()

    private var countryName: String {
        switch country {
        case .sweden: L10n.text("Sweden")
        case .norway: L10n.text("Norway")
        case .denmark: L10n.text("Denmark")
        case .finland: L10n.text("Finland")
        case .unitedKingdom: L10n.text("United Kingdom")
        }
    }

    var title: String {
        let car = vehicle == .ownCar ? L10n.text("own car") : L10n.text("electric company car")
        let amount = String(format: "%.2f", locale: L10n.displayLocale, rate)
        return "\(countryName), \(car): \(amount) \(currencyCode)/\(perMile ? "mi" : "km") (\(from) … \(through))"
    }
}
