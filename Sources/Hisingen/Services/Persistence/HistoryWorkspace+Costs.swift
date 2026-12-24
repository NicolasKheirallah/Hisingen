import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Dated electricity terms, receipt imports and bill reconciliation, off the main actor.
extension HistoryWorkspace {
    private static let contractPricingKey = "contract_pricing_applied"

    /// True once the reader has applied dated terms, so later sessions are priced under them too.
    var pricesNewSessionsUnderContracts: Bool {
        preferences.d.bool(forKey: Self.contractPricingKey)
    }

    func electricityContracts() -> [DatedElectricityContract] { database.costs.contracts() }

    @discardableResult
    func saveElectricityContract(_ contract: DatedElectricityContract) -> Bool {
        database.costs.saveContract(contract)
    }

    @discardableResult
    func deleteElectricityContract(id: String) -> Bool { database.costs.deleteContract(id: id) }

    var contractPricedSessionCount: Int { database.costs.contractPricedSessionCount }

    func contractRepricingPreview() async -> ContractRepricingPreview {
        let database = database
        let policy = preferences.electricityRatePolicy
        let currency = preferences.currencySymbol
        return await Task.detached(priority: .userInitiated) {
            Self.repricing(database: database, sessions: database.charging.finishedSessions(),
                           policy: policy, currency: currency)
        }.value
    }

    func applyContractRepricing(_ preview: ContractRepricingPreview) -> Bool {
        guard database.costs.applyContractPrices(preview.changes) else { return false }
        preferences.d.set(true, forKey: Self.contractPricingKey)
        return true
    }

    func restoreRecordedPrices() -> Bool {
        preferences.d.set(false, forKey: Self.contractPricingKey)
        return database.costs.removeContractPrices()
    }

    /// Prices sessions recorded since the reader last applied the terms. Sessions that already
    /// carry a dated price wait for the next preview.
    nonisolated static func priceNewSessions(
        database: VehicleDatabase, vin: String, policy: ElectricityRatePolicy, currency: String
    ) {
        let unpriced = database.charging.finishedSessions(vin: vin).filter { $0.contractCost == nil }
        let preview = repricing(database: database, sessions: unpriced, policy: policy, currency: currency)
        if !preview.changes.isEmpty { database.costs.applyContractPrices(preview.changes) }
    }

    private nonisolated static func repricing(
        database: VehicleDatabase, sessions: [HistoricalChargingSession], policy: ElectricityRatePolicy,
        currency: String
    ) -> ContractRepricingPreview {
        ContractRepricingPreview.build(
            sessions: sessions, contracts: database.costs.contracts(), policy: policy,
            fallbackCurrency: currency
        ) { database.charging.chargingSamples(for: $0) }
    }

    /// Every network plan with a fee, against the standard price, for all cars.
    func subscriptionComparisons() async -> [SubscriptionComparison] {
        let database = database
        let policy = preferences.electricityRatePolicy
        let currency = preferences.currencySymbol
        return await Task.detached(priority: .userInitiated) {
            let contracts = database.costs.contracts()
            let names = Dictionary(contracts.compactMap(\.network).map { ($0.lowercased(), $0) }) { first, _ in first }
            guard !names.isEmpty else { return [] }
            let sessions = database.charging.finishedSessions()
            return names.values.sorted().compactMap {
                SubscriptionComparison.build(
                    network: $0, contracts: contracts, sessions: sessions, policy: policy, fallbackCurrency: currency)
            }
        }.value
    }

    // MARK: Budget

    /// All cars' charging in the month under way.
    func chargingBudget(now: Date = Date()) async -> ChargingBudget {
        let database = database
        let policy = preferences.electricityRatePolicy
        let price = preferences.electricityPricePerKwh
        let currency = preferences.currencySymbol
        let departures = preferences.plannedDepartureWeekdays
        return await Task.detached(priority: .utility) {
            ChargingBudget.month(
                sessions: database.charging.finishedSessions(), policy: policy, fallbackPricePerKwh: price,
                currency: currency, departureWeekdays: departures, now: now)
        }.value
    }

    // MARK: Tariff replay

    /// Every car's home charging in the last `months` complete months, under both contracts. Missing
    /// market days are fetched, newest first and at most `fetchLimit` of them per run.
    func replayTariffs(
        _ first: ReplayContract, _ second: ReplayContract, months: Int, now: Date = Date()
    ) async -> TariffReplay {
        let database = database
        let zone = preferences.electricityPriceZone
        let calendar = MarketCalendar.stockholm
        let fetchLimit = 100
        return await Task.detached(priority: .userInitiated) {
            let end = calendar.dateInterval(of: .month, for: now)?.start ?? now
            let start = calendar.date(byAdding: .month, value: -months, to: end) ?? end
            let usage = database.charging.finishedSessions().compactMap { session -> TariffReplay.Usage? in
                guard session.place == .home, let ended = session.endedAt, ended > start, session.startedAt < end else { return nil }
                let measured = session.wallbox?.energyKwh ?? 0
                return TariffReplay.Usage(
                    startedAt: session.startedAt, endedAt: ended,
                    energyKwh: measured > 0 ? measured : session.energyDeliveredKwh,
                    samples: database.charging.chargingSamples(for: session.id))
            }
            var market: [ElectricityPricePoint] = []
            if first.kind.needsMarketPrices || second.kind.needsMarketPrices {
                market = await ElectricityPriceService.shared.prices(for: zone)
                let covered = Set(market.map { calendar.startOfDay(for: $0.startDate) })
                let needed = Set(usage.flatMap { [$0.startedAt, $0.endedAt].map { calendar.startOfDay(for: $0) } })
                for day in needed.subtracting(covered).sorted(by: >).prefix(fetchLimit) {
                    guard !Task.isCancelled else { break }
                    market = await ElectricityPriceService.shared.historicalPrices(zone: zone, day: day)
                }
            }
            return TariffReplay.run(
                usage: usage, period: start..<end, first: first, second: second, market: market, calendar: calendar)
        }.value
    }

