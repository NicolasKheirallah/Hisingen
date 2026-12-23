import Foundation
@testable import HisingenSupport

/// A delimited file read as a header and rows, for imports where the reader says which column is which.
struct StatementTable: Equatable, Sendable {
    let header: [String]
    let rows: [[String]]

    static func parse(_ text: String) -> StatementTable? {
        let normalized = text.replacingOccurrences(of: "\u{FEFF}", with: "")
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
        let first = normalized.prefix { $0 != "\n" }
        let separator = ([";", ",", "\t"] as [Character]).max { a, b in
            first.count { $0 == a } < first.count { $0 == b }
        } ?? ","
        let rows = HistoryWorkbook.parseCSV(normalized, separator: separator)
            .filter { $0.contains { !$0.trimmingCharacters(in: .whitespaces).isEmpty } }
        guard let header = rows.first, header.count > 1, rows.count > 1 else { return nil }
        return StatementTable(header: header, rows: Array(rows.dropFirst()))
    }
}

enum StatementField: String, CaseIterable, Sendable, Identifiable {
    case start, end, energy, amount, currency, description

    var id: String { rawValue }

    var title: String {
        switch self {
        case .start: L10n.text("Start date and time")
        case .end: L10n.text("End date and time")
        case .energy: L10n.text("Energy (kWh)")
        case .amount: L10n.text("Amount")
        case .currency: L10n.text("Currency")
        case .description: L10n.text("Description")
        }
    }

    private var names: [String] {
        switch self {
        case .start: ["start", "started", "startdate", "starttime", "from", "date", "datum", "periodfrom", "periodstart"]
        case .end: ["end", "ended", "enddate", "endtime", "stop", "to", "periodto", "periodend"]
        case .energy: ["energykwh", "kwh", "energy", "consumption", "förbrukning", "quantity"]
        case .amount: ["amount", "total", "cost", "price", "belopp", "summa", "kostnad"]
        case .currency: ["currency", "valuta"]
        case .description: ["description", "type", "item", "text", "beskrivning", "rad", "product"]
        }
    }

    static func guess(header: [String]) -> [StatementField: Int] {
        let names = header.map { $0.lowercased().filter(\.isLetter) }
        var mapping: [StatementField: Int] = [:]
        for field in allCases {
            let exact = field.names.lazy.compactMap { names.firstIndex(of: $0) }.first
            let partial = field.names.lazy.compactMap { wanted in
                names.indices.first { names[$0].hasPrefix(wanted) && !mapping.values.contains($0) }
            }.first
            mapping[field] = exact ?? partial
        }
        return mapping
    }
}

/// One date layout for a whole file, so a day never swaps places with a month between two rows.
struct StatementDates {
    private let formatters: [(DateFormatter, hasTime: Bool)]

    init(samples: [String], timeZone: TimeZone = .current) {
        let monthFirst = samples.contains { sample in
            let parts = sample.split { !$0.isNumber }.compactMap { Int($0) }
            return sample.contains("/") && parts.count >= 2 && parts[0] <= 12 && (13...31).contains(parts[1])
        }
        let days = ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy/MM/dd", monthFirst ? "MM/dd/yyyy" : "dd/MM/yyyy", "dd-MM-yyyy"]
        formatters = days.flatMap { day in
            ["HH:mm:ss", "HH:mm", nil].map { (time: String?) in
                let formatter = DateFormatter()
                formatter.locale = Locale(identifier: "en_US_POSIX")
                formatter.timeZone = timeZone
                formatter.isLenient = false
                formatter.dateFormat = time.map { "\(day) \($0)" } ?? day
                return (formatter, time != nil)
            }
        }
    }

    func date(_ text: String) -> (date: Date, hasTime: Bool)? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.contains("T"), let date = Format.iso8601.date(from: trimmed) { return (date, true) }
        let plain = trimmed.replacingOccurrences(of: "T", with: " ")
            .split(whereSeparator: \.isWhitespace).joined(separator: " ")
        // A DateFormatter accepts "26-03-01" for a four digit year, so the year is checked first.
        guard plain.split(whereSeparator: { !$0.isNumber }).contains(where: { $0.count == 4 }) else { return nil }
        for (formatter, hasTime) in formatters {
            if let date = formatter.date(from: plain) { return (date, hasTime) }
        }
        return nil
    }
}

/// One mapped row. A date without a time covers the whole day, and an end date is inclusive.
struct StatementRow: Equatable, Sendable {
    let start: Date
    let end: Date?
    let energyKwh: Double?
    let amount: Double
    let currency: String
    let description: String

    var fingerprint: String {
        [String(Int(start.timeIntervalSince1970)), end.map { String(Int($0.timeIntervalSince1970)) } ?? "",
         energyKwh.map { String(format: "%.3f", $0) } ?? "", String(format: "%.2f", amount), currency,
         description.lowercased()].joined(separator: "|")
    }

    static func read(
        _ table: StatementTable, mapping: [StatementField: Int], defaultCurrency: String,
        timeZone: TimeZone = .current
    ) -> (rows: [StatementRow], skipped: Int) {
        func cell(_ row: [String], _ field: StatementField) -> String {
            guard let index = mapping[field], row.indices.contains(index) else { return "" }
            return row[index].trimmingCharacters(in: .whitespacesAndNewlines)
        }
        let dates = StatementDates(
            samples: table.rows.flatMap { [cell($0, .start), cell($0, .end)] }, timeZone: timeZone)
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        func nextDay(_ date: Date) -> Date { calendar.date(byAdding: .day, value: 1, to: date) ?? date }

        var rows: [StatementRow] = []
        var skipped = 0
        for row in table.rows {
            let currencyText = cell(row, .currency)
            guard let start = dates.date(cell(row, .start)),
                  let amount = JourneyLogImport.number(cell(row, .amount)),
                  let currency = chargingCurrency(currencyText.isEmpty ? defaultCurrency : currencyText) else {
                skipped += 1
                continue
            }
            var end = dates.date(cell(row, .end)).map { $0.hasTime ? $0.date : nextDay($0.date) }
            if end == nil, !start.hasTime { end = nextDay(start.date) }
            if let end, end <= start.date {
                skipped += 1
                continue
            }
            rows.append(StatementRow(
                start: start.date, end: end, energyKwh: JourneyLogImport.number(cell(row, .energy)),
                amount: amount, currency: currency, description: cell(row, .description)))
        }
        return (rows, skipped)
    }
}
