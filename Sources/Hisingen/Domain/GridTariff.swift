import Foundation

/// What the grid company charges per kWh on top of the electricity price, which Tibber's price leaves out.
///
/// A flat tariff charges one rate. A time-of-use tariff (Vattenfall's "tidstariff") charges a higher
/// rate in a high-load window and a lower one the rest of the time, so the fee depends on the clock and
/// every calculation asks for it by moment or by span instead of reading one number.
///
/// Rates are öre per kWh as written on the grid invoice, VAT included, like Tibber's price. The fixed
/// yearly fee is kept for display only: it does not depend on how much is used, so it is in no per-kWh figure.
/// Monthly power-peak capacity tariff ("effektavgift" in Sweden / capacity tiers in Norway).
///
/// Operators such as Ellevio bill a monthly fee per kW based on the average of the highest
/// hourly power peaks across distinct days in the billing month, with an optional night-time
/// discount factor (for example 50% between 22:00 and 06:00).
struct CapacityPeakTariff: Codable, Equatable, Sendable {
    /// Monthly fee in the market's currency per kW of billed peak demand (e.g. 81.25 kr/kW).
    var ratePerKw: Double
    /// How many highest distinct-day hourly peaks are averaged (e.g. 3 for Ellevio).
    var topPeaksCount: Int
    /// Multiplier applied to hourly load during night hours (`0.5` = 50% discount, `1.0` = no discount).
    var nightDiscountFactor: Double
    /// Inclusive start hour of the discounted night window (0...23, e.g. 22).
    var nightStartHour: Int
    /// Exclusive end hour of the discounted night window (0...23, e.g. 6).
    var nightEndHour: Int

    /// Ellevio AB (Sweden), 1 January to 31 May 2026: 81.25 kr/kW averaged over the 3 highest
    /// distinct-day hourly peaks, with night hours (22:00–06:00) weighted at 50%. Ellevio withdrew it for
    /// connections up to 63 A on 1 June 2026, so no preset uses it now.
    static let ellevio2026 = CapacityPeakTariff(
        ratePerKw: 81.25,
        topPeaksCount: 3,
        nightDiscountFactor: 0.5,
        nightStartHour: 22,
        nightEndHour: 6
    )

    func isNightHour(at date: Date, calendar: Calendar) -> Bool {
        let hour = calendar.component(.hour, from: date)
        if nightStartHour > nightEndHour {
            return hour >= nightStartHour || hour < nightEndHour
        }
        return hour >= nightStartHour && hour < nightEndHour
    }

    func effectiveKw(rawKw: Double, at date: Date, calendar: Calendar) -> Double {
        let clamped = max(0, rawKw.isFinite ? rawKw : 0)
        return isNightHour(at: date, calendar: calendar) ? clamped * nightDiscountFactor : clamped
    }

    /// Computes the monthly capacity-peak charge from observed hourly average powers `(date, kw)`.
    /// Takes the highest effective kW per distinct calendar day, averages the top `topPeaksCount`
    /// days (or all observed days when fewer than `topPeaksCount`), and multiplies by `ratePerKw`.
    func monthlyCost(hourlyPeaksKw: [(date: Date, kw: Double)], calendar: Calendar) -> Double {
        guard ratePerKw > 0, topPeaksCount > 0, !hourlyPeaksKw.isEmpty else { return 0 }
        var dailyMax: [DateComponents: Double] = [:]
        for sample in hourlyPeaksKw {
            let day = calendar.dateComponents([.year, .month, .day], from: sample.date)
            let eff = effectiveKw(rawKw: sample.kw, at: sample.date, calendar: calendar)
            dailyMax[day] = max(dailyMax[day] ?? 0, eff)
        }
        let sorted = dailyMax.values.sorted(by: >)
        let counted = sorted.prefix(topPeaksCount)
        guard !counted.isEmpty else { return 0 }
        let averagePeakKw = counted.reduce(0, +) / Double(counted.count)
        return averagePeakKw * ratePerKw
    }
}

/// A power-peak rule that has been replaced: it applied before `until`. `tariff` is nil for a time
/// without any peak fee.
struct CapacityPeakChange: Codable, Equatable, Sendable {
    var until: Date
    var tariff: CapacityPeakTariff?
}

/// An extra rate on top of the two-rate window, such as a summer weekend price or a winter evening
/// peak. Periods are read in the order listed and the first match wins over the high-load window.
struct TariffPeriod: Codable, Equatable, Identifiable, Sendable {
    enum Days: String, Codable, CaseIterable, Sendable {
        case all, weekdays, weekendsAndHolidays
    }

