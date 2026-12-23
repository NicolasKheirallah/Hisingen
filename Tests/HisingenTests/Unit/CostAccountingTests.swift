import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Dated electricity terms, receipt imports and bill reconciliation.
struct CostAccountingTests {
    private let vin = "COST-TEST-VIN"
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        return calendar
    }
    /// 2026-03-01 00:00 UTC, the day the new terms start.
    private let midnight = Date(timeIntervalSince1970: 1_772_323_200)

    private func hours(_ value: Double) -> Date { midnight.addingTimeInterval(value * 3_600) }

    private func fixed(_ from: Date, _ price: Double, currency: String = "kr") -> DatedElectricityContract {
        DatedElectricityContract(effectiveFrom: from, kind: .fixed, currency: currency, pricePerKwh: price)
    }

    private var oldAndNew: [DatedElectricityContract] { [fixed(hours(-1_000), 1), fixed(midnight, 3)] }

    private func manualSession(
        _ database: VehicleDatabase, start: Double, end: Double, energy: Double, cost: Double? = nil,
        place: ChargingSessionPlace = .home
    ) -> String {
        database.charging.addManualChargingSession(
            vin: vin, startedAt: hours(start), endedAt: hours(end), locationName: nil, place: place,
            energyKwh: energy, totalCost: cost, pricePerKwh: nil, currencySymbol: "kr")
    }

    private func session(_ database: VehicleDatabase, _ id: String) throws -> HistoricalChargingSession {
        try #require(database.charging.finishedSessions().first { $0.id == id })
    }

    private func preview(_ database: VehicleDatabase) -> ContractRepricingPreview {
        ContractRepricingPreview.build(
            sessions: database.charging.finishedSessions(), contracts: database.costs.contracts(),
            policy: .fixed, fallbackCurrency: "kr", calendar: calendar
        ) { database.charging.chargingSamples(for: $0) }
    }

    @Test func sessionOverMidnightIsPricedUnderBothContracts() {
        let outcome = ContractPricing.price(
            startedAt: hours(-1), endedAt: hours(3), energyKwh: 40, spotCost: nil, samples: [],
            contracts: oldAndNew, calendar: calendar)
        // 10 kWh before midnight at 1, 30 kWh after at 3.
        #expect(outcome == .priced(amount: 100, currency: "kr"))
    }

    @Test func nightRateAndMarketTermsArePriced() {
        var night = fixed(hours(-1_000), 2)
        night.nightPricePerKwh = 1
        night.nightStartHour = 22
        night.nightEndHour = 6
        #expect(ContractPricing.price(startedAt: hours(5), endedAt: hours(7), energyKwh: 10, spotCost: nil,
                                      samples: [], contracts: [night], calendar: calendar)
                == .priced(amount: 15, currency: "kr"))
        let market = DatedElectricityContract(effectiveFrom: hours(-1_000), kind: .market, currency: "kr",
                                              markupOrePerKwh: 10, includesVAT: true)
        #expect(ContractPricing.price(startedAt: hours(1), endedAt: hours(2), energyKwh: 10, spotCost: 7,
                                      samples: [], contracts: [market], calendar: calendar)
                == .priced(amount: (7 + 1) * 1.25, currency: "kr"))
        #expect(ContractPricing.price(startedAt: hours(1), endedAt: hours(2), energyKwh: 10, spotCost: nil,
                                      samples: [], contracts: [market], calendar: calendar) == .noMarketPrice)
        #expect(ContractPricing.price(startedAt: hours(-2_000), endedAt: hours(-1_999), energyKwh: 10,
                                      spotCost: nil, samples: [], contracts: oldAndNew, calendar: calendar) == .notCovered)
    }

    @Test func repricingKeepsRecordedValuesAndLeavesTypedCostsAlone() throws {
        let database = VehicleDatabase.inMemory()
        let typed = manualSession(database, start: 1, end: 2, energy: 10, cost: 99)
        let open = manualSession(database, start: -1, end: 3, energy: 40)
        for contract in oldAndNew { #expect(database.costs.saveContract(contract)) }

        let changes = preview(database)
        #expect(changes.changes.map(\.id) == [open])
        #expect(changes.protected == 1)
        #expect(database.costs.applyContractPrices(changes.changes))
        #expect(try session(database, open).contractCost == 100)
        #expect(try session(database, open).recordedCostAndCurrency(policy: .fixed, fallbackCurrency: "kr")?.amount == 100)
        #expect(try session(database, typed).contractCost == nil)
        #expect(try session(database, typed).recordedCostAndCurrency(policy: .fixed, fallbackCurrency: "kr")?.amount == 99)
        #expect(preview(database).changes.isEmpty)

        #expect(database.costs.removeContractPrices())
        #expect(try session(database, open).contractCost == nil)
        #expect(try session(database, open).estimatedCost == nil)
    }

    private func receipt(_ start: Double, energy: Double, amount: Double, currency: String = "kr") -> StatementRow {
        StatementRow(start: hours(start), end: nil, energyKwh: energy, amount: amount, currency: currency, description: "")
    }

    private func propose(_ database: VehicleDatabase, _ rows: [StatementRow]) -> [ReceiptMatching.Proposal] {
        let known = database.costs.receiptFingerprints()
        return ReceiptMatching.propose(receipts: rows, sessions: database.charging.finishedSessions(vin: vin),
                                       imported: known.fingerprints, linked: known.sessions)
    }

    @Test func receiptsMatchOnTimeEnergyAndCurrencyAndFlagCompetition() {
        let database = VehicleDatabase.inMemory()
        let single = manualSession(database, start: 10, end: 11, energy: 20, place: .publicCharging)
        _ = manualSession(database, start: 20, end: 21, energy: 15, place: .publicCharging)
        _ = manualSession(database, start: 21.25, end: 22, energy: 15, place: .publicCharging)
        let result = propose(database, [
            receipt(10.1, energy: 22, amount: 100),
            receipt(21, energy: 16, amount: 80),
            receipt(30, energy: 10, amount: 50),
            receipt(10.1, energy: 22, amount: 100),
        ])
        #expect(result.map(\.status) == [.matched, .competing, .unmatched, .duplicate])
        #expect(result[0].candidates == [single])
        #expect(result[1].candidates.count == 2)
        #expect(propose(database, [receipt(10, energy: 21, amount: 9, currency: "€")]).map(\.status) == [.currencyDiffers])
    }

    @Test func undoingAReceiptImportKeepsOriginalSessions() throws {
        let database = VehicleDatabase.inMemory()
        let original = manualSession(database, start: 10, end: 11, energy: 20, place: .publicCharging)
        let matched = receipt(10, energy: 22, amount: 100)
        let extra = receipt(40, energy: 12, amount: 60)
        #expect(database.costs.importReceipts(
            [ReceiptImport(receipt: matched, sessionID: original), ReceiptImport(receipt: extra, sessionID: nil)],
            vin: vin, fileName: "receipts.csv") == 2)
        #expect(database.charging.finishedSessions(vin: vin).count == 2)
        #expect(try session(database, original).recordedCostAndCurrency(policy: .fixed, fallbackCurrency: "kr")?.amount == 100)
        #expect(propose(database, [matched, extra]).map(\.status) == [.duplicate, .duplicate])

        let batch = try #require(database.costs.batches(.receipts).first)
        #expect(batch.rowCount == 2)
        #expect(database.costs.removeBatch(id: batch.id))
        #expect(database.charging.finishedSessions(vin: vin).map(\.id) == [original])
        #expect(try session(database, original).receiptCost == nil)
    }

    @Test func statementColumnsAreMappedAndDatesRead() throws {
        let table = try #require(StatementTable.parse(
            "Date;End;kWh;Amount;Currency;Description\n2026-03-01;2026-03-01;12,5;25,00;SEK;Energy\n26-03-01;;1;1;;x\n"))
        let mapping = StatementField.guess(header: table.header)
        #expect(mapping[.start] == 0 && mapping[.end] == 1 && mapping[.energy] == 2 && mapping[.amount] == 3)
        let read = StatementRow.read(table, mapping: mapping, defaultCurrency: "kr",
                                     timeZone: TimeZone(identifier: "UTC")!)
        #expect(read.skipped == 1)
        let row = try #require(read.rows.first)
        #expect(row.start == midnight)
        #expect(row.end == hours(24))
        #expect(row.energyKwh == 12.5 && row.amount == 25 && row.currency == "kr")
    }

    private func line(_ from: Double, _ to: Double?, _ energy: Double?, _ amount: Double,
                      _ category: BillLine.Category, currency: String = "kr") -> BillLine {
        BillLine(start: hours(from), end: to.map(hours), energyKwh: energy, amount: amount, currency: currency,
                 category: category, description: "")
    }

    @Test func billExplainsTaxesFeesGapsAndUnmatchedEnergySeparately() throws {
        let result = try BillReconciliation.build(lines: [
            line(0, 24, 20, 40, .energy), line(48, 72, 5, 10, .energy),
            line(0, 72, nil, 30, .tax), line(0, 72, nil, 39, .standingFee),
        ], sessions: [
            .init(start: hours(2), end: hours(4), energyKwh: 12),
            .init(start: hours(30), end: hours(31), energyKwh: 7),
            .init(start: hours(50), end: hours(51), energyKwh: 8),
        ])
        #expect(result.taxAmount == 30 && result.standingFeeAmount == 39 && result.energyAmount == 50)
        #expect(result.chargedKwh == 17)
        #expect(result.chargedAmount == 24 + 10)
        #expect(result.unmatchedBilledKwh == 8)
        #expect(result.unmatchedChargedKwh == 3)
        #expect(result.missingIntervals == [DateInterval(start: hours(24), end: hours(48))])
        #expect(result.chargedInMissingKwh == 7)
        #expect(throws: BillReconciliation.Failure.mixedCurrencies) {
            try BillReconciliation.build(lines: [line(0, 1, 1, 1, .energy), line(1, 2, 1, 1, .energy, currency: "€")],
                                         sessions: [])
        }
        #expect(BillLine.Category.guess(description: "Energiskatt", energyKwh: 4) == .tax)
        #expect(BillLine.Category.guess(description: "Abonnemang mars", energyKwh: nil) == .standingFee)
    }

    @Test func billLinesAreStoredForDuplicateDetectionAndWiped() throws {
        let database = VehicleDatabase.inMemory()
        let stored = line(0, 24, 20, 40, .energy)
        let batch = try #require(database.costs.importBill([(stored, "a")], fileName: "bill.csv"))
        #expect(database.costs.billFingerprints() == ["a"])
        #expect(database.costs.billLines(batch: batch) == [stored])
        _ = database.costs.saveContract(fixed(midnight, 1))
        let json = try #require(String(data: try database.exportBackupJSON(includeCoordinates: false), encoding: .utf8))
        #expect(json.contains("billLines") && json.contains("electricityContracts"))

        try database.wipeFleetOrThrow()
        #expect(database.costs.billFingerprints().isEmpty)
        #expect(database.costs.contracts().isEmpty)
    }
}

