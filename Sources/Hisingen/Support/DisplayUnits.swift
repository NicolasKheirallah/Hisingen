import Foundation

enum DistanceUnit: String, CaseIterable, Codable, Sendable {
    case kilometers = "kilometers"
    case miles = "miles"

    var title: String {
        self == .kilometers ? L10n.text("Kilometers (km)") : L10n.text("Miles (mi)")
    }

    var suffix: String { self == .kilometers ? "km" : "mi" }

    func convert(km: Int) -> Int {
        self == .kilometers ? km : Int((Double(km) * UnitConversion.kilometersPerMile).rounded())
    }

    func convert(km: Double) -> Double {
        self == .kilometers ? km : km * UnitConversion.kilometersPerMile
    }
}

enum TemperatureUnit: String, CaseIterable, Codable, Sendable {
    case celsius
    case fahrenheit

    var title: String {
        self == .celsius ? L10n.text("Celsius (°C)") : L10n.text("Fahrenheit (°F)")
    }

    var suffix: String { self == .celsius ? "°C" : "°F" }

    func convert(celsius: Double) -> Double {
        self == .celsius ? celsius : (celsius * 9 / 5) + 32
    }
}

enum PressureUnit: String, CaseIterable, Codable, Sendable {
    case kilopascals
    case psi

    var title: String {
        self == .kilopascals ? L10n.text("Kilopascals (kPa)") : L10n.text("PSI")
    }

    var suffix: String { self == .kilopascals ? "kPa" : "psi" }

    func convert(kilopascals: Double) -> Double {
        self == .kilopascals ? kilopascals : kilopascals * 0.145037738
    }
}

enum FuelVolumeUnit: String, CaseIterable, Codable, Sendable {
    case liters = "liters"
    case gallonsUS = "gallons_us"
    case gallonsUK = "gallons_uk"

    var title: String {
        switch self {
        case .liters: return L10n.text("Liters (L)")
        case .gallonsUS: return L10n.text("Gallons US (gal)")
        case .gallonsUK: return L10n.text("Gallons Imperial (UK gal)")
        }
    }

    var suffix: String {
        switch self {
        case .liters: return "L"
        case .gallonsUS: return "gal"
        case .gallonsUK: return "UK gal"
        }
    }

    func convert(liters: Double) -> Double {
        switch self {
        case .liters: return liters
        case .gallonsUS: return liters * 0.264172052
        case .gallonsUK: return liters * 0.219969248
        }
    }
}

enum FuelEconomyUnit: String, CaseIterable, Codable, Sendable {
    case litersPer100Km = "l_per_100km"
    case milesPerGallonUS = "mpg_us"
    case milesPerGallonUK = "mpg_uk"
    case kmPerLiter = "km_per_l"

    var title: String {
        switch self {
        case .litersPer100Km: return L10n.text("L/100 km")
        case .milesPerGallonUS: return L10n.text("MPG (US)")
        case .milesPerGallonUK: return L10n.text("MPG (UK)")
        case .kmPerLiter: return L10n.text("km/L")
        }
    }

    var suffix: String {
        switch self {
        case .litersPer100Km: return "L/100km"
        case .milesPerGallonUS: return "mpg"
        case .milesPerGallonUK: return "mpg (UK)"
        case .kmPerLiter: return "km/L"
        }
    }

    func format(lPer100Km: Double) -> String {
        guard lPer100Km > 0 else { return "– \(suffix)" }
        switch self {
        case .litersPer100Km:
            return L10n.format("%@ L/100km", Format.number(lPer100Km, decimals: 1))
        case .milesPerGallonUS:
            let mpg = 235.214583 / lPer100Km
            return L10n.format("%@ mpg", Format.number(mpg, decimals: 1))
        case .milesPerGallonUK:
            let mpg = 282.481 / lPer100Km
            return L10n.format("%@ mpg (UK)", Format.number(mpg, decimals: 1))
        case .kmPerLiter:
            let kml = 100.0 / lPer100Km
            return L10n.format("%@ km/L", Format.number(kml, decimals: 1))
        }
    }
}

enum EnergyConsumptionUnit: String, CaseIterable, Codable, Sendable {
    case kwhPer100Km = "kwh_per_100km"
    case kwhPer100Miles = "kwh_per_100mi"
    case milesPerKwh = "mi_per_kwh"

    var title: String {
        switch self {
        case .kwhPer100Km: return L10n.text("kWh/100 km")
        case .kwhPer100Miles: return L10n.text("kWh/100 mi")
        case .milesPerKwh: return L10n.text("mi/kWh")
        }
    }

    func format(kwhPer100Km value: Double) -> String {
        guard value > 0 else { return "–" }
        switch self {
        case .kwhPer100Km:
            return L10n.format("%@ kWh/100 km", Format.number(value, decimals: 1))
        case .kwhPer100Miles:
            return L10n.format("%@ kWh/100 mi", Format.number(value * 1.609344, decimals: 1))
        case .milesPerKwh:
            return L10n.format("%@ mi/kWh", Format.number(62.1371192 / value, decimals: 2))
        }
    }
}
