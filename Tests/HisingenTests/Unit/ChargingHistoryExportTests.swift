import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Consolidated Export Helpers")
struct ChargingHistoryExportTests {
    @Test("CSV export renders one row per session with stable column order")
    func testCSVShape() {
        let session = ChargingSession(
            id: UUID(),
            vin: "YSMTEST0000000001",
            startDate: Date(timeIntervalSince1970: 1_700_000_000),
            endDate: Date(timeIntervalSince1970: 1_700_003_600),
            startBatteryPercentage: 40,
            endBatteryPercentage: 80,
            kwhDelivered: 12.5,
            peakPowerWatts: 11_000,
            cost: nil,
            targetPercentage: nil,
            samples: []
        )
        let csv = ChargingHistoryExport.csv(sessions: [session], tariffPricePerKwh: 2, currencySymbol: "kr")
        let lines = csv.split(separator: "\n").map(String.init)
        #expect(lines.count == 2)
        #expect(lines[0].hasPrefix("Date,Start Battery %,End Battery %,Battery Added %,kWh Delivered,Peak Power (kW),Duration (min),Estimated Cost,Currency,Energy Source,Confidence,Sample Coverage,Summary Version,Charger Energy (kWh)"))
        let cells = lines[1].split(separator: ",", omittingEmptySubsequences: false).map(String.init)
        #expect(cells.count == 13 + WallboxCSV.header.count)
        #expect(cells[1] == "40.0")
        #expect(cells[2] == "80.0")
        #expect(cells[3] == "40.0")
        #expect(cells[4] == "12.5")
        #expect(cells[8] == "kr")
        #expect(cells[9] == "legacy_estimate")
        #expect(cells[10] == "low")
        #expect(cells[12] == "1")
    }

    @Test(arguments: ["EUR", nil] as [String?])
    func csvPairsWallboxAmountWithOnlyItsOwnCurrency(currency: String?) {
        let start = Date(timeIntervalSince1970: 1_700_000_000)
        let wallbox = WallboxMeasurement(
            chargerID: "charger", sessionKey: "session", keyKind: "vendor", energyKwh: 12,
            energySource: "fixture", measuredAt: start, cost: 4, costAssumptions: [], currency: currency)
        let session = ChargingSession(
            id: UUID(), vin: "YSMTEST0000000001", startDate: start, endDate: start.addingTimeInterval(3_600),
            startBatteryPercentage: 40, endBatteryPercentage: 80, kwhDelivered: 10,
            peakPowerWatts: 11_000, cost: 25, targetPercentage: nil, samples: [],
            currencySymbol: "kr", wallbox: wallbox)

        let csv = ChargingHistoryExport.csv(sessions: [session], tariffPricePerKwh: 2, currencySymbol: "kr")
        let cells = csv.split(separator: "\n")[1].split(separator: ",", omittingEmptySubsequences: false)
        #expect(cells[7] == "4.00")
        #expect(cells[8] == (currency == nil ? "" : "€"))
    }

    @Test("Unit conversion constants agree with DistanceUnit behaviour")
    func testUnitConversionConstants() {
        // The shared factor must match the enum's own conversion table.
        let km = 100
        let viaUnit = Double(DistanceUnit.miles.convert(km: km))
        let viaConstant = Double(km) * UnitConversion.kilometersPerMile
        #expect(abs(viaUnit - viaConstant.rounded()) < 0.5)
    }
}