/// What timing a charge saved against charging the moment the cable went in.
struct ChargingSavingsTests {
    private let start = Date(timeIntervalSince1970: 1_772_323_200)

    private func price(_ hour: Double, _ sek: Double) -> ElectricityPricePoint {
        ElectricityPricePoint(startDate: start.addingTimeInterval(hour * 3_600),
                              endDate: start.addingTimeInterval((hour + 1) * 3_600), sekPerKwh: sek)
    }

    @Test func immediateChargeNeedsTheWholeWindowPriced() {
        let prices = [price(0, 3), price(1, 1)]
        func cost(energy: Double, unplugged: Double) -> Double? {
            ChargingSavings.immediateSpotCost(
                pluggedIn: start, unplugged: start.addingTimeInterval(unplugged * 3_600), energyKwh: energy,
                powerKw: 10, prices: prices)
        }
        #expect(cost(energy: 15, unplugged: 3) == 35)
        #expect(cost(energy: 25, unplugged: 3) == nil)
        #expect(cost(energy: 15, unplugged: 1) == nil)
    }

    @Test func summaryLeavesOutTheMonthUnderWayAndAppliesVAT() throws {
        var policy = ElectricityRatePolicy.fixed
        policy.mode = .automatic
        let sums = ChargingSavings.Sums(sessions: 1, energyKwh: 10, spotSek: 8, immediateSpotSek: 16)
        let months: [String: (sums: ChargingSavings.Sums, homeSessions: Int)] = [
            "2025-12": (sums, 2), "2026-01": (sums, 1), "2026-02": (sums, 1),
        ]
        let summary = ChargingSavings.summary(months: months, currentMonth: "2026-02", policy: policy)
        let lifetime = try #require(summary.lifetime)
        #expect(lifetime.saved == 20 && lifetime.compared == 2 && lifetime.homeSessions == 3)
        #expect(summary.years.map(\.id) == ["2026", "2025"])
        #expect(summary.months.map(\.id) == ["2026-01", "2025-12"])
        #expect(ChargingSavings.summary(months: months, currentMonth: "2026-02", policy: .fixed).lifetime == nil)
    }

