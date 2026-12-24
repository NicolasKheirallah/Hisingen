import Foundation
@testable import HisingenSupport

/// A question about the local history, reduced to the two filters that answer it.
///
/// Nothing here reads or computes a figure. The text only chooses filters, so a question and the
/// pickers always give the same answer, and a part that is not understood stays nil.
struct HistoryQuery: Equatable, Sendable {
    enum Metric: String, CaseIterable, Sendable {
        case distance, trips, charges, energy, cost

        var title: String {
            switch self {
            case .distance: return L10n.text("Distance")
            case .trips: return L10n.text("Trips")
            case .charges: return L10n.text("Charges")
            case .energy: return L10n.text("Energy Delivered")
            case .cost: return L10n.text("Charging Cost")
            }
        }

        /// Comma-separated words that ask for this figure, translated as a list.
        fileprivate var words: String {
            switch self {
            case .distance: return "distance,how far,drive,drove,driven,kilometer,kilometre,miles"
            case .trips: return "trip,journey,drives"
            case .charges: return "how many charges,charging sessions,times did i charge,how often did i charge"
            case .energy: return "energy,kwh,how much did i charge"
            case .cost: return "cost,spend,spent,pay,paid,price,money"
            }
        }
    }

    enum Span: Hashable, Sendable {
        case today, thisWeek, lastWeek, thisMonth, lastMonth, last30Days, thisYear, lastYear
        case month(Int, year: Int)
        case year(Int)

        static let fixed: [Span] = [.today, .thisWeek, .lastWeek, .thisMonth, .lastMonth, .last30Days,
                                    .thisYear, .lastYear]

        func interval(now: Date, calendar: Calendar = .current) -> DateInterval {
            func whole(_ component: Calendar.Component, _ date: Date) -> DateInterval {
                calendar.dateInterval(of: component, for: date) ?? DateInterval(start: date, duration: 0)
            }
            func back(_ component: Calendar.Component) -> DateInterval {
                let start = whole(component, now).start
                return whole(component, calendar.date(byAdding: component, value: -1, to: start) ?? start)
            }
            switch self {
            case .today: return whole(.day, now)
            case .thisWeek: return whole(.weekOfYear, now)
            case .lastWeek: return back(.weekOfYear)
            case .thisMonth: return whole(.month, now)
            case .lastMonth: return back(.month)
            case .last30Days:
                let end = whole(.day, now).end
                return DateInterval(start: calendar.date(byAdding: .day, value: -30, to: end) ?? end, end: end)
            case .thisYear: return whole(.year, now)
            case .lastYear: return back(.year)
            case .month(let month, let year):
                return whole(.month, calendar.date(from: DateComponents(year: year, month: month, day: 1)) ?? now)
            case .year(let year):
                return whole(.year, calendar.date(from: DateComponents(year: year, month: 1, day: 1)) ?? now)
            }
        }

        var title: String {
            switch self {
            case .today: return L10n.text("Today")
            case .thisWeek: return L10n.text("This week")
            case .lastWeek: return L10n.text("Last week")
            case .thisMonth: return L10n.text("This month")
            case .lastMonth: return L10n.text("Last month")
            case .last30Days: return L10n.text("Last 30 days")
            case .thisYear: return L10n.text("This year")
            case .lastYear: return L10n.text("Last year")
            case .month(let month, let year):
                let formatter = DateFormatter()
                formatter.locale = L10n.displayLocale
                formatter.setLocalizedDateFormatFromTemplate("MMMM yyyy")
                let date = Calendar.current.date(from: DateComponents(year: year, month: month, day: 1))
                return date.map(formatter.string) ?? "\(year)"
            case .year(let year): return String(year)
            }
        }

        fileprivate var words: String? {
            switch self {
            case .today: return "today"
            case .thisWeek: return "this week"
            case .lastWeek: return "last week,past week"
            case .thisMonth: return "this month"
            case .lastMonth: return "last month"
            case .last30Days: return "last 30 days,past 30 days"
            case .thisYear: return "this year"
            case .lastYear: return "last year"
            case .month, .year: return nil
            }
        }
    }

    var metric: Metric?
    var span: Span?
    /// The question asks for something the two filters cannot express, such as an average or a
    /// place. Answering with a total would look like an answer to it.
    var unsupported = false

