import Foundation
import HisingenIntents
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct DesktopAndEnergyFeaturesTests {
    @Test("GlobalHotkeyBinding validates global safety, formats symbols, and matches key events")
    func globalHotkeyValidationAndMatching() {
        let safe = GlobalHotkeyBinding(key: "p", modifiers: [.control, .option])
        #expect(safe.isValidGlobal)
        #expect(safe.displayLabel == "⌃⌥P")
        #expect(safe.matches(key: "P", modifiers: [.control, .option]))
        #expect(!safe.matches(key: "p", modifiers: [.option]))

        let unsafeGlobal = GlobalHotkeyBinding(key: "p", modifiers: [.option])
        #expect(!unsafeGlobal.isValidGlobal)
        #expect(unsafeGlobal.isValidLocal)

        let palette = GlobalHotkeySet.default.commandPalette
        #expect(palette.displayLabel == "⌘K")
        #expect(palette.isValidLocal)
    }

    @Test("CommandPaletteSearch filters and ranks title prefix matches ahead of keyword matches")
    func commandPaletteFilteringAndRanking() {
        let items = [
            CommandPaletteItem(id: "1", title: "Open Settings", symbol: "gear", category: .window, keywords: ["preferences", "climate"]),
            CommandPaletteItem(id: "2", title: "Start Cabin Climate", symbol: "fan", category: .command, keywords: ["heat"]),
            CommandPaletteItem(id: "3", title: "Climate Schedule", symbol: "clock", category: .navigation, keywords: ["timer"])
        ]
        let hits = CommandPaletteSearch.filter(items, query: "climate")
        #expect(hits.map(\.id) == ["3", "2", "1"])
        #expect(CommandPaletteSearch.filter(items, query: "").count == 3)
        #expect(CommandPaletteSearch.filter(items, query: "nonexistent").isEmpty)
    }

    @Test("CLI parser handles routines, chargers, and export sessions subcommands")
    @MainActor
    func cliExtendedSubcommandsParse() throws {
        #expect(try CommandLineInvocation.parse(["routines"]) == .routines(json: false))
        #expect(try CommandLineInvocation.parse(["routines", "--json"]) == .routines(json: true))
        #expect(try CommandLineInvocation.parse(["chargers", "--json"]) == .chargers(json: true))
        #expect(try CommandLineInvocation.parse(["export", "sessions", "--vin", "YV1TEST", "--format", "json"])
                == .exportSessions(vin: "YV1TEST", format: .json))
        #expect(try CommandLineInvocation.parse(["export", "sessions"])
                == .exportSessions(vin: nil, format: .csv))
    }

    @Test("Control Center widget commands include tailgate, windows, engine, and stopClimate")
    func widgetCommandsBreadth() {
        let all = Set(VehicleWidgetCommand.allCases)
        #expect(all.contains(.stopClimate))
        #expect(all.contains(.openTailgate))
        #expect(all.contains(.closeTailgate))
        #expect(all.contains(.openWindows))
        #expect(all.contains(.closeWindows))
        #expect(all.contains(.startEngine))
        #expect(all.contains(.stopEngine))
    }

    @Test("ENTSOEDayAheadClient builds historical A44 range URLs for session pricing")
    func entsoeRangeURL() async throws {
        let client = ENTSOEDayAheadClient()
        let start = Date(timeIntervalSince1970: 1_767_225_600) // 2026-01-01 00:00:00 UTC
        let end = start.addingTimeInterval(24 * 3_600)
        let url = try #require(await client.requestURL(zone: .deLu, token: "test-token", from: start, to: end))
        let items = try #require(URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems)
        #expect(items.contains { $0.name == "periodStart" && $0.value == "202601010000" })
        #expect(items.contains { $0.name == "periodEnd" && $0.value == "202601020000" })
        #expect(items.contains { $0.name == "in_Domain" && $0.value == EuropeanSpotZone.deLu.eic })
    }

    @Test("CapacityPeakTariff computes Ellevio 3-day top-peak effektavgift with 50% night discount")
    func capacityPeakTariffCalculation() {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        func date(_ day: Int, _ hour: Int) -> Date {
            cal.date(from: DateComponents(year: 2026, month: 1, day: day, hour: hour))!
        }

        let peak = CapacityPeakTariff.ellevio2026
        // Day 1: 10 kW at 23:00 (night -> 5.0 kW effective)
        // Day 2: 6 kW at 14:00 (day -> 6.0 kW effective)
        // Day 3: 4 kW at 12:00 (day -> 4.0 kW effective)
        // Day 4: 2 kW at 12:00 (day -> 2.0 kW effective, dropped from top 3)
        let samples: [(date: Date, kw: Double)] = [
            (date(1, 23), 10.0),
            (date(2, 14), 6.0),
            (date(3, 12), 4.0),
            (date(4, 12), 2.0),
        ]
        // Top 3 distinct days: 6.0, 5.0, 4.0 -> avg 5.0 kW * 81.25 kr/kW = 406.25 kr
        let cost = peak.monthlyCost(hourlyPeaksKw: samples, calendar: cal)
        #expect(abs(cost - 406.25) < 1e-6)
    }

    @Test("GridTariff ships presets for Ellevio SE, Radius DK, Germany, and Liander NL")
    func newGridTariffPresets() {
        let ellevio = GridTariff.ellevio()
        #expect(ellevio.isPreset && ellevio.region == .sweden && ellevio.capacityPeak == nil && ellevio.hasFee)

        let radius = GridTariff.radiusDenmark()
        #expect(radius.isPreset && radius.region == .denmark && radius.isTimeVarying)

        let de = GridTariff.germanStandard()
        #expect(de.isPreset && de.region == .germany && de.hasFee)

        let nl = GridTariff.lianderNetherlands()
        #expect(nl.isPreset && nl.region == .netherlands && !nl.hasFee && nl.fixedKrPerYear == 465)
    }

    @Test("GridTariff preserves capacityPeak across Codable round-trip")
    func gridTariffCapacityPeakRoundTrip() throws {
        var tariff = GridTariff.flat(orePerKwh: 30)
        tariff.kind = .custom
        tariff.capacityPeak = .ellevio2026
        let encoded = try JSONEncoder().encode(tariff)
        let decoded = try JSONDecoder().decode(GridTariff.self, from: encoded)
        #expect(decoded.capacityPeak == .ellevio2026)
        #expect(decoded == tariff)
    }

    @Test("chargingCurrency keeps SEK, NOK, and DKK distinct")
    func chargingCurrencySeparatesNordicKronor() {
        #expect(chargingCurrency("SEK") == "kr")
        #expect(chargingCurrency("NOK") == "NOK")
        #expect(chargingCurrency("DKK") == "DKK")
        #expect(chargingCurrency("NOK") != chargingCurrency("SEK"))
        #expect(chargingCurrency("DKK") != chargingCurrency("SEK"))
    }

    @Test("DiagnosticRedaction scrubs Authorization Basic credentials")
    func diagnosticRedactionScrubsBasicAuth() {
        let redacted = DiagnosticRedaction.redactSecrets("Authorization: Basic dXNlcjpzZWNyZXQ=")
        #expect(!redacted.contains("dXNlcjpzZWNyZXQ="))
        #expect(redacted == "Authorization: Basic <redacted>")
    }
}