    @Test func archivedMonthsWithoutSavingsStillDecode() throws {
        let old = Data(#"{"sessions":2,"energyKwh":5,"costs":{},"distanceKm":0}"#.utf8)
        let totals = try JSONDecoder().decode(MonthlyVehicleTotals.self, from: old)
        #expect(totals.savings == nil && totals.homeSessions == nil)
    }
}

/// The month's charging as claimed from an employer.
struct ChargingStatementTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .gmt
        return calendar
    }

    private func session(_ id: String, start: Date, energy: Double, contractCost: Double?) -> HistoricalChargingSession {
        var session = HistoricalChargingSession(
            id: id, vin: "TESTVIN0000000001", startedAt: start, endedAt: start.addingTimeInterval(4 * 3_600),
            startSoc: 20, endSoc: 60, energyDeliveredKwh: energy, peakPowerKw: 11,
            averagePowerKw: 7, locationName: nil, createdAt: start, currencySymbol: "SEK")
        session.contractCost = contractCost
        session.contractCurrency = contractCost == nil ? nil : "SEK"
        return session
    }

    @Test func rateChangesAreListedAndTheRowsAddUpToTheSessionCost() throws {
        let midnight = Date(timeIntervalSince1970: 1_772_323_200)
        let contracts = [
            DatedElectricityContract(effectiveFrom: .distantPast, kind: .fixed, currency: "SEK", pricePerKwh: 1),
            DatedElectricityContract(effectiveFrom: midnight, kind: .fixed, currency: "SEK", pricePerKwh: 2),
        ]
        let over = session("a", start: midnight.addingTimeInterval(-2 * 3_600), energy: 10.01, contractCost: 15.015)
        let statement = ChargingStatement.build(
            sessions: [over], contracts: contracts, policy: .fixed, fallbackPricePerKwh: 3, fallbackCurrency: "SEK",
            calendar: calendar) { _ in [] }
        #expect(statement.rows.count == 2 && statement.sessionCount == 1)
        #expect(statement.rows.allSatisfy { $0.basis == .contract && !$0.metered })
        let total = try #require(statement.totals.first)
        #expect(abs(total.amount - 15.02) < 0.001)
        #expect(abs(statement.estimatedKwh - 10.01) < 0.000_1 && statement.meteredKwh == 0)
        #expect(statement.csv().split(separator: "\n").count == 4)
    }

    @Test func aSessionWithoutAnyPriceIsListedButNotSummed() {
        let start = Date(timeIntervalSince1970: 1_772_323_200)
        let statement = ChargingStatement.build(
            sessions: [session("b", start: start, energy: 8, contractCost: nil)], contracts: [], policy: .fixed,
            fallbackPricePerKwh: 0, fallbackCurrency: "SEK", calendar: calendar) { _ in [] }
        #expect(statement.unpricedKwh == 8 && statement.totals.isEmpty)
        #expect(statement.csv().contains("unpriced"))
    }
}

