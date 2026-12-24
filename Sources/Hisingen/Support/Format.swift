import Foundation


enum Format {
    struct DistanceParts: Equatable, Sendable {
        let value: String
        let unit: String
    }

    static func shortDuration(minutes: Int) -> String {
        if minutes < 60 { return L10n.format("%dmin", minutes) }
        let hours = minutes / 60, remainder = minutes % 60
        return remainder == 0 ? L10n.format("%dh", hours) : L10n.format("%dh%dm", hours, remainder)
    }

    /// Locale-aware via `powerKw`, so the menu bar and charging cards agree with the
    /// planner/history surfaces on the decimal separator. The locale is the app's display
    /// language (`L10n.displayLocale`), not the raw region: one policy for every surface.
    static func kilowatts(watts: Int) -> String {
        powerKw(Double(watts) / 1_000)
    }

    static func distance(km: Int, grouped: Bool = false, unit: DistanceUnit) -> String {
        let parts = distanceParts(km: km, grouped: grouped, unit: unit)
        return "\(parts.value) \(parts.unit)"
    }

    /// Keeps the number and unit independently styleable without making a view parse a
    /// localized presentation string back into data.
    static func distanceParts(km: Int, grouped: Bool = false, unit: DistanceUnit) -> DistanceParts {
        let value = unit.convert(km: km)
        if grouped {
            return DistanceParts(
                value: formattedNumber(Double(value), decimals: 0, grouping: true) ?? String(value),
                unit: unit.suffix
            )
        }
        return DistanceParts(value: String(value), unit: unit.suffix)
    }

    /// Locale decimal separator, grouping off unless asked: a live catch found a fixed "."
    /// rendering "591.0 km" beside "238,2 kWh" on the same sv-SE History screen.
    static func distance(km: Double, decimals: Int = 1, unit: DistanceUnit, grouped: Bool = false) -> String {
        let value = unit == .kilometers ? km : km * UnitConversion.milesPerKilometer
        let formatted = formattedNumber(value, decimals: decimals, grouping: grouped)
            ?? String(format: "%.*f", decimals, value)
        return "\(formatted) \(unit.suffix)"
    }

    static func temperature(celsius: Double, unit: TemperatureUnit, decimals: Int = 1) -> String {
        L10n.format("%@ %@", decimal(unit.convert(celsius: celsius), decimals: decimals), unit.suffix)
    }

    static func pressure(kilopascals: Double, unit: PressureUnit) -> String {
        let decimals = unit == .kilopascals ? 0 : 1
        return L10n.format("%@ %@", decimal(unit.convert(kilopascals: kilopascals), decimals: decimals), unit.suffix)
    }

    static func completionTime(from minutes: Int, baseDate: Date = Date(), timeZone: TimeZone = .current) -> String {
        shortTime(date: baseDate.addingTimeInterval(TimeInterval(minutes * 60)), timeZone: timeZone)
    }

    static func chargingRateKmPerHour(powerWatts: Int, consumptionWhPerKm: Double = UnitConversion.defaultConsumptionWhPerKm) -> Int {
        guard powerWatts > 0, consumptionWhPerKm > 0 else { return 0 }
        let rate = Double(powerWatts) / consumptionWhPerKm
        return max(1, Int(rate.rounded()))
    }

    static func chargingRateFormatted(
        powerWatts: Int,
        consumptionWhPerKm: Double = UnitConversion.defaultConsumptionWhPerKm,
        unit: DistanceUnit = .kilometers
    ) -> String {
        let kmH = chargingRateKmPerHour(powerWatts: powerWatts, consumptionWhPerKm: consumptionWhPerKm)
        let converted = unit == .kilometers ? kmH : Int((Double(kmH) * UnitConversion.milesPerKilometer).rounded())
        let speedSuffix = unit == .kilometers ? "km/h" : "mph"
        return "+\(converted) \(speedSuffix)"
    }

    static func speed(kmH: Int, unit: DistanceUnit) -> String {
        let converted = unit == .kilometers ? kmH : Int((Double(kmH) * UnitConversion.milesPerKilometer).rounded())
        return "\(converted) \(unit == .kilometers ? "km/h" : "mph")"
    }

    static func fuelVolume(liters: Double, unit: FuelVolumeUnit) -> String {
        L10n.format("%@ %@", decimal(unit.convert(liters: liters), decimals: 1), unit.suffix)
    }

    static func fuelEconomy(lPer100Km: Double, unit: FuelEconomyUnit) -> String {
        unit.format(lPer100Km: lPer100Km)
    }

    static func energyConsumption(kwhPer100Km: Double, unit: EnergyConsumptionUnit) -> String {
        unit.format(kwhPer100Km: kwhPer100Km)
    }

