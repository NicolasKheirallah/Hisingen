import Foundation

extension VehicleDatabase {
    func annualOwnershipCosts(vin: String, policy: ElectricityRatePolicy, now: Date) throws -> [AnnualOwnershipCost] {
        guard !vin.normalizedVIN.isEmpty else { return [] }
        let calendar = MonthlyVehicleRollup.calendar
        let currentYear = calendar.component(.year, from: now)
        return try db.withTransaction(writing: false) {
            var values: [Int: AnnualOwnershipCost] = [:]

            for month in try monthlyHistory.readMonths(vin: vin) {
                guard let year = Int(month.month.prefix(4)), year <= currentYear else { continue }
                var row = values[year] ?? AnnualOwnershipCost(year: year)
                if let distance = month.distanceKm { row.distanceKm = (row.distanceKm ?? 0) + distance }
                if let energy = month.chargingEnergyKwh { row.chargingEnergyKwh = (row.chargingEnergyKwh ?? 0) + energy }
                row.missingCosts += month.unpricedSessions(policy: policy)
                for (currency, amount) in month.chargingCosts(policy: policy) {
                    row.add(amount, kind: .charging, currency: currency)
                }
                values[year] = row
            }

            let query = """
                SELECT date, liters * price_per_liter, currency_code, 0 FROM fuel_entries WHERE vin = ? AND date <= ?
                UNION ALL
                SELECT date, cost, currency_code, 1 FROM maintenance_entries WHERE vin = ? AND date <= ?;
                """
            try db.query(sql: query) { stmt in
                try stmt.bindText(vin, at: 1)
                try stmt.bindDate(now, at: 2)
                try stmt.bindText(vin, at: 3)
                try stmt.bindDate(now, at: 4)
            } process: { stmt in
                while try stmt.stepOrThrow() {
                    guard let date = stmt.columnDate(at: 0) else { continue }
                    let year = calendar.component(.year, from: date)
                    let kind: AnnualOwnershipCost.Kind = stmt.columnInt64(at: 3) == 0 ? .fuel : .maintenance
                    values[year, default: AnnualOwnershipCost(year: year)]
                        .add(stmt.columnDouble(at: 1), kind: kind, currency: stmt.columnText(at: 2))
                }
            }

            let ownership = try db.query(sql: """
                SELECT purchase_price, purchase_date, annual_decline_percent, currency_code
                FROM vehicle_ownership WHERE vin = ?;
                """) { stmt in
                try stmt.bindText(vin, at: 1)
            } process: { stmt -> (DepreciationAssumption, String?)? in
                guard try stmt.stepOrThrow(), let price = stmt.columnDouble(at: 0), let date = stmt.columnDate(at: 1),
                      let decline = stmt.columnDouble(at: 2) else { return nil }
                return (DepreciationAssumption(purchasePrice: price, purchaseDate: date, annualDeclinePercent: decline),
                        stmt.columnText(at: 3))
            }
            if let (assumption, currency) = ownership, assumption.purchaseDate <= now, assumption.isUsable {
                let purchaseYear = calendar.component(.year, from: assumption.purchaseDate)
                for year in max(purchaseYear, currentYear - 29)...currentYear {
                    guard let start = calendar.date(from: DateComponents(year: year, month: 1, day: 1)),
                          let end = calendar.date(byAdding: .year, value: 1, to: start),
                          let figure = Depreciation.figure(assumption: assumption, periodStart: start,
                                                           periodEnd: min(end, now)) else { continue }
                    values[year, default: AnnualOwnershipCost(year: year)]
                        .add(figure.periodLoss, kind: .depreciation, currency: currency)
                }
            }

            return values.values.sorted { $0.year > $1.year }
        }
    }
}