/// Public network price plans, matched on the session's location name.
struct NetworkPricePlanTests {
    private let start = Date(timeIntervalSince1970: 1_772_323_200)

    private func plan(_ network: String?, price: Double, from: Date = .distantPast) -> DatedElectricityContract {
        DatedElectricityContract(effectiveFrom: from, kind: .fixed, currency: "SEK", pricePerKwh: price, network: network)
    }

    private func session(_ id: String, location: String?, typedCost: Bool = false) -> HistoricalChargingSession {
        HistoricalChargingSession(
            id: id, vin: "TESTVIN0000000001", startedAt: start, endedAt: start.addingTimeInterval(1_800),
            startSoc: 20, endSoc: 60, energyDeliveredKwh: 10, peakPowerKw: 150, averagePowerKw: 90,
            locationName: location, createdAt: start, currencySymbol: "SEK", place: .publicCharging,
            costManuallyEdited: typedCost)
    }

    @Test func thePlanInForceForTheNamedNetworkPricesTheSession() {
        let contracts = [
            plan(nil, price: 1), plan("Ionity", price: 6), plan("Ionity", price: 7, from: start.addingTimeInterval(-60)),
            plan("Ionity Passport", price: 4),
        ]
        let preview = ContractRepricingPreview.build(
            sessions: [
                session("plain", location: "IONITY Varberg"), session("member", location: "Ionity Passport Varberg"),
                session("typed", location: "Ionity Varberg", typedCost: true), session("unnamed", location: nil),
                session("other", location: "Recharge Varberg"),
            ],
            contracts: contracts, policy: .fixed, fallbackCurrency: "SEK") { _ in [] }
        #expect(Dictionary(uniqueKeysWithValues: preview.changes.map { ($0.id, $0.newAmount) })
            == ["plain": 70, "member": 40])
        #expect(preview.protected == 1)
    }

    @Test func contractsSavedBeforeNetworksStillDecodeAsHomeTerms() throws {
        let data = try JSONEncoder().encode(plan(nil, price: 2))
        let decoded = try JSONDecoder().decode(DatedElectricityContract.self, from: data)
        #expect(decoded.network == nil)
        #expect(!String(decoding: data, as: UTF8.self).contains("network"))
    }
}