    var id = UUID().uuidString
    var months: Set<Int>
    var startHour: Int
    /// Exclusive. A value at or before `startHour` runs past midnight; equal means all day.
    var endHour: Int
    var days: Days
    var orePerKwh: Double

    static func months(from first: Int, to last: Int) -> Set<Int> {
        Set(first <= last ? Array(first...last) : Array(first...12) + Array(1...last))
    }

    func covers(month: Int, hour: Int, isFreeDay: Bool) -> Bool {
        guard months.contains(month) else { return false }
        if days == .weekdays && isFreeDay || days == .weekendsAndHolidays && !isFreeDay { return false }
        if startHour == endHour % 24 { return true }
        return startHour < endHour ? hour >= startHour && hour < endHour : hour >= startHour || hour < endHour
    }
}

struct GridTariff: Codable, Equatable, Sendable {
    enum Kind: String, Codable, CaseIterable, Sendable {
        case none
        case flat
        case vattenfallSingle
        case vattenfallTime
        /// Ellevio Sweden, main fuses up to 63 A: a fixed fee by fuse size and one transfer fee.
        case ellevioSweden
        /// Göteborg Energi Nät, houses: transfer fee and a fee on the month's three highest hours.
        case goteborgHouse
        /// Göteborg Energi Nät, apartments: transfer fee only.
        case goteborgApartment
        /// Elvia's day/night tariff, the one Norwegian preset this model can express.
        case elviaNorway
        /// Radius Elnet (Denmark) C-tariff: winter peak vs off-peak transfer fee.
        case radiusDenmark
        /// Typical German household Netzentgelte template (working price + fixed yearly base).
        case germanStandard
        /// Liander (Netherlands) household capacity-only grid tariff (0 ct/kWh transfer).
        case lianderNetherlands
        case custom
    }

    /// The market the tariff belongs to. It decides the currency, the unit the rate is written in,
    /// and which calendar the high-load window is read against. Defaults to Sweden, which is the
    /// only market this build ships published rates for.
    var region: GridTariffRegion = .sweden
    var kind: Kind
    /// Rate in the high-load window. Equal to `offPeakOrePerKwh` for a flat tariff.
    var peakOrePerKwh: Double
    var offPeakOrePerKwh: Double
    /// Months (1 to 12) in which the high-load window applies.
    var peakMonths: Set<Int>
    var peakStartHour: Int
    /// Exclusive, 1 to 24.
    var peakEndHour: Int
    /// High-load only on weekdays, and not on the public holidays the grid companies name.
    var peakWeekdaysOnly: Bool
    var fuseAmps: Int?
    var fixedKrPerYear: Double?
    /// The year a preset's prices are from, so the app can say when they are likely out of date.
    var priceYear: Int?
    /// Optional monthly power-peak capacity billing ("effektavgift") alongside the per-kWh rate.
    var capacityPeak: CapacityPeakTariff? = nil
    /// Earlier peak rules, oldest first. `capacityPeak` applies from the last one's end.
    var capacityPeakHistory: [CapacityPeakChange]? = nil
    var extraPeriods: [TariffPeriod]? = nil
    /// Rates a tariff update replaced, oldest first.
    var earlierRates: [EarlierGridRates]? = nil

    /// This tariff as it read at `date`.
    private func rates(at date: Date) -> GridTariff {
        guard let earlier = earlierRates?.first(where: { date < $0.until }) else { return self }
        var past = self
        past.earlierRates = nil
        past.peakOrePerKwh = earlier.peakOrePerKwh
        past.offPeakOrePerKwh = earlier.offPeakOrePerKwh
        past.peakMonths = earlier.peakMonths
        past.peakStartHour = earlier.peakStartHour
        past.peakEndHour = earlier.peakEndHour
        past.peakWeekdaysOnly = earlier.peakWeekdaysOnly
        past.extraPeriods = earlier.extraPeriods
        return past
    }

    /// The extra period in force at `date`. A day's kind is that of the calendar day the hour is on.
    func period(at date: Date) -> TariffPeriod? {
        guard let extraPeriods, !extraPeriods.isEmpty else { return nil }
        let calendar = region.calendar
        let parts = calendar.dateComponents([.year, .month, .day, .hour, .weekday], from: date)
        guard let month = parts.month, let hour = parts.hour, let weekday = parts.weekday else { return nil }
        let holiday = region == .sweden
            && SwedishHolidays.isNamedHoliday(year: parts.year ?? 0, month: month, day: parts.day ?? 0)
        let free = !(2...6).contains(weekday) || holiday
        return extraPeriods.first { $0.covers(month: month, hour: hour, isFreeDay: free) }
    }

