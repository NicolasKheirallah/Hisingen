import Foundation
@testable import HisingenSupport

extension CSV {
    static let tripHistoryHeader = [
        "Trip ID", "VIN", "Started At", "Ended At", "Duration (min)", "Distance (km)",
        "Average Consumption", "Ambient Temperature (C)", "Start Latitude", "Start Longitude",
        "End Latitude", "End Longitude", "Consumption Source"
    ].joined(separator: ",")

    static let chargingHistoryHeader = ([
        "Session ID", "VIN", "Started At", "Ended At", "Start SoC (%)", "End SoC (%)",
        "Estimated Energy Added (kWh)", "Observed Peak Power (kW)", "Sample Average Power (kW)",
        "Location", "Lifecycle", "Completion Reason", "Energy Source", "Confidence",
        "Sample Coverage", "Usable Capacity (kWh)", "Day Tariff", "Night Tariff Enabled",
        "Night Tariff", "Night Start Hour", "Night End Hour", "Estimated Cost", "Currency",
        "Target SoC", "Summary Version"
    ] + WallboxCSV.header).joined(separator: ",")
}