/// Power-peak rules by the day they apply from.
struct PeakFeeVersionTests {
    private func day(_ month: Int, _ day: Int) -> Date {
        GridTariffRegion.sweden.calendar.date(from: DateComponents(year: 2027, month: month, day: day)) ?? .distantPast
    }

    private var fee: CapacityPeakTariff {
        CapacityPeakTariff(ratePerKw: 80, topPeaksCount: 3, nightDiscountFactor: 1, nightStartHour: 22, nightEndHour: 6)
    }

    private var withFee: GridTariff {
        var tariff = GridTariff.flat(orePerKwh: 30)
        tariff.kind = .custom
        tariff.capacityPeak = fee
        return tariff
    }

    @Test func removingTheFeeLeavesEarlierDaysAsTheyWere() throws {
        var removed = withFee
        removed.capacityPeak = nil
        let after = removed.keepingPeakRules(of: withFee, from: day(3, 1))
        #expect(after.capacityPeak(on: day(2, 28)) == fee)
        #expect(after.capacityPeak(on: day(3, 1)) == nil)
        let stored = try JSONDecoder().decode(GridTariff.self, from: JSONEncoder().encode(after))
        #expect(stored.capacityPeak(on: day(2, 1)) == fee)
    }

    @Test func editsForTheSameDayKeepTheRuleFromBeforeIt() {
        var typing = withFee
        typing.capacityPeak?.ratePerKw = 9
        let first = typing.keepingPeakRules(of: withFee, from: day(3, 1))
        var typed = first
        typed.capacityPeak?.ratePerKw = 90
        let second = typed.keepingPeakRules(of: first, from: day(3, 1))
        #expect(second.capacityPeakHistory == [CapacityPeakChange(until: day(3, 1), tariff: fee)])
        var back = second
        back.capacityPeak = fee
        #expect(back.keepingPeakRules(of: second, from: day(3, 1)).capacityPeakHistory == nil)
    }
}

/// Taxes and fees on a bare market price.
struct MarketChargesTests {
    @Test func linesAddUpAndVATSkipsAnAmountThatAlreadyHasIt() {
        var charges = MarketCharges(markup: 0.01, energyTax: 0.04, gridFee: 0.05, vatPercent: 25)
        let added = charges.breakdown(market: 0.10)
        #expect(abs(added.total - 0.25) < 0.000_1)
        #expect(abs(added.lines.reduce(0) { $0 + $1.amount } - added.total) < 0.000_1)
        charges.gridFeeIncludesVAT = true
        #expect(abs(charges.breakdown(market: 0.10).total - 0.2375) < 0.000_1)
        #expect(MarketCharges().breakdown(market: -0.02).lines.count == 1)
    }
}

/// Extra grid rates by season, day and hour.
struct MultiPeriodTariffTests {
    private var calendar: Calendar { GridTariffRegion.sweden.calendar }

    private func date(_ month: Int, _ day: Int, _ hour: Int) -> Date {
        calendar.date(from: DateComponents(year: 2027, month: month, day: day, hour: hour)) ?? .distantPast
    }

    private var tariff: GridTariff {
        var tariff = GridTariff.flat(orePerKwh: 20)
        tariff.kind = .custom
        tariff.extraPeriods = [
            TariffPeriod(months: TariffPeriod.months(from: 11, to: 3), startHour: 17, endHour: 21, days: .weekdays, orePerKwh: 90),
            TariffPeriod(months: TariffPeriod.months(from: 11, to: 3), startHour: 0, endHour: 24, days: .weekendsAndHolidays, orePerKwh: 10),
            TariffPeriod(months: Set(1...12), startHour: 2, endHour: 3, days: .all, orePerKwh: 5),
        ]
        return tariff
    }