    /// The peak rule in force at `date`. A later change never alters an earlier answer.
    func capacityPeak(on date: Date) -> CapacityPeakTariff? {
        if let earlier = capacityPeakHistory?.first(where: { date < $0.until }) { return earlier.tariff }
        return capacityPeak
    }

    /// This tariff with `previous`'s peak rules kept for the time before `from`.
    func keepingPeakRules(of previous: GridTariff, from: Date) -> GridTariff {
        var next = self
        guard region == previous.region else { return next }
        var history = previous.capacityPeakHistory ?? []
        if next.capacityPeak != previous.capacityPeak {
            history.removeAll { $0.until > from }
            // A second edit for the same day replaces the first; what came before it stays.
            if history.last?.until != from { history.append(CapacityPeakChange(until: from, tariff: previous.capacityPeak)) }
            if history.last?.tariff == next.capacityPeak { history.removeLast() }
        }
        next.capacityPeakHistory = history.isEmpty ? nil : history
        if next.earlierRates == nil { next.earlierRates = previous.earlierRates }
        return next
    }

    enum CodingKeys: String, CodingKey {
        case region, kind, peakOrePerKwh, offPeakOrePerKwh, peakMonths
        case peakStartHour, peakEndHour, peakWeekdaysOnly, fuseAmps, fixedKrPerYear, priceYear
        case capacityPeak, capacityPeakHistory, extraPeriods, earlierRates
    }

    static let winterMonths: Set<Int> = [1, 2, 3, 11, 12]
    static let allMonths: Set<Int> = Set(1...12)
    static let vattenfallPriceYear = 2026
    /// The fuse sizes Vattenfall publishes a fixed fee for, read off the fee table below so the
    /// picker and the prices can never disagree.
    static var vattenfallFuseSizes: [Int] { vattenfallFixedFee2026.keys.sorted() }
    /// Vattenfall Eldistribution, private fuse subscriptions, from 2026-01-01, VAT included.
    private static let vattenfallFixedFee2026: [Int: Double] = [
        16: 5_775, 20: 8_085, 25: 10_125, 35: 13_890, 50: 19_945, 63: 26_875
    ]

    static let none = GridTariff(kind: .none, peakOrePerKwh: 0, offPeakOrePerKwh: 0, peakMonths: [],
                                 peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: true)

    static func flat(orePerKwh: Double) -> GridTariff {
        let rate = max(0, orePerKwh.isFinite ? orePerKwh : 0)
        return GridTariff(kind: rate > 0 ? .flat : .none, peakOrePerKwh: rate, offPeakOrePerKwh: rate, peakMonths: [],
                          peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: true)
    }

    /// Vattenfall Eldistribution's 2026 private tariffs. E4 is the single tariff and T4 the time tariff.
    static func vattenfall(_ kind: Kind, fuseAmps: Int = 25) -> GridTariff {
        let fixed = vattenfallFixedFee2026[fuseAmps] ?? vattenfallFixedFee2026[25]
        switch kind {
        case .vattenfallTime:
            return GridTariff(kind: .vattenfallTime, peakOrePerKwh: 76.5, offPeakOrePerKwh: 30.5, peakMonths: winterMonths,
                              peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: true, fuseAmps: fuseAmps,
                              fixedKrPerYear: fixed, priceYear: vattenfallPriceYear)
        default:
            return GridTariff(kind: .vattenfallSingle, peakOrePerKwh: 44.5, offPeakOrePerKwh: 44.5, peakMonths: [],
                              peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: true, fuseAmps: fuseAmps,
                              fixedKrPerYear: fixed, priceYear: vattenfallPriceYear)
        }
    }

    static let elviaPriceYear = 2026
    /// Elvia, private customers, 2026, VAT and elavgift and Enova included, as on the invoice.
    /// Elvia's energy rate is the same in every capacity tier; only the fixed charge varies, and a
    /// fixed charge is in no per-kWh figure, so it is not carried here.
    ///
    /// The day rate runs all year, so the window lists every month. An empty month list reads as no
    /// window at all (`isTimeVarying`), which would leave the night rate on at noon.
    static func elvia() -> GridTariff {
        GridTariff(region: .norway, kind: .elviaNorway, peakOrePerKwh: 46.40, offPeakOrePerKwh: 31.40,
                   peakMonths: allMonths, peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: true,
                   priceYear: elviaPriceYear)
    }