    /// Locale-aware decimal, so a comma-decimal system never renders "12,3" as "12.3" (or a
    /// grouped thousands separator lands mid-number). Shared across the History dashboard's
    /// many small numeric labels.
    private struct NumberFormatKey: Hashable {
        let locale: String
        let decimals: Int
        let grouping: Bool
    }
    private static let numberFormatterLock = NSLock()
    nonisolated(unsafe) private static var numberFormatters: [NumberFormatKey: NumberFormatter] = [:]

    /// One configured formatter per (language, decimals, grouping), built once. Re-pointing a single
    /// shared formatter at a new locale and digit count on every call made ICU reconfigure each
    /// time consecutive labels differed in precision, which is what a dashboard does. Keying on the
    /// locale identifier keeps a language switch effective on the very next call.
    private static func formattedNumber(_ value: Double, decimals: Int, grouping: Bool) -> String? {
        let locale = L10n.displayLocale
        let key = NumberFormatKey(locale: locale.identifier, decimals: decimals, grouping: grouping)
        numberFormatterLock.lock()
        defer { numberFormatterLock.unlock() }
        let formatter: NumberFormatter
        if let cached = numberFormatters[key] {
            formatter = cached
        } else {
            formatter = NumberFormatter()
            formatter.numberStyle = .decimal
            formatter.locale = locale
            formatter.minimumFractionDigits = decimals
            formatter.maximumFractionDigits = decimals
            formatter.usesGroupingSeparator = grouping
            numberFormatters[key] = formatter
        }
        return formatter.string(from: NSNumber(value: value))
    }

    private static func decimal(_ value: Double, decimals: Int, grouping: Bool = false) -> String {
        formattedNumber(value, decimals: decimals, grouping: grouping) ?? String(format: "%.*f", decimals, value)
    }

    /// "12.3 kWh" with the platform's decimal separator.
    static func energyKwh(_ kwh: Double, decimals: Int = 1) -> String {
        L10n.format("%@ kWh", decimal(kwh, decimals: decimals))
    }

    /// "48.2 kW" – one decimal under 10 kW, whole numbers above; `kilowatts(watts:)` delegates here.
    static func powerKw(_ kw: Double) -> String {
        L10n.format("%@ kW", decimal(kw, decimals: kw >= 10 ? 0 : 1))
    }

    /// "+12%" / "−4%" – a real minus sign, locale digits, no separator drift.
    static func signedPercent(_ value: Double, decimals: Int = 0) -> String {
        L10n.format("%@%%", signedNumber(value, decimals: decimals))
    }

    /// Plain locale-aware decimal with no unit, e.g. a rate like "2.3".
    static func number(_ value: Double, decimals: Int = 1) -> String {
        decimal(value, decimals: decimals)
    }

    /// "92.4%", or "92,4 %" where the language puts a space before the sign.
    static func percent(_ value: Double, decimals: Int = 0) -> String {
        L10n.format("%@%%", decimal(value, decimals: decimals))
    }

    /// "16 A" – locale digits, non-breaking space before the unit.
    static func amps(_ value: Int) -> String {
        L10n.format("%@\u{00A0}A", decimal(Double(value), decimals: 0))
    }

    /// "+0.42" / "−0.42" – a signed plain number for trend slopes.
    static func signedNumber(_ value: Double, decimals: Int = 2) -> String {
        (value >= 0 ? "+" : "−") + decimal(abs(value), decimals: decimals)
    }

    /// "148.4 kg" – used for the History tab's CO₂ comparison.
    static func massKg(_ kg: Double, decimals: Int = 1) -> String {
        L10n.format("%@ kg", decimal(kg, decimals: decimals))
    }

    /// "12.34 kr" – amount then symbol, locale decimal. The symbol is passed through as-is so
    /// a session's own stored currency is honoured. A nil or empty symbol returns the bare
    /// amount, so a caller that needs a unit appends it itself.
    static func currency(_ amount: Double, symbol: String?, decimals: Int = 2) -> String {
        let value = decimal(amount, decimals: decimals)
        guard let symbol, !symbol.isEmpty else { return value }
        // A sign such as € or $ stands where the language writes it. Letters ("kr", "CHF") follow.
        if symbol.allSatisfy({ !$0.isLetter }) {
            let formatted = L10n.format("currency.symbolFirst", decimal(abs(amount), decimals: decimals), symbol)
            return amount < 0 ? "−" + formatted : formatted
        }
        return L10n.format("%@ %@", value, symbol)
    }

    /// Grouped integer, e.g. "12,000" or "12 000" depending on locale.
    static func count(_ value: Int) -> String {
        decimal(Double(value), decimals: 0, grouping: true)
    }

    static func greeting(_ name: String) -> String {
        L10n.format("%@, %@", L10n.text("Hi"), name)
    }

    static func greeting(_ name: String, languageCode: String?) -> String {
        L10n.format("%@, %@", L10n.text("Hi", languageCode: languageCode), name)
    }