    @Test func seasonHolidayAndWeekendDecideTheRate() throws {
        // 4 January 2027 is a Monday, 9 January a Saturday, 6 January a public holiday.
        #expect(tariff.feePerKwh(at: date(1, 4, 18)) == 0.9)
        #expect(tariff.feePerKwh(at: date(1, 6, 18)) == 0.1)
        #expect(tariff.feePerKwh(at: date(1, 9, 18)) == 0.1)
        #expect(tariff.feePerKwh(at: date(7, 5, 18)) == 0.2)
        #expect(tariff.nextChange(after: date(7, 5, 18)) == date(7, 6, 2))
        // Each build of `tariff` gives the periods new ids, so compare one value with its own copy.
        let value = tariff
        #expect(try JSONDecoder().decode(GridTariff.self, from: JSONEncoder().encode(value)) == value)
    }

    @Test func theRepeatedAutumnHourIsChargedBothTimes() {
        // 31 October 2027: 02:00 happens twice in Stockholm.
        let first = date(10, 31, 2)
        #expect(tariff.feePerKwh(at: first) == 0.05)
        #expect(tariff.feePerKwh(at: first.addingTimeInterval(3_600)) == 0.05)
        #expect(tariff.feePerKwh(at: first.addingTimeInterval(7_200)) == 0.2)
        #expect(abs(tariff.averageFeePerKwh(from: first, to: first.addingTimeInterval(7_200)) - 0.05) < 0.000_1)
    }
}

/// A network subscription against the standard price.
struct SubscriptionComparisonTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .gmt
        return calendar
    }

    private func date(_ month: Int, _ day: Int) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: month, day: day)) ?? .distantPast
    }

    private func session(_ id: String, at start: Date, cost: Double?) -> HistoricalChargingSession {
        var session = HistoricalChargingSession(
            id: id, vin: "TESTVIN0000000001", startedAt: start, endedAt: start.addingTimeInterval(1_800),
            startSoc: 20, endSoc: 60, energyDeliveredKwh: 10, peakPowerKw: 150, averagePowerKw: 90,
            locationName: "Ionity Varberg", createdAt: start, currencySymbol: "SEK", place: .publicCharging)
        session.receiptCost = cost
        session.receiptCurrency = cost == nil ? nil : "SEK"
        return session
    }

    @Test func feesRunThroughEveryCompleteMonthAndUncostedSessionsAreLeftOut() throws {
        let plan = DatedElectricityContract(
            effectiveFrom: date(1, 15), kind: .fixed, currency: "SEK", pricePerKwh: 4, network: "Ionity",
            monthlyFee: 50, standardPricePerKwh: 8)
        let result = try #require(SubscriptionComparison.build(
            network: "ionity", contracts: [plan],
            sessions: [session("jan", at: date(1, 20), cost: 40), session("feb", at: date(2, 3), cost: 40),
                       session("none", at: date(2, 4), cost: nil), session("now", at: date(4, 2), cost: 40)],
            policy: .fixed, fallbackCurrency: "SEK", now: date(4, 10), calendar: calendar))
        #expect(result.months == 2 && result.sessions == 1 && result.excluded == 1)
        #expect(result.fees == 100 && result.standardCost == 80 && result.saved == -60)
        #expect(SubscriptionComparison.build(
            network: "Ionity", contracts: [plan], sessions: [], policy: .fixed, fallbackCurrency: "SEK",
            now: date(1, 20), calendar: calendar) == nil)
    }
}

/// Receipt files kept with a session.
struct SessionAttachmentTests {
    @Test func aFileIsKeptPerSessionAndGoesWhenRemovedOrErased() throws {
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        let costs = database.costs
        #expect(costs.addAttachment(vin: "TESTVIN0000000001", sessionID: "s1", fileName: "kvitto.pdf", data: Data([1, 2, 3])))
        #expect(!costs.addAttachment(vin: "TESTVIN0000000001", sessionID: "s1", fileName: "empty.pdf", data: Data()))
        #expect(!costs.addAttachment(
            vin: "TESTVIN0000000001", sessionID: "s1", fileName: "huge.pdf",
            data: Data(count: CostAccountingLedger.attachmentLimit + 1)))
        let kept = try #require(costs.attachments(sessionID: "s1").first)
        #expect(costs.attachments(sessionID: "s1").count == 1 && costs.attachmentData(id: kept.id) == Data([1, 2, 3]))
        #expect(costs.removeAttachment(id: kept.id))
        #expect(try costs.attachmentsAll().isEmpty)
    }
}