    /// One of Ellevio's published price lists for three-phase fuses up to 63 A, VAT included.
    private struct EllevioPriceList {
        let year: Int
        let transferOrePerKwh: Double
        /// Kronor a month by main fuse.
        let monthlyFee: [Int: Double]
    }

    /// Oldest first. The 2026 list replaced the capacity tariff on 1 June 2026; the 2027 list applies
    /// from 1 January 2027.
    private static let ellevioPriceLists = [
        EllevioPriceList(year: 2026, transferOrePerKwh: 26,
                         monthlyFee: [16: 450, 20: 590, 25: 740, 35: 1_130, 50: 1_730, 63: 2_480]),
        EllevioPriceList(year: 2027, transferOrePerKwh: 27.2,
                         monthlyFee: [16: 472, 20: 619, 25: 776, 35: 1_185, 50: 1_814, 63: 2_601])
    ]

    /// Ellevio AB's household fuse tariff in the price list that applies on `date`.
    static func ellevio(fuseAmps: Int = 25, on date: Date = Date()) -> GridTariff {
        let year = GridTariffRegion.sweden.calendar.component(.year, from: date)
        let list = ellevioPriceLists.last { $0.year <= year } ?? ellevioPriceLists[0]
        let fee = list.monthlyFee[fuseAmps] ?? list.monthlyFee[25]
        return GridTariff(region: .sweden, kind: .ellevioSweden, peakOrePerKwh: list.transferOrePerKwh,
                          offPeakOrePerKwh: list.transferOrePerKwh, peakMonths: [], peakStartHour: 6,
                          peakEndHour: 22, peakWeekdaysOnly: false, fuseAmps: fuseAmps,
                          fixedKrPerYear: fee.map { $0 * 12 }, priceYear: list.year)
    }

    /// A stored Ellevio preset moved to the price list that applies on `date`. A fixed fee the reader
    /// typed over the preset's own figure is kept.
    func refreshedEllevioPreset(on date: Date) -> GridTariff {
        guard kind == .ellevioSweden, region == .sweden else { return self }
        var next = Self.ellevio(fuseAmps: fuseAmps ?? 25, on: date)
        guard capacityPeak != nil || offPeakOrePerKwh != next.offPeakOrePerKwh else { return self }
        // 4,380 kr was the fixed fee every fuse size carried under the capacity tariff.
        let published = [4_380] + Self.ellevioPriceLists.compactMap { $0.monthlyFee[fuseAmps ?? 25] }.map { $0 * 12 }
        if let fixedKrPerYear, !published.contains(fixedKrPerYear) { next.fixedKrPerYear = fixedKrPerYear }
        // Ellevio withdrew the capacity tariff on 1 June 2026; months before that keep it.
        let withdrawn = region.calendar.date(from: DateComponents(year: 2026, month: 6, day: 1)) ?? date
        return next.keepingPeakRules(of: self, from: withdrawn)
    }

    /// One of Göteborg Energi Nät's published lists for main fuses up to 63 A, VAT included. The
    /// energy tax is billed beside it, as with the other Swedish presets.
    private struct GoteborgPriceList {
        let year: Int
        let monthlyFee: Double
        let transferOrePerKwh: Double
        /// Nil where the list has no power fee.
        let krPerKw: Double?
    }

    /// Oldest first.
    private static func goteborgPriceLists(_ kind: Kind) -> [GoteborgPriceList] {
        kind == .goteborgApartment
            ? [GoteborgPriceList(year: 2026, monthlyFee: 132.5, transferOrePerKwh: 37.5, krPerKw: nil),
               GoteborgPriceList(year: 2027, monthlyFee: 140, transferOrePerKwh: 41, krPerKw: nil)]
            : [GoteborgPriceList(year: 2026, monthlyFee: 205, transferOrePerKwh: 23, krPerKw: 49),
               GoteborgPriceList(year: 2027, monthlyFee: 215, transferOrePerKwh: 24.5, krPerKw: 53)]
    }