    // MARK: Attachments

    func attachments(sessionID: String) -> [SessionAttachment] { database.costs.attachments(sessionID: sessionID) }

    func attachmentData(id: String) -> Data? { database.costs.attachmentData(id: id) }

    func addAttachment(vin: String, sessionID: String, fileName: String, data: Data) -> Bool {
        database.costs.addAttachment(vin: vin, sessionID: sessionID, fileName: fileName, data: data)
    }

    func removeAttachment(id: String) -> Bool { database.costs.removeAttachment(id: id) }

    // MARK: Employer statement

    /// One car's finished sessions in the month, at home and optionally public.
    func chargingStatement(vin: String, month: String, includesPublic: Bool) async -> ChargingStatement {
        let database = database
        let policy = preferences.electricityRatePolicy
        let price = preferences.electricityPricePerKwh
        let currency = preferences.currencySymbol
        return await Task.detached(priority: .userInitiated) {
            let sessions = database.charging.finishedSessions(vin: vin).filter {
                MonthlyVehicleTotals.monthKey($0.startedAt) == month && (includesPublic || $0.place == .home)
            }
            return ChargingStatement.build(
                sessions: sessions, contracts: database.costs.contracts(), policy: policy,
                fallbackPricePerKwh: price, fallbackCurrency: currency
            ) { database.charging.chargingSamples(for: $0) }
        }.value
    }

    /// Months with finished sessions for the car, newest first.
    func chargingStatementMonths(vin: String) async -> [String] {
        let database = database
        return await Task.detached(priority: .userInitiated) {
            Set(database.charging.finishedSessions(vin: vin).map { MonthlyVehicleTotals.monthKey($0.startedAt) })
                .sorted(by: >)
        }.value
    }

    // MARK: Savings

    /// Every month on record, the archived sums included.
    func chargingSavings(vin: String) async -> ChargingSavings.Summary {
        let database = database
        let policy = preferences.electricityRatePolicy
        return await Task.detached(priority: .userInitiated) {
            let months = database.history.monthlyTotals(for: vin, policy: policy).compactMapValues { totals in
                totals.homeSessions.map { (sums: totals.savings ?? .init(), homeSessions: $0) }
            }
            return ChargingSavings.summary(
                months: months, currentMonth: MonthlyVehicleTotals.monthKey(Date()), policy: policy)
        }.value
    }

    // MARK: Receipts

    struct ReceiptPreview: Sendable {
        var proposals: [ReceiptMatching.Proposal]
        var sessions: [String: HistoricalChargingSession]
        var skippedRows: Int
    }

    func receiptPreview(
        table: StatementTable, mapping: [StatementField: Int], vin: String
    ) async -> ReceiptPreview {
        let database = database
        let currency = preferences.currencySymbol
        return await Task.detached(priority: .userInitiated) {
            let read = StatementRow.read(table, mapping: mapping, defaultCurrency: currency)
            let sessions = database.charging.finishedSessions(vin: vin)
            let known = database.costs.receiptFingerprints()
            return ReceiptPreview(
                proposals: ReceiptMatching.propose(receipts: read.rows, sessions: sessions,
                                                   imported: known.fingerprints, linked: known.sessions),
                sessions: Dictionary(sessions.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a }),
                skippedRows: read.skipped)
        }.value
    }

    func importReceipts(_ imports: [ReceiptImport], vin: String, fileName: String) -> Int? {
        database.costs.importReceipts(imports, vin: vin, fileName: fileName)
    }

    func costImports(_ kind: CostImportBatch.Kind) -> [CostImportBatch] { database.costs.batches(kind) }

    @discardableResult
    func removeCostImport(id: String) -> Bool {
        removing(.costImport, Self.costImportRows(id)) { database.costs.removeBatch(id: id) }
    }

    // MARK: Bills

    var importedBillFingerprints: Set<String> { database.costs.billFingerprints() }

    func importBill(_ lines: [(line: BillLine, fingerprint: String)], fileName: String) -> String? {
        database.costs.importBill(lines, fileName: fileName)
    }

    /// The bill against the home sessions of every vehicle, since one meter feeds them all.
    /// A charger's own reading is used where there is one, because the bill counts at the wall.
    func reconcileBill(batch: String) async -> (Result<BillReconciliation, BillReconciliation.Failure>, batterySideSessions: Int) {
        let database = database
        return await Task.detached(priority: .userInitiated) {
            let lines = database.costs.billLines(batch: batch)
            let start = lines.map(\.start).min() ?? .distantFuture
            let end = lines.map { $0.end ?? $0.start }.max() ?? .distantPast
            var batterySide = 0
            let sessions = database.charging.finishedSessions().compactMap { session -> BillReconciliation.Session? in
                guard session.place == .home, let endedAt = session.endedAt,
                      endedAt > start, session.startedAt < end else { return nil }
                if session.wallbox == nil { batterySide += 1 }
                return BillReconciliation.Session(
                    start: session.startedAt, end: endedAt,
                    energyKwh: session.wallbox?.energyKwh ?? session.energyDeliveredKwh, vin: session.vin)
            }
            let result = Result { try BillReconciliation.build(lines: lines, sessions: sessions) }
                .mapError { $0 as? BillReconciliation.Failure ?? .empty }
            return (result, batterySide)
        }.value
    }
}