struct PetrolComparisonTests {
    @Test func needsBothAssumptionsAndComparesTheSameDistance() throws {
        let result = try #require(PetrolComparison.build(
            distanceKm: 1_000, chargingCost: 300, litresPer100Km: 6, pricePerLitre: 18))
        #expect(result.petrolCost == 1_080 && result.difference == 780)
        #expect(PetrolComparison.build(distanceKm: 1_000, chargingCost: 300, litresPer100Km: 0, pricePerLitre: 18) == nil)
    }
}

/// Grid rates published as a file.
struct TariffUpdateTests {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    private func file(validFrom: String = "2027-03-01", peak: Double = 80, region: String = "sweden") -> Data {
        Data("""
        {"formatVersion":1,"region":"\(region)","validFrom":"\(validFrom)","peakOrePerKwh":\(peak),
        "offPeakOrePerKwh":\(peak),"peakMonths":[],"peakStartHour":6,"peakEndHour":22,"peakWeekdaysOnly":false}
        """.utf8)
    }

    private func day(_ month: Int, _ day: Int) -> Date {
        GridTariffRegion.sweden.calendar.date(from: DateComponents(year: 2027, month: month, day: day, hour: 12)) ?? .distantPast
    }

    @Test func newRatesStartOnTheirDateAndEarlierDaysKeepTheOldOnes() throws {
        let current = GridTariff.flat(orePerKwh: 30)
        let (next, start) = try TariffUpdate.apply(file(), to: current, now: now).get()
        #expect(next.feePerKwh(at: day(2, 28)) == 0.3 && next.feePerKwh(at: day(3, 1)) == 0.8)
        #expect(next.averageFeePerKwh(from: day(2, 1), to: day(2, 2)) == 0.3)
        #expect(start < day(3, 1))
        let stored = try JSONDecoder().decode(GridTariff.self, from: JSONEncoder().encode(next))
        #expect(stored.feePerKwh(at: day(2, 1)) == 0.3)
        #expect(throws: TariffUpdate.Rejection.older) { try TariffUpdate.apply(file(), to: next, now: now).get() }
    }

    @Test func invalidFilesAreRejected() {
        let current = GridTariff.flat(orePerKwh: 30)
        func rejection(_ data: Data) -> TariffUpdate.Rejection? {
            if case .failure(let reason) = TariffUpdate.apply(data, to: current, now: now) { return reason }
            return nil
        }
        #expect(rejection(Data("{}".utf8)) == .unreadable)
        #expect(rejection(file(region: "norway")) == .otherMarket)
        #expect(rejection(file(validFrom: "2027-02-30")) == .badDate)
        #expect(rejection(file(peak: -1)) == .badValues)
    }
}

/// The same charging under two supplier contracts.
struct TariffReplayTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .gmt
        return calendar
    }

    private func date(_ day: Int, _ hour: Int, _ minute: Int = 0) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 6, day: day, hour: hour, minute: minute)) ?? .distantPast
    }

    @Test func quarterAndHourlyPricesDifferAndUnpricedDaysAreLeftOutOfBoth() {
        // One hour of spot prices on 1 June: 1, 2, 3, 6 per quarter. Nothing for 2 June.
        let market = [1.0, 2, 3, 6].enumerated().map { index, price in
            ElectricityPricePoint(startDate: date(1, 0, index * 15), endDate: date(1, 0, index * 15 + 15), sekPerKwh: price)
        }
        let usage = [
            TariffReplay.Usage(startedAt: date(1, 0), endedAt: date(1, 0, 15), energyKwh: 4, samples: []),
            TariffReplay.Usage(startedAt: date(2, 0), endedAt: date(2, 1), energyKwh: 9, samples: []),
        ]
        let result = TariffReplay.run(
            usage: usage, period: date(1, 0)..<date(3, 0),
            first: ReplayContract(kind: .quarterHourly, includesVAT: false),
            second: ReplayContract(kind: .hourly, includesVAT: false, monthlyFee: 30),
            market: market, calendar: calendar)
        #expect(result.coveredDays == 1 && result.incompleteDays == [date(2, 0)])
        #expect(result.energyKwh == 4 && result.first.total == 4)
        #expect(result.second.energyCost == 12 && result.second.fees == 1)
    }
}

/// A bill split between two cars, a guest and the rest of the household.
struct BillSplitTests {
    private let start = Date(timeIntervalSince1970: 1_772_323_200)

