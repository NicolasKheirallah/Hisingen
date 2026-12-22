import Foundation
@testable import HisingenSupport

/// A chart that can be drawn in more than one way. The reader's choice is kept per chart.
enum LogChart: String, CaseIterable, Sendable {
    case drivingPatterns = "driving-patterns"
    case distance
    case consumption
    case fuelConsumption = "fuel-consumption"
    case temperature
    case adjustedConsumption = "adjusted-consumption"
    case odometer
    case monthlyMileage = "monthly-mileage"
    case chargingCurve = "charging-curve"
    case monthlyCharging = "monthly-charging"
    case locations
    case batteryLevel = "battery-level"
    case batteryHealth = "battery-health"
    case energyUse = "energy-use"
    case tyres
    case airQuality = "air-quality"
    case cabinTemperature = "cabin-temperature"
    case electricityPrice = "electricity-price"
    case fuelEconomy = "fuel-economy"
    case fuelPrice = "fuel-price"
    case coverage
    case signal
    case houseEnergy = "house-energy"

    var storageKey: String { "chart_view_\(rawValue)" }

    static var storageKeys: [String] { allCases.map(\.storageKey) }

    /// The first view is the chart's original drawing.
    var views: [LogChartView] {
        switch self {
        case .drivingPatterns: return [.tripsByHour, .weekdayHeatmap, .dayParts]
        case .distance: return [.distanceBars, .calendar, .runningTotal]
        case .consumption, .fuelConsumption: return [.readings, .weeklyRange, .distribution]
        case .temperature: return [.everyTrip, .temperatureBands, .rangeByTemperature]
        case .adjustedConsumption: return [.monthlyLines, .weatherGap, .weatherExtra]
        case .odometer: return [.readings, .yearAgainstYear]
        case .monthlyMileage: return [.monthBars, .sameMonthLastYear]
        case .chargingCurve: return [.sessionCurves, .sessionOverview, .powerByLevel, .energyAndPrice]
        case .monthlyCharging: return [.energyAndCost, .homeAndPublic, .pricePerKwh]
        case .locations: return [.energyByPlace, .placeTable, .priceByPlace, .energyCostShares]
        case .batteryLevel: return [.readings, .dailyRange, .timeInRange]
        case .batteryHealth: return [.readings, .healthForecast, .healthTrend, .healthByDistance]
        case .energyUse: return [.stackedEnergy, .energyShares, .energyPanels]
        case .tyres: return [.readings, .tyreMap, .tyrePanels, .tyreTargets]
        case .airQuality: return [.readings, .airDays, .airShares]
        case .cabinTemperature: return [.readings, .warmUpTime, .dailyRange]
        case .electricityPrice: return [.priceBars, .cheapestPeriod, .cheapestHours, .planStrip]
        case .fuelEconomy: return [.readings, .costPerDistance]
        case .fuelPrice: return [.readings, .priceAgainstAverage]
        case .coverage: return [.hoursPerDay, .hourBlocks]
        case .signal: return [.readings, .signalShares]
        case .houseEnergy: return [.usageCharts, .usageAgainstUsual]
        }
    }

    var defaultView: LogChartView {
        switch self {
        case .drivingPatterns: return .weekdayHeatmap
        case .temperature: return .temperatureBands
        case .monthlyCharging: return .pricePerKwh
        case .batteryLevel: return .dailyRange
        case .batteryHealth: return .healthForecast
        case .tyres: return .tyreMap
        case .chargingCurve: return .sessionOverview
        case .locations: return .placeTable
        case .electricityPrice: return .cheapestPeriod
        case .houseEnergy: return .usageAgainstUsual
        default: return views[0]
        }
    }

    /// A stored choice, or the default when nothing is stored or the stored view is not one of this chart's.
    func view(stored: String?) -> LogChartView {
        stored.flatMap(LogChartView.init(rawValue:)).flatMap { views.contains($0) ? $0 : nil } ?? defaultView
    }
}