    /// Göteborg Energi Nät's list in force on `date`, with the earlier lists kept for earlier days.
    static func goteborg(_ kind: Kind, on date: Date = Date()) -> GridTariff {
        let kind: Kind = kind == .goteborgApartment ? .goteborgApartment : .goteborgHouse
        let calendar = GridTariffRegion.sweden.calendar
        let year = calendar.component(.year, from: date)
        let lists = goteborgPriceLists(kind)
        let inForce = lists.lastIndex { $0.year <= year } ?? 0

        func peak(_ list: GoteborgPriceList) -> CapacityPeakTariff? {
            list.krPerKw.map {
                CapacityPeakTariff(ratePerKw: $0, topPeaksCount: 3, nightDiscountFactor: 1,
                                   nightStartHour: 22, nightEndHour: 6)
            }
        }
        let list = lists[inForce]
        var tariff = GridTariff(region: .sweden, kind: kind, peakOrePerKwh: list.transferOrePerKwh,
                                offPeakOrePerKwh: list.transferOrePerKwh, peakMonths: [], peakStartHour: 6,
                                peakEndHour: 22, peakWeekdaysOnly: false, fixedKrPerYear: list.monthlyFee * 12,
                                priceYear: list.year, capacityPeak: peak(list))
        for (earlier, next) in zip(lists[..<inForce], lists.dropFirst()) {
            guard let until = calendar.date(from: DateComponents(year: next.year, month: 1, day: 1)) else { continue }
            tariff.earlierRates = (tariff.earlierRates ?? []) + [EarlierGridRates(
                until: until, peakOrePerKwh: earlier.transferOrePerKwh, offPeakOrePerKwh: earlier.transferOrePerKwh,
                peakMonths: [], peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: false, extraPeriods: nil)]
            if peak(earlier) != peak(next) {
                tariff.capacityPeakHistory = (tariff.capacityPeakHistory ?? []) + [CapacityPeakChange(until: until, tariff: peak(earlier))]
            }
        }
        return tariff
    }

    /// A stored Göteborg preset moved to the list that applies on `date`. A fixed fee the reader
    /// typed over the preset's own figure is kept.
    func refreshedGoteborgPreset(on date: Date) -> GridTariff {
        guard kind == .goteborgHouse || kind == .goteborgApartment, region == .sweden else { return self }
        var next = Self.goteborg(kind, on: date)
        guard let priceYear, let newYear = next.priceYear, newYear > priceYear else { return self }
        let published = Self.goteborgPriceLists(kind).map { $0.monthlyFee * 12 }
        if let fixedKrPerYear, !published.contains(fixedKrPerYear) { next.fixedKrPerYear = fixedKrPerYear }
        return next
    }

    static let radiusPriceYear = 2026
    /// Radius Elnet A/S (Denmark), C-customer winter peak (17:00–21:00) vs off-peak, VAT included.
    static func radiusDenmark() -> GridTariff {
        GridTariff(region: .denmark, kind: .radiusDenmark, peakOrePerKwh: 121.0, offPeakOrePerKwh: 24.0,
                   peakMonths: [1, 2, 3, 10, 11, 12], peakStartHour: 17, peakEndHour: 21,
                   peakWeekdaysOnly: false, priceYear: radiusPriceYear)
    }

    static let germanStandardPriceYear = 2026
    /// Reference German household Netzentgelte template (working price ct/kWh, VAT included).
    static func germanStandard() -> GridTariff {
        GridTariff(region: .germany, kind: .germanStandard, peakOrePerKwh: 10.5, offPeakOrePerKwh: 10.5,
                   peakMonths: [], peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: false,
                   fixedKrPerYear: 120, priceYear: germanStandardPriceYear)
    }

    static let lianderPriceYear = 2026
    /// Liander N.V. (Netherlands) 3×25 A household capacity-based tariff (0 ct/kWh variable transfer).
    static func lianderNetherlands() -> GridTariff {
        GridTariff(region: .netherlands, kind: .lianderNetherlands, peakOrePerKwh: 0, offPeakOrePerKwh: 0,
                   peakMonths: [], peakStartHour: 6, peakEndHour: 22, peakWeekdaysOnly: false,
                   fixedKrPerYear: 465, priceYear: lianderPriceYear)
    }