    @Test func roundedSharesAddUpToTheBillAndUnmatchedEnergyStaysVisible() throws {
        let day = start.addingTimeInterval(86_400)
        let lines = [
            BillLine(start: start, end: day, energyKwh: 30, amount: 10, currency: "SEK", category: .energy, description: "Energy"),
            BillLine(start: start, end: day, amount: 1, currency: "SEK", category: .standingFee, description: "Fee"),
        ]
        let sessions = ["", "A", "B"].enumerated().map { index, vin in
            BillReconciliation.Session(
                start: start.addingTimeInterval(Double(index) * 3_600),
                end: start.addingTimeInterval(Double(index + 1) * 3_600), energyKwh: 7, vin: vin)
        }
        let bill = try BillReconciliation.build(lines: lines, sessions: sessions)
        let shares = bill.shares(includingCharges: true)
        #expect(shares.map(\.vin) == ["", "A", "B", nil])
        #expect(abs(shares.reduce(0) { $0 + $1.amount } - 11) < 0.000_1)
        #expect(abs((shares.last?.energyKwh ?? 0) - 9) < 0.000_1)
        #expect(shares.first?.amount == 2.57)
        // Without dividing them, the fee stays with the unassigned part.
        let plain = bill.shares(includingCharges: false)
        #expect(abs((plain.last?.amount ?? 0) - 4) < 0.011)
        #expect(abs(plain.reduce(0) { $0 + $1.amount } - 11) < 0.000_1)
    }
}

/// The month's charging against a budget.
struct ChargingBudgetTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .gmt
        return calendar
    }

    private func date(_ day: Int) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 6, day: day, hour: 12)) ?? .distantPast
    }

    private func session(_ day: Int, cost: Double?, currency: String = "SEK") -> HistoricalChargingSession {
        var session = HistoricalChargingSession(
            id: "\(day)", vin: "TESTVIN0000000001", startedAt: date(day), endedAt: date(day).addingTimeInterval(3_600),
            startSoc: 20, endSoc: 60, energyDeliveredKwh: 10, peakPowerKw: 11, averagePowerKw: 7,
            locationName: nil, createdAt: date(day), currencySymbol: currency)
        session.receiptCost = cost
        session.receiptCurrency = cost == nil ? nil : currency
        return session
    }

    private func budget(_ sessions: [HistoricalChargingSession], day: Int) -> ChargingBudget {
        ChargingBudget.month(
            sessions: sessions, policy: .fixed, fallbackPricePerKwh: 2, currency: "SEK",
            departureWeekdays: [], now: date(day), calendar: calendar)
    }

    @Test func knownEstimatedAndProjectedStayApart() {
        let status = budget([session(2, cost: 80), session(8, cost: nil)], day: 10)
        #expect(status.known == 80 && status.estimated == 20 && status.spent == 100)
        #expect(status.projected == 300)
        #expect(!status.isOver(200, .spent) && status.isOver(200, .projected))
        #expect(budget([session(1, cost: 80)], day: 2).projected == nil)
    }

    @Test func anotherCurrencySuppressesTheTotals() {
        let status = budget([session(2, cost: 80), session(3, cost: 9, currency: "EUR")], day: 10)
        #expect(status.mixedCurrency && status.projected == nil && !status.isOver(1, .spent))
    }
}

/// Fuel beside electricity for a plug-in hybrid.
struct HybridCostsTests {
    private func date(_ month: Int) -> Date {
        Calendar.current.date(from: DateComponents(year: 2026, month: month, day: 15, hour: 12)) ?? .distantPast
    }

    @Test func onlyWholeMonthsWithAFillUpAreAddedTogether() {
        func month(_ distance: Double, _ cost: Double, since: Date? = nil) -> MonthlyVehicleTotals {
            MonthlyVehicleTotals(sessions: 1, energyKwh: 50, costs: ["SEK": cost], distanceKm: distance, distanceSince: since)
        }
        let months = [
            "2026-01": month(400, 90, since: date(1)), "2026-02": month(500, 100),
            "2026-03": month(300, 80), "2026-04": month(200, 40),
        ]
        let fill = VehicleDatabase.FuelEntry(
            id: 1, vin: "TESTVIN0000000001", date: date(2), liters: 20, pricePerLiter: 20, odometerKm: nil)
        let costs = HybridCosts.build(months: months, fills: [fill], currency: "SEK", now: date(4))
        #expect(costs.months == 1 && costs.distanceKm == 500)
        #expect(costs.litres == 20 && costs.costPerKm == 1)
        // March had driving but no fill-up; January is partial and April is under way.
        #expect(costs.unknownFuelMonths == 1 && costs.unknownFuelDistanceKm == 300)
    }
}