    private static let unsupportedWords =
        "average,longest,shortest,most,least,cheapest,expensive,per ,at home,at work,private,business,compare"

    static func parse(_ question: String, now: Date = Date(), calendar: Calendar = .current) -> HistoryQuery {
        let text = normalized(question)
        func says(_ words: String) -> Bool {
            // English is always understood beside the display language.
            "\(words),\(L10n.text(words))".split(separator: ",").contains { contains(text, String($0)) }
        }
        var query = HistoryQuery()
        query.unsupported = says(unsupportedWords)
        query.metric = [Metric.cost, .charges, .energy, .trips, .distance].first { says($0.words) }
        query.span = Span.fixed.first { $0.words.map(says) ?? false }
        if query.span == nil { query.span = namedSpan(text, now: now, calendar: calendar) }
        return query
    }

    /// A month name or a four-digit year. A month without a year is the latest one that started.
    private static func namedSpan(_ text: String, now: Date, calendar: Calendar) -> Span? {
        let year = text.split(separator: " ").compactMap { Int($0.prefix(4)) }.first { (2000...2100).contains($0) }
        let formatter = DateFormatter()
        for locale in [L10n.displayLocale, Locale(identifier: "en_US_POSIX")] {
            formatter.locale = locale
            for names in [formatter.monthSymbols, formatter.standaloneMonthSymbols] {
                guard let index = names?.firstIndex(where: { contains(text, $0) }) else { continue }
                let month = index + 1
                let today = calendar.dateComponents([.year, .month], from: now)
                let latest = (today.year ?? 0) - (month > (today.month ?? 12) ? 1 : 0)
                return .month(month, year: year ?? latest)
            }
        }
        return year.map(Span.year)
    }

    private static func normalized(_ text: String) -> String {
        " " + text.lowercased()
            .components(separatedBy: CharacterSet.alphanumerics.inverted)
            .filter { !$0.isEmpty }
            .joined(separator: " ") + " "
    }

    /// Words match from their start, so plurals and endings pass. Chinese has no spaces between
    /// words, so it matches anywhere.
    private static func contains(_ text: String, _ phrase: String) -> Bool {
        let trailingSpace = phrase.hasSuffix(" ")
        let needle = normalized(phrase).trimmingCharacters(in: .whitespaces)
        guard !needle.isEmpty else { return false }
        if needle.unicodeScalars.contains(where: { $0.value >= 0x2E80 }) { return text.contains(needle) }
        return text.contains(" " + needle + (trailingSpace ? " " : ""))
    }
}

/// The figure and the records behind it, taken from the same report the History card prints.
struct HistoryQueryAnswer: Equatable, Sendable {
    let figure: String
    let records: [String]
    let note: String?

    init(metric: HistoryQuery.Metric, report: PeriodReportInput) {
        let unit = report.distanceUnit
        let symbol = report.currencySymbol
        func day(_ date: Date) -> String { Format.shortDate(date: date) }
        let none = L10n.text("Not reported")
        var note: String?
        switch metric {
        case .distance, .trips:
            figure = metric == .trips ? "\(report.trips.count)"
                : report.trips.isEmpty ? none : Format.distance(km: report.distanceKm, decimals: 0, unit: unit)
            records = report.trips.map {
                "\(day($0.endedAt)) · \(Format.distance(km: $0.distanceKm, decimals: 1, unit: unit))"
            }
        case .charges, .energy:
            figure = metric == .charges ? "\(report.charges.count)"
                : report.charges.isEmpty ? none : Format.energyKwh(report.chargingEnergyKwh)
            records = report.charges.map { "\(day($0.startedAt)) · \(Format.energyKwh($0.energyKwh))" }
        case .cost:
            let known = report.chargingCostCoverage
            figure = known == 0 ? none : Format.currency(report.chargingCost, symbol: symbol)
            records = report.charges.map {
                "\(day($0.startedAt)) · \($0.cost.map { Format.currency($0, symbol: symbol) } ?? none)"
            }
            if !report.charges.isEmpty, known < report.charges.count {
                note = L10n.format("Cost known for %d of %d charges.", known, report.charges.count)
            }
        }
        if report.incompleteHistory {
            note = [note, L10n.text("Incomplete history")].compactMap { $0 }.joined(separator: " ")
        }
        self.note = note
    }
}