    /// A preset carries published rates for its market. The Vattenfall presets are Sweden's, so a
    /// tariff moved to another market is no longer a preset and is edited as a custom one.
    /// A Vattenfall preset belongs to Sweden. A tariff that carries one in a market without published
    /// rates — a restore or import from another build, say — is not a preset anywhere, and its figures
    /// are Swedish öre, so it is read as the reader's own numbers with the money cleared.
    var normalizedForMarket: GridTariff {
        guard !isPreset, kind == .vattenfallSingle || kind == .vattenfallTime || kind == .ellevioSweden
                || kind == .goteborgHouse || kind == .goteborgApartment
                || kind == .elviaNorway || kind == .radiusDenmark || kind == .germanStandard || kind == .lianderNetherlands
        else { return self }
        var next = self
        next.kind = .custom
        next.priceYear = nil
        next.peakOrePerKwh = 0
        next.offPeakOrePerKwh = 0
        next.fixedKrPerYear = nil
        next.capacityPeak = nil
        next.capacityPeakHistory = nil
        next.extraPeriods = nil
        next.earlierRates = nil
        return next
    }

    /// The grid operator whose published price list a preset is, or `nil` when the figures were
    /// entered by the reader.
    var presetOperatorName: String? {
        guard isPreset else { return nil }
        switch kind {
        case .vattenfallSingle, .vattenfallTime: return "Vattenfall Eldistribution AB"
        case .ellevioSweden: return "Ellevio AB"
        case .goteborgHouse, .goteborgApartment: return "Göteborg Energi Nät AB"
        case .elviaNorway: return "Elvia AS"
        case .radiusDenmark: return "Radius Elnet A/S"
        case .germanStandard: return "German Netzentgelte"
        case .lianderNetherlands: return "Liander N.V."
        default: return nil
        }
    }

    /// Whether the home's grid company is the operator this preset belongs to. A company nobody
    /// told us about matches, because a missing answer is not evidence of a mismatch.
    ///
    /// The brand word is compared rather than the whole name, so "Vattenfall AB" and
    /// "Vattenfall Eldistribution AB" agree while "Ellevio AB" does not.
    func belongsToGridCompany(_ company: String?) -> Bool {
        guard let name = presetOperatorName else { return true }
        guard let company, !company.isEmpty else { return true }
        let brand = name.split(separator: " ").first.map(String.init) ?? name
        return company.localizedCaseInsensitiveContains(brand)
    }

    /// The same tariff read in another market. The window, the months and the weekday rule are kept,
    /// because they are the part that costs effort to re-enter. The rates and the fixed fee are cleared,
    /// because they are written in the market's own currency and would otherwise be read as a different
    /// number. A Vattenfall preset belongs to Sweden, so elsewhere it becomes the reader's own figures.
    func moved(to region: GridTariffRegion) -> GridTariff {
        guard region != self.region else { return self }
        var next = self
        next.region = region
        // Another currency: the earlier rules and extra rates say nothing here.
        next.capacityPeakHistory = nil
        next.extraPeriods = nil
        next.earlierRates = nil
        next.peakOrePerKwh = 0
        next.offPeakOrePerKwh = 0
        next.fixedKrPerYear = nil
        if next.kind == .vattenfallSingle || next.kind == .vattenfallTime || next.kind == .ellevioSweden
            || next.kind == .goteborgHouse || next.kind == .goteborgApartment
            || next.kind == .elviaNorway || next.kind == .radiusDenmark
            || next.kind == .germanStandard || next.kind == .lianderNetherlands {
            next.kind = .custom
            next.priceYear = nil
            next.capacityPeak = nil
        }
        return next
    }

    var isPreset: Bool {
        switch kind {
        case .vattenfallSingle, .vattenfallTime, .ellevioSweden, .goteborgHouse, .goteborgApartment:
            return region == .sweden
        case .elviaNorway: return region == .norway
        case .radiusDenmark: return region == .denmark
        case .germanStandard: return region == .germany
        case .lianderNetherlands: return region == .netherlands
        default: return false
        }
    }

    /// A fee is set somewhere in the tariff.
    var hasFee: Bool {
        peakOrePerKwh > 0 || offPeakOrePerKwh > 0 || (extraPeriods ?? []).contains { $0.orePerKwh > 0 }
    }

    /// The rate really changes with the clock. A window with no months, no hours or the same rate in
    /// both is a flat tariff whatever it is called.
    var isTimeVarying: Bool {
        extraPeriods?.isEmpty == false || isTwoRate || earlierRates?.isEmpty == false
    }

    private var isTwoRate: Bool {
        peakOrePerKwh != offPeakOrePerKwh && !peakMonths.isEmpty && peakStartHour < peakEndHour
    }

    // MARK: Fee at a moment

