import AppKit
import Foundation
import UniformTypeIdentifiers

/// Shared rendering of the charging-history CSV used by both the popover's charging card and
/// the status-item context menu (previously two verbatim copies that were drifting).
enum ChargingHistoryExport {
    static func csv(sessions: [ChargingSession], tariffPricePerKwh: Double, currencySymbol: String,
                    ratePolicy: ElectricityRatePolicy = .fixed) -> String {
        let headers = "Date,Start Battery %,End Battery %,Battery Added %,kWh Delivered,Peak Power (kW),Duration (min),Estimated Cost,Currency,Energy Source,Confidence,Sample Coverage,Summary Version,\(WallboxCSV.header.joined(separator: ","))\n"
        let rows = sessions.map { session in
            let dateStr = Format.iso8601.string(from: session.startDate)
            let price = session.resolvedCostAndCurrency(
                policy: ratePolicy, fallbackPricePerKwh: tariffPricePerKwh, fallbackCurrency: currencySymbol)
            let costStr = price.map { String(format: "%.2f", $0.amount) } ?? ""
            let currency = CSV.field(price?.currency ?? "")
            let peakKw = session.peakPowerWatts.map { String(format: "%.1f", Double($0) / 1000.0) } ?? ""
            let coverage = session.sampleCoverage.map { String(format: "%.3f", $0) } ?? ""
            let hasBattery = session.hasBatteryReading
            let start = hasBattery ? "\(session.startBatteryPercentage)" : ""
            let end = hasBattery ? "\(session.endBatteryPercentage)" : ""
            let added = hasBattery ? "\(session.percentageAdded)" : ""
            let wallbox = WallboxCSV.fields(session.wallbox).map(CSV.field).joined(separator: ",")
            return "\(dateStr),\(start),\(end),\(added),\(session.kwhDelivered),\(peakKw),\(session.durationMinutes),\(costStr),\(currency),\(session.energySource.rawValue),\(session.confidence.rawValue),\(coverage),\(session.summaryVersion),\(wallbox)"
        }.joined(separator: "\n")
        return headers + rows
    }

    @MainActor
    static func saveCSV(sessions: [ChargingSession], vin: String, tariffPricePerKwh: Double, currencySymbol: String,
                        ratePolicy: ElectricityRatePolicy = .fixed) {
        let contents = csv(sessions: sessions, tariffPricePerKwh: tariffPricePerKwh, currencySymbol: currencySymbol,
                           ratePolicy: ratePolicy)
        save(Data(contents.utf8), type: .commaSeparatedText, filename: filename(vin: vin, extension: "csv"))
    }

    @MainActor
    static func saveJSON(sessions: [ChargingSession], vin: String) {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        encoder.dateEncodingStrategy = .iso8601
        guard let data = try? encoder.encode(sessions) else { return }
        save(data, type: .json, filename: filename(vin: vin, extension: "json"))
    }

    private static func filename(vin: String, extension fileExtension: String) -> String {
        "charging_history_\(vin.prefix(8)).\(fileExtension)"
    }

    @MainActor
    private static func save(_ data: Data, type: UTType, filename: String) {
        FileExport.save(data, type: type, filename: filename) { _, error in
            guard let error else { return }
            let alert = NSAlert()
            alert.alertStyle = .critical
            alert.messageText = L10n.text("Export failed")
            alert.informativeText = "\(L10n.text("The charging history could not be written."))\n\n\(error.localizedDescription)"
            alert.addButton(withTitle: L10n.text("OK"))
            alert.runModal()
        }
    }
}