    static func relativeAge(since date: Date, now: Date = Date()) -> String {
        let seconds = max(0, Int(now.timeIntervalSince(date)))
        if seconds < 60 { return L10n.text("just now") }
        if seconds < 3_600 { return L10n.format("%d min ago", seconds / 60) }
        if seconds < 86_400 { return L10n.format("%d hr ago", seconds / 3_600) }
        return L10n.format("%d d ago", seconds / 86_400)
    }

    private struct DateFormatterKey: Hashable {
        let locale: Locale
        let timeZone: TimeZone
        let dateStyle: DateFormatter.Style
        let timeStyle: DateFormatter.Style
        let hourOnly: Bool
    }

    private static let dateFormattersLock = NSLock()
    nonisolated(unsafe) private static var dateFormatters: [DateFormatterKey: DateFormatter] = [:]

    static func localizedDateFormatter(
        dateStyle: DateFormatter.Style = .none,
        timeStyle: DateFormatter.Style = .short,
        timeZone: TimeZone = .current,
        locale: Locale = L10n.clockLocale,
        hourOnly: Bool = false
    ) -> DateFormatter {
        let key = DateFormatterKey(
            locale: locale, timeZone: timeZone, dateStyle: dateStyle,
            timeStyle: timeStyle, hourOnly: hourOnly
        )
        dateFormattersLock.lock()
        defer { dateFormattersLock.unlock() }
        if let cached = dateFormatters[key] { return cached }

        let formatter = DateFormatter()
        formatter.locale = locale
        formatter.timeZone = timeZone
        if hourOnly {
            formatter.setLocalizedDateFormatFromTemplate("j")
        } else {
            formatter.dateStyle = dateStyle
            formatter.timeStyle = timeStyle
        }
        dateFormatters[key] = formatter
        return formatter
    }

    /// A date and time for reading: "17 Dec 2026, 22:52". The month is a word, so nobody has to
    /// guess which number is the day, and the order follows the Mac's region.
    static var dateTimeFormatter: DateFormatter {
        localizedDateFormatter(dateStyle: .medium, locale: AppTimeFormat.current.locale(basedOn: L10n.dateLocale))
    }

    static var dateFormatter: DateFormatter {
        localizedDateFormatter(dateStyle: .medium, timeStyle: .none, locale: L10n.dateLocale)
    }

    static var timeFormatter: DateFormatter { localizedDateFormatter() }

    static let clockTimeZone = TimeZone(secondsFromGMT: 0)!

    static func clockDate(hour: Int, minute: Int = 0) -> Date {
        Date(timeIntervalSince1970: TimeInterval(hour * 3_600 + minute * 60))
    }

    static func clockTime(hour: Int, minute: Int = 0) -> String {
        shortTime(date: clockDate(hour: hour, minute: minute), timeZone: clockTimeZone)
    }

    private static let iso8601Lock = NSLock()

    /// Shared ISO-8601 formatter for exports (previously constructed per session row).
    nonisolated(unsafe) static let iso8601: ISO8601DateFormatter = {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime]
        return formatter
    }()

    /// Thread-safe ISO-8601 formatting using the shared formatter under a lock.
    static func iso8601String(from date: Date) -> String {
        iso8601Lock.lock()
        defer { iso8601Lock.unlock() }
        return iso8601.string(from: date)
    }

    static func shortDate(date: Date) -> String {
        dateFormattersLock.lock()
        defer { dateFormattersLock.unlock() }
        let key = DateFormatterKey(
            locale: L10n.dateLocale, timeZone: .current,
            dateStyle: .medium, timeStyle: .none, hourOnly: false
        )
        let formatter: DateFormatter
        if let cached = dateFormatters[key] {
            formatter = cached
        } else {
            let created = DateFormatter()
            created.locale = key.locale
            created.timeZone = key.timeZone
            created.dateStyle = key.dateStyle
            created.timeStyle = key.timeStyle
            dateFormatters[key] = created
            formatter = created
        }
        return formatter.string(from: date)
    }

    static func shortTime(date: Date, timeZone: TimeZone = .current) -> String {
        dateFormattersLock.lock()
        defer { dateFormattersLock.unlock() }
        let key = DateFormatterKey(
            locale: L10n.clockLocale, timeZone: timeZone,
            dateStyle: .none, timeStyle: .short, hourOnly: false
        )
        let formatter: DateFormatter
        if let cached = dateFormatters[key] {
            formatter = cached
        } else {
            let created = DateFormatter()
            created.locale = key.locale
            created.timeZone = key.timeZone
            created.dateStyle = key.dateStyle
            created.timeStyle = key.timeStyle
            dateFormatters[key] = created
            formatter = created
        }
        return formatter.string(from: date)
    }

}