enum LogChartView: String, CaseIterable, Sendable {
    case readings
    case tripsByHour, weekdayHeatmap, dayParts
    case distanceBars, calendar, runningTotal
    case weeklyRange, distribution
    case everyTrip, temperatureBands, rangeByTemperature
    case monthlyLines, weatherGap, weatherExtra
    case yearAgainstYear, monthBars, sameMonthLastYear
    case sessionCurves, sessionOverview, powerByLevel, energyAndPrice
    case energyAndCost, homeAndPublic, pricePerKwh
    case energyByPlace, placeTable, priceByPlace, energyCostShares
    case dailyRange, timeInRange
    case healthForecast, healthTrend, healthByDistance
    case stackedEnergy, energyShares, energyPanels
    case tyreMap, tyrePanels, tyreTargets
    case airDays, airShares
    case warmUpTime
    case priceBars, cheapestPeriod, cheapestHours, planStrip
    case costPerDistance, priceAgainstAverage
    case hoursPerDay, hourBlocks
    case signalShares
    case usageCharts, usageAgainstUsual

    var title: String {
        switch self {
        case .readings: return L10n.text("Readings over time")
        case .tripsByHour: return L10n.text("Trips by hour")
        case .weekdayHeatmap: return L10n.text("Weekday by hour")
        case .dayParts: return L10n.text("Weekdays and weekends")
        case .distanceBars: return L10n.text("Distance bars")
        case .calendar: return L10n.text("Calendar")
        case .runningTotal: return L10n.text("Running total this month")
        case .weeklyRange: return L10n.text("Range by week")
        case .distribution: return L10n.text("Distribution")
        case .everyTrip: return L10n.text("Every trip")
        case .temperatureBands: return L10n.text("Average by temperature")
        case .rangeByTemperature: return L10n.text("Range by temperature")
        case .monthlyLines: return L10n.text("Monthly lines")
        case .weatherGap: return L10n.text("Actual and adjusted")
        case .weatherExtra: return L10n.text("Extra use from weather")
        case .yearAgainstYear: return L10n.text("This year and last year")
        case .monthBars: return L10n.text("Month by month")
        case .sameMonthLastYear: return L10n.text("Same month last year")
        case .sessionCurves: return L10n.text("Curves over time")
        case .sessionOverview: return L10n.text("Power and price")
        case .powerByLevel: return L10n.text("Power by charge level")
        case .energyAndPrice: return L10n.text("Energy and price")
        case .energyAndCost: return L10n.text("Energy and cost")
        case .homeAndPublic: return L10n.text("Home and public")
        case .pricePerKwh: return L10n.text("Price per kWh")
        case .energyByPlace: return L10n.text("Energy by place")
        case .placeTable: return L10n.text("Compare places")
        case .priceByPlace: return L10n.text("Cheapest place first")
        case .energyCostShares: return L10n.text("Share of energy and cost")
        case .dailyRange: return L10n.text("Daily low and high")
        case .timeInRange: return L10n.text("Time in each range")
        case .healthForecast: return L10n.text("Loss with distance")
        case .healthTrend: return L10n.text("Trend with spread")
        case .healthByDistance: return L10n.text("Health by distance")
        case .stackedEnergy: return L10n.text("Stacked energy")
        case .energyShares: return L10n.text("Share of each month")
        case .energyPanels: return L10n.text("One chart per use")
        case .tyreMap: return L10n.text("Car from above")
        case .tyrePanels: return L10n.text("One chart per tyre")
        case .tyreTargets: return L10n.text("Latest and recommended")
        case .airDays: return L10n.text("Day by day")
        case .airShares: return L10n.text("Share of readings")
        case .warmUpTime: return L10n.text("Time to reach the setpoint")
        case .priceBars: return L10n.text("Price bars")
        case .cheapestPeriod: return L10n.text("Cheapest period")
        case .cheapestHours: return L10n.text("Cheapest hours")
        case .planStrip: return L10n.text("Price, sun and plan")
        case .costPerDistance: return L10n.text("Cost per distance")
        case .priceAgainstAverage: return L10n.text("Against your average")
        case .hoursPerDay: return L10n.text("Hours per day")
        case .hourBlocks: return L10n.text("Hour by hour")
        case .signalShares: return L10n.text("Share at each strength")
        case .usageCharts: return L10n.text("Days, months and price levels")
        case .usageAgainstUsual: return L10n.text("Against your usual use")
        }
    }
}