    /// The calendar the window is read against. It comes from the market, not from the Mac, so a
    /// travelling reader still gets the grid company's own clock.
    private var calendar: Calendar { region.calendar }

    func isPeak(at date: Date) -> Bool {
        if earlierRates?.contains(where: { date < $0.until }) == true { return rates(at: date).isPeak(at: date) }
        guard isTwoRate else { return false }
        let calendar = self.calendar
        let parts = calendar.dateComponents([.year, .month, .day, .hour, .weekday], from: date)
        guard let month = parts.month, peakMonths.contains(month),
              let hour = parts.hour, hour >= peakStartHour, hour < peakEndHour else { return false }
        if peakWeekdaysOnly {
            guard let weekday = parts.weekday, (2...6).contains(weekday) else { return false }
            // Only Sweden's public holidays are known. Another market keeps the weekday rule alone,
            // because dropping a real high-load day costs more than keeping a holiday one.
            if region == .sweden,
               SwedishHolidays.isNamedHoliday(year: parts.year ?? 0, month: month, day: parts.day ?? 0) { return false }
        }
        return true
    }

    /// The market's currency units per kWh at one instant.
    func feePerKwh(at date: Date) -> Double {
        let tariff = rates(at: date)
        return (tariff.period(at: date)?.orePerKwh
            ?? (tariff.isPeak(at: date) ? tariff.peakOrePerKwh : tariff.offPeakOrePerKwh)) / 100
    }

    /// The market's currency units per kWh averaged over `[start, end)` by time, split at each full hour
    /// because the window's edges are whole hours. For an instant (`end <= start`) it is the fee at `start`.
    func averageFeePerKwh(from start: Date, to end: Date) -> Double {
        guard isTimeVarying else { return offPeakOrePerKwh / 100 }
        guard end > start else { return feePerKwh(at: start) }
        let calendar = self.calendar
        var weighted = 0.0
        var cursor = start
        while cursor < end {
            let hourEnd = calendar.dateInterval(of: .hour, for: cursor)?.end ?? cursor.addingTimeInterval(3_600)
            let segmentEnd = min(max(hourEnd, cursor.addingTimeInterval(1)), end)
            weighted += segmentEnd.timeIntervalSince(cursor) * feePerKwh(at: cursor)
            cursor = segmentEnd
        }
        return weighted / end.timeIntervalSince(start)
    }

    /// The next instant the rate changes, within two weeks, or `nil` when it does not.
    func nextChange(after date: Date) -> Date? {
        guard isTimeVarying else { return nil }
        let calendar = self.calendar
        let current = feePerKwh(at: date)
        var cursor = calendar.dateInterval(of: .hour, for: date)?.end ?? date.addingTimeInterval(3_600)
        let limit = date.addingTimeInterval(14 * 86_400)
        while cursor < limit {
            if feePerKwh(at: cursor) != current { return cursor }
            cursor = calendar.dateInterval(of: .hour, for: cursor)?.end ?? cursor.addingTimeInterval(3_600)
        }
        return nil
    }

    /// The prices are from before the current year, so they may be out of date.
    func isStale(at date: Date = Date()) -> Bool {
        guard let priceYear else { return false }
        return calendar.component(.year, from: date) > priceYear
    }
}

/// The public holidays that Swedish grid companies leave out of high-load time when they fall on a weekday.
/// Only weekday-relevant days are listed: Easter Sunday, Whit Sunday and Midsummer Day always fall
/// on a weekend, and `isPeak` short-circuits weekends before consulting this list.
enum SwedishHolidays {
    static func isNamedHoliday(year: Int, month: Int, day: Int) -> Bool {
        switch (month, day) {
        case (1, 1), (1, 6), (5, 1), (6, 6), (12, 24), (12, 25), (12, 26), (12, 31): return true
        default: break
        }
        let calendar = MarketCalendar.stockholm
        if month == 6, (19...25).contains(day),
           let date = calendar.date(from: DateComponents(year: year, month: 6, day: day, hour: 12)),
           calendar.component(.weekday, from: date) == 6 {
            return true
        }
        let easter = easterSunday(year: year)
        guard let sunday = easter else { return false }
        // Good Friday (-2), Easter Monday (+1), and Ascension Day (+39).
        for offset in [-2, 1, 39] {
            guard let date = calendar.date(byAdding: .day, value: offset, to: sunday) else { continue }
            let parts = calendar.dateComponents([.month, .day], from: date)
            if parts.month == month, parts.day == day { return true }
        }
        return false
    }

