import AppKit
import Foundation
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

extension ChargingHistoryExport {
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

    @MainActor
    static func filename(vin: String, extension fileExtension: String,
                         preferences: PreferencesStore = .shared) -> String {
        "charging_history_\(preferences.exportVINComponent(vin)).\(fileExtension)"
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
