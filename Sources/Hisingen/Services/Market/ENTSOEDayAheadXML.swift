import Foundation
@testable import HisingenDomain

final class ENTSOEDayAheadXML: NSObject, XMLParserDelegate {
    /// The client asks for two local delivery days in one A44 call, and a delivery day runs 23
    /// to 25 hours across a clock change, so a single Period may span 49 hours. A longer Period
    /// is not the requested window and is rejected rather than expanded.
    static let maxPeriodDuration: TimeInterval = 50 * 3_600

    private struct Period {
        var start: Date?
        var end: Date?
        var step: TimeInterval?
        var prices: [Int: Double] = [:]

        /// Expands one Period into slots. `nil` means the Period header cannot be read, and a
        /// dropped Period would leave a hole the planner could plan straight through.
        func points(repeating: Bool) -> [ElectricityPricePoint]? {
            guard let start, let end, let step else { return nil }
            let duration = end.timeIntervalSince(start)
            guard duration > 0, duration <= ENTSOEDayAheadXML.maxPeriodDuration,
                  duration.truncatingRemainder(dividingBy: step) == 0 else { return nil }
            let count = Int(duration / step)
            var previous: Double?
            return (1...count).compactMap { position in
                previous = prices[position] ?? (repeating ? previous : nil)
                guard let price = previous else { return nil }
                let from = start.addingTimeInterval(Double(position - 1) * step)
                return ElectricityPricePoint(startDate: from, endDate: from.addingTimeInterval(step),
                                             sekPerKwh: price / 1_000)
            }
        }
    }

    private struct Series {
        var currency = ""
        var unit = ""
        var incoming = ""
        var outgoing = ""
        var curve = ""
        var periods: [Period] = []
    }

    private var root = ""
    private var type = ""
    private var depth = 0
    private var text = ""
    private var series: Series?
    private var period: Period?
    private var point: (position: Int?, price: Double?) = (nil, nil)
    private var allSeries: [Series] = []
    private let dates = ISO8601DateFormatter()

    static func parse(_ data: Data, matching eic: String) -> EuropeanSpotPrices? {
        guard data.count <= 2_000_000, let xml = String(data: data, encoding: .utf8),
              !xml.contains("<!DOCTYPE") else { return nil }
        let decoder = ENTSOEDayAheadXML()
        let parser = XMLParser(data: data)
        parser.shouldResolveExternalEntities = false
        parser.shouldProcessNamespaces = true
        parser.delegate = decoder
        guard parser.parse(), decoder.root == "Publication_MarketDocument", decoder.type == "A44" else { return nil }
        let matching = decoder.allSeries.filter {
            $0.incoming == eic && $0.outgoing == eic && $0.unit == "MWH"
                && ["A01", "A03"].contains($0.curve)
        }
        let currencies = Set(matching.map(\.currency))
        guard currencies.count == 1, let currency = currencies.first,
              Locale.Currency.isoCurrencies.contains(where: { $0.identifier == currency }) else { return nil }
        var byStart: [Date: ElectricityPricePoint] = [:]
        for series in matching {
            for period in series.periods {
                guard let expanded = period.points(repeating: series.curve == "A03") else { return nil }
                for point in expanded {
                    if let prior = byStart[point.startDate], prior != point { return nil }
                    byStart[point.startDate] = point
                }
            }
        }
        let points = byStart.values.sorted { $0.startDate < $1.startDate }
        guard !points.isEmpty, zip(points, points.dropFirst()).allSatisfy({ pair in pair.0.endDate <= pair.1.startDate }) else { return nil }
        return EuropeanSpotPrices(points: points, currency: currency)
    }

    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?,
                qualifiedName: String?, attributes: [String: String]) {
        depth += 1
        text = ""
        if depth == 1 { root = name }
        switch name {
        case "TimeSeries": series = Series()
        case "Period": period = Period()
        case "Point": point = (nil, nil)
        default: break
        }
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) { text += string }

    func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
        let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        switch name {
        case "type" where depth == 2: type = value
        case "currency_Unit.name": series?.currency = value
        case "price_Measure_Unit.name": series?.unit = value
        case "in_Domain.mRID": series?.incoming = value
        case "out_Domain.mRID": series?.outgoing = value
        case "curveType": series?.curve = value
        case "start": period?.start = date(from: value)
        case "end": period?.end = date(from: value)
        case "resolution": period?.step = ["PT15M": 900, "PT30M": 1_800, "PT60M": 3_600, "PT1H": 3_600][value]
        case "position": point.position = Int(value)
        case "price.amount": point.price = Double(value)
        case "Point":
            if let position = point.position, position > 0, let price = point.price, price.isFinite {
                if let existing = period?.prices[position], existing != price { parser.abortParsing(); break }
                period?.prices[position] = price
            }
        case "Period":
            if let period { series?.periods.append(period) }
            period = nil
        case "TimeSeries":
            if let series { allSeries.append(series) }
            series = nil
        default: break
        }
        depth -= 1
        text = ""
    }

    private func date(from value: String) -> Date? {
        if let date = dates.date(from: value) { return date }
        guard value.count == 17, value.hasSuffix("Z") else { return nil }
        return dates.date(from: String(value.dropLast()) + ":00Z")
    }
}