    /// Easter Sunday in the Gregorian calendar (the anonymous Gregorian algorithm).
    static func easterSunday(year: Int) -> Date? {
        guard year > 1582 else { return nil }
        let a = year % 19, b = year / 100, c = year % 100
        let d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3
        let h = (19 * a + b - d - g + 15) % 30
        let i = c / 4, k = c % 4
        let l = (32 + 2 * e + 2 * i - h - k) % 7
        let m = (a + 11 * h + 22 * l) / 451
        let month = (h + l - 7 * m + 114) / 31
        let day = (h + l - 7 * m + 114) % 31 + 1
        return MarketCalendar.stockholm.date(from: DateComponents(year: year, month: month, day: day, hour: 12))
    }
}

/// Which of two grid tariffs costs less for the hours Tibber has readings for.
struct TariffComparison: Equatable, Sendable {
    var days: Int
    var kwh: Double
    /// The part of the energy used in the time tariff's high-load window, 0 to 1.
    var highLoadShare: Double
    var singleSek: Double
    var timeSek: Double

    var timeTariffIsCheaper: Bool { timeSek < singleSek }
    var differenceSek: Double { abs(singleSek - timeSek) }
}

enum TariffAdvisor {
    /// Transfer fees only, for exactly the hours given. A short window of one season says little about a
    /// year, so the caller shows it as what it is: a look at those days.
    static func compare(hours: [TibberConsumptionHour], single: GridTariff, time: GridTariff) -> TariffComparison? {
        let metered = hours.filter { $0.end > $0.start && $0.kwh.isFinite && $0.kwh > 0 }
        guard !metered.isEmpty else { return nil }
        let calendar = MarketCalendar.stockholm
        var kwh = 0.0, peakKwh = 0.0, singleSek = 0.0, timeSek = 0.0
        var days = Set<Date>()
        for hour in metered {
            kwh += hour.kwh
            singleSek += hour.kwh * single.averageFeePerKwh(from: hour.start, to: hour.end)
            timeSek += hour.kwh * time.averageFeePerKwh(from: hour.start, to: hour.end)
            if time.isPeak(at: hour.start) { peakKwh += hour.kwh }
            days.insert(calendar.startOfDay(for: hour.start))
        }
        return TariffComparison(days: days.count, kwh: kwh, highLoadShare: kwh > 0 ? peakKwh / kwh : 0,
                                singleSek: singleSek, timeSek: timeSek)
    }
}

extension GridTariff {
    /// Reads a stored tariff. The market is optional so a tariff saved before the country picker
    /// existed keeps its rates, instead of failing to decode and being dropped by the store.
    init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        region = try container.decodeIfPresent(GridTariffRegion.self, forKey: .region) ?? .sweden
        kind = try container.decode(Kind.self, forKey: .kind)
        peakOrePerKwh = try container.decode(Double.self, forKey: .peakOrePerKwh)
        offPeakOrePerKwh = try container.decode(Double.self, forKey: .offPeakOrePerKwh)
        let storedMonths = try container.decode(Set<Int>.self, forKey: .peakMonths)
        // Earlier builds saved the Elvia preset with no months, which switched its day rate off.
        // The preset has no month picker, so an empty list there is that bug, not a choice.
        peakMonths = kind == .elviaNorway && storedMonths.isEmpty ? Self.allMonths : storedMonths
        peakStartHour = try container.decode(Int.self, forKey: .peakStartHour)
        peakEndHour = try container.decode(Int.self, forKey: .peakEndHour)
        peakWeekdaysOnly = try container.decode(Bool.self, forKey: .peakWeekdaysOnly)
        fuseAmps = try container.decodeIfPresent(Int.self, forKey: .fuseAmps)
        fixedKrPerYear = try container.decodeIfPresent(Double.self, forKey: .fixedKrPerYear)
        priceYear = try container.decodeIfPresent(Int.self, forKey: .priceYear)
        capacityPeak = try container.decodeIfPresent(CapacityPeakTariff.self, forKey: .capacityPeak)
        capacityPeakHistory = try container.decodeIfPresent([CapacityPeakChange].self, forKey: .capacityPeakHistory)
        extraPeriods = try container.decodeIfPresent([TariffPeriod].self, forKey: .extraPeriods)
        earlierRates = try container.decodeIfPresent([EarlierGridRates].self, forKey: .earlierRates)
        self = refreshedEllevioPreset(on: Date()).refreshedGoteborgPreset(on: Date())
    }
}
