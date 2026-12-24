import Foundation
@testable import HisingenSupport

extension VehicleState {
    var totalCombinedRangeKm: Int? {
        switch powertrain {
        case .bev:
            return rangeKm
        case .ice:
            return fuelRangeKm
        case .phev, .mildHybrid:
            if let e = rangeKm, let f = fuelRangeKm { return e + f }
            return rangeKm ?? fuelRangeKm
        case .unknown:
            if let e = rangeKm, let f = fuelRangeKm { return e + f }
            return rangeKm ?? fuelRangeKm
        }
    }

    var primaryRangeKm: Int? {
        totalCombinedRangeKm ?? rangeKm ?? fuelRangeKm
    }

    /// Whether the backend explicitly reports the signed-in account as the vehicle's owner.
    /// Tri-state on purpose: `false` only when `GetMyCars` returned `userIsOwner == false`;
    /// `nil` (absent flag, Volvo, or pre-capability snapshot) means unknown and must never
    /// block a command.
    var accountOwnsVehicle: Bool? {
        otaCapabilities?.userIsOwner
    }

    var isAwaitingVehicleConfirmation: Bool {
        commandState.receipts.contains { $0.status.isAwaiting }
    }

    var formattedBuildWeek: String? {
        guard let raw = structureWeek?.trimmingCharacters(in: .whitespacesAndNewlines), raw.count >= 6 else {
            return structureWeek
        }
        let year = raw.prefix(4)
        let week = raw.suffix(2)
        return "\(year) · W\(week)"
    }

    var formattedServiceTrigger: String? {
        guard let raw = serviceTrigger?.uppercased().trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else {
            return nil
        }
        if raw.contains("CALENDAR") || raw.contains("TIME") {
            return L10n.text("Time")
        } else if raw.contains("DISTANCE") || raw.contains("MILE") || raw.contains("KM") {
            return L10n.text("Distance")
        } else if raw.contains("HOUR") || raw.contains("ENGINE") {
            return L10n.text("Operating hours")
        }
        return raw.replacingOccurrences(of: "_", with: " ").capitalized
    }

    var formattedSteeringOrientation: String? {
        guard let raw = steeringOrientation?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else {
            return nil
        }
        let upper = raw.uppercased()
        if upper == "LEFT" || upper.contains("LHD") {
            return L10n.text("Left-hand drive")
        } else if upper == "RIGHT" || upper.contains("RHD") {
            return L10n.text("Right-hand drive")
        }
        return raw.capitalized
    }

    var isCharging: Bool { chargingState.isActivelyCharging }

    /// The one battery-level answer every surface reads. Charging only softens the reading
    /// above the low thresholds: a critically low pack is an alarm whether or not it is on a
    /// charger, which is what the hero gauge already showed while the menu bar showed green.
    var batteryLevel: BatteryLevel {
        guard let percentage = batteryPercentage else { return .normal }
        if percentage <= BatteryLevel.criticalPercentage { return .critical }
        if percentage <= BatteryLevel.lowPercentage { return .low }
        guard isCharging else { return .normal }
        return percentage >= BatteryLevel.chargingCompletePercentage ? .chargingComplete : .charging
    }

    /// How long a started climate is assumed to still run when the car cannot say.
    /// Only used for a provider with no climate-status resource, so this window is the sole bound.
    static let unobservableClimateSessionLimit: TimeInterval = 30 * 60

    /// Volvo publishes no climate-status resource, so `climateStatus` is always nil there and
    /// every Start/Stop decision read `false`: the app could start a climate it had no way to
    /// stop, the Now row said "Unavailable", and the climate polling cadence never engaged. The
    /// command ledger does know a start was accepted, so it stands in when the car says nothing.
    var isClimateActive: Bool {
        if let active = climateStatus?.activity.isActiveSession { return active }
        return receiptClimateIsRunning
    }

    /// True when no climate status is available but the newest climate receipt is a start that was
    /// not refused and is still inside the session window. A later stop, or an expired window,
    /// ends it, so the button reverts to Start on its own.
    var receiptClimateIsRunning: Bool {
        let climateReceipts = commandState.receipts
            .filter { $0.commandIdentifier == "start-climate" || $0.commandIdentifier == "stop-climate" }
            .sorted { $0.issuedAt > $1.issuedAt }
        guard let latest = climateReceipts.first,
              latest.commandIdentifier == "start-climate",
              !latest.status.isTimedOut else { return false }
        return Date().timeIntervalSince(latest.issuedAt) < Self.unobservableClimateSessionLimit
    }

    /// Models that share the 2024 long-range pack revision (82 kWh nominal, 79 kWh usable).
    private var hasSharedPack2024: Bool {
        guard let yearInt = modelYear.flatMap(Int.init), yearInt >= 2024 else { return false }
        return model == .polestar2 || model == .volvoXC40 || model == .volvoEX40 || model == .volvoC40 || model == .volvoEC40
    }

    /// Year/powertrain-aware refinement on top of `VehicleModelFamily.nominalBatteryCapacityKwh`
    /// (the base per-model table) – not an independent capacity table. A plug-in hybrid is
    /// resolved before the shared 2024 pack, so an XC40 Twin Engine never inherits the
    /// battery-electric 82 kWh revision. Falls through to the base table when this vehicle
    /// has no year-specific pack and no plug-in figure of its own.
    var factoryNominalBatteryCapacityKwh: Double {
        guard model.isKnown else { return 0.0 }
        if let phev = phevBatteryReference { return phev.nominalKwh }
        if hasSharedPack2024 { return 82.0 }
        return model.nominalBatteryCapacityKwh
    }

    var factoryUsableBatteryCapacityKwh: Double {
        guard model.isKnown else { return 0.0 }
        if let phev = phevBatteryReference { return phev.usableKwh }
        if hasSharedPack2024 { return 79.0 }
        return model.nominalUsableCapacityKwh
    }

    /// Electric WLTP used as a range denominator. Battery-electric cars use the model-family
    /// table. A plug-in hybrid uses only its own electric figure, never the battery-electric
    /// range that shares the model name. `nil` when that electric figure is unknown.
    var referenceElectricWltpRangeKm: Double? {
        if powertrain == .phev {
            guard let kilometers = phevBatteryReference?.electricWltpKm, kilometers > 0 else { return nil }
            return kilometers
        }
        guard model.hasModelReferenceSpecs, model.nominalWltpRangeKm > 0 else { return nil }
        return model.nominalWltpRangeKm
    }

    /// Plug-in pack figures. SPA cars keep the year split (11.6 kWh, then 18.8 kWh from 2022)
    /// and have no single electric WLTP here, so range health stays unavailable for them.
    /// The XC40 Twin Engine pack did not take that 2022 enlargement.
    private struct PhevBatteryReference {
        var nominalKwh: Double
        var usableKwh: Double
        var electricWltpKm: Double?
    }

    private var phevBatteryReference: PhevBatteryReference? {
        guard powertrain == .phev, model.isKnown else { return nil }
        switch model {
        case .volvoXC40:
            // CMA T4/T5 Twin Engine and T5 Recharge: 10.7 kWh gross, 8.5 kWh usable.
            // Published electric WLTP is 41–45 km depending on wheels. 45 km is the
            // headline figure, the same single-number convention as the battery-electric
            // table. The car starts in Hybrid, whose full-charge start value is lower
            // than the Pure figure this rating describes. Volvo does not publish that
            // Hybrid value, so it is not stored as a second denominator.
            return PhevBatteryReference(nominalKwh: 10.7, usableKwh: 8.5, electricWltpKm: 45)
        case .volvoXC60, .volvoXC90, .volvoS60, .volvoS90, .volvoV60, .volvoV90:
            guard let yearInt = modelYear.flatMap(Int.init) else {
                return PhevBatteryReference(nominalKwh: 0, usableKwh: 0, electricWltpKm: nil)
            }
            if yearInt >= 2022 {
                return PhevBatteryReference(nominalKwh: 18.8, usableKwh: 14.9, electricWltpKm: nil)
            }
            return PhevBatteryReference(nominalKwh: 11.6, usableKwh: 9.1, electricWltpKm: nil)
        default:
            return nil
        }
    }

    /// Where a reference capacity came from. Returning the source alongside the number lets a
    /// display label its row from the same resolution the estimator computes with, instead of
    /// re-deriving which input won.
    enum CapacityReference: Equatable, Sendable {
        case userEntered(Double)
        case providerReported(Double)
        case modelReference(Double)

        var kwh: Double {
            switch self {
            case .userEntered(let value): return value
            case .providerReported(let value): return value
            case .modelReference(let value): return value
            }
        }
    }

    /// Reference capacity for energy, cost and charging-loss estimates. Deliberately excludes
    /// the provider's reported pack size: a partial or round-number report would move money
    /// figures, while the model table is stable for a given vehicle and year.
    func configuredCapacityReference(specification: VehicleSpecificationOverride?) -> CapacityReference {
        if let entered = specification?.usableBatteryCapacityKwh {
            return .userEntered(entered)
        }
        return .modelReference(factoryUsableBatteryCapacityKwh)
    }

    /// Reference capacity for state-of-health and for the capacity the vehicle reports about
    /// itself. The provider's own pack size is a better input than the model table, so it slots
    /// between the user's figure and the table. `nil` only when nothing usable is known.
    func measuredCapacityReference(specification: VehicleSpecificationOverride?) -> CapacityReference? {
        if let entered = specification?.usableBatteryCapacityKwh {
            return .userEntered(entered)
        }
        if let reported = energy.reportedBatteryCapacityKwh, reported > 0 {
            return .providerReported(reported)
        }
        let factory = factoryUsableBatteryCapacityKwh
        return factory > 0 ? .modelReference(factory) : nil
    }

    var batteryDegradationPercent: Double? {
        // Neither provider exposes a validated measured capacity or SoH value. This property
        // represents that absence and stays nil. The separate BatteryHealthEstimate type holds
        // Hisingen's remembered full-charge range calculation.
        return nil
    }

    /// Every capacity figure below is interpolated from `factoryNominalBatteryCapacityKwh`/
    /// `factoryUsableBatteryCapacityKwh` – the same computed values shown elsewhere in the UI –
    /// rather than restated as separate hardcoded numbers, so this description can't silently
    /// drift out of sync with them. Only the chemistry/module/voltage prose is hand-authored.
    ///
    /// Some branches below (Polestar 2 and Volvo XC40-family "Standard Range," Volvo EX30
    /// "Standard Range") describe real-world pack variants that exist in the market but that
    /// `VehicleModelFamily.nominalBatteryCapacityKwh` has no signal to distinguish from the
    /// higher-capacity variant of the same model – the current capacity table only knows one
    /// figure per model family (plus year), not per-trim. Those branches are therefore currently
    /// unreachable; they're left in place, clearly labelled, rather than silently deleted, in
    /// case a future capability signal makes the distinction possible.
    var batteryPackDescription: String {
        let nominal = factoryNominalBatteryCapacityKwh
        let usable = factoryUsableBatteryCapacityKwh
        // Formatted with the plain (locale-invariant) `String(format:)` overload – matching
        // `Format.swift`'s convention for every other numeric readout in the app – rather than
        // `L10n.format`, whose `locale:` argument follows the interface language/system region
        // and would otherwise render these as "78,0 kWh" under a comma-decimal locale.
        let nominalText = String(format: "%.1f", nominal)
        let usableText = String(format: "%.1f", usable)
        let nominalWhole = String(format: "%.0f", nominal)
        switch model {
        case .polestar2:
            if nominal >= 80.0 {
                return L10n.format("%@ kWh Long Range (CATL · 27 Modules / 324 Cells · 400V)", nominalText)
            } else if nominal >= 75.0 {
                return L10n.format("%@ kWh Long Range (LG Energy / CATL · 27 Modules / 324 Cells · 400V)", nominalText)
            } else {
                // Unreachable with the current capacity table – see the type-level comment above.
                return L10n.text("69.0 kWh Standard Range (CATL · 24 Modules / 288 Cells · 400V)")
            }
        case .polestar3:
            return L10n.format("%@ kWh Extended Range (CATL · 17 Modules / 204 Cells · 400V)", nominalText)
        case .polestar4:
            return L10n.format("%@ kWh Long Range (CATL / VREMT · %@ kWh Nominal · 400V)", nominalWhole, nominalWhole)
        case .polestar1:
            return L10n.format("%@ kWh High-Output Hybrid (%@ kWh Usable · Triple Pack)", nominalText, usableText)
        case .volvoEX30:
            if nominal >= 65.0 {
                return L10n.format("%@ kWh Extended Range (NMC · %@ kWh Usable · 400V)", nominalText, usableText)
            } else {
                // Unreachable with the current capacity table – see the type-level comment above.
                return L10n.text("51.0 kWh Standard Range (LFP · 49.0 kWh Usable · 400V)")
            }
        case .volvoEX90, .volvoES90:
            return L10n.format("%@ kWh Extended Range (CATL · %@ kWh Usable · 400V)", nominalText, usableText)
        case .volvoXC40, .volvoEX40, .volvoC40, .volvoEC40:
            if powertrain == .phev, model == .volvoXC40 {
                return L10n.format("%@ kWh Lithium-ion Pack", nominalText)
            }
            if nominal >= 80.0 {
                return L10n.format("%@ kWh Long Range (CATL · %@ kWh Usable · 400V)", nominalText, usableText)
            } else if nominal >= 75.0 {
                return L10n.format("%@ kWh Long Range (LG Energy / CATL · %@ kWh Usable · 400V)", nominalText, usableText)
            } else {
                // Unreachable with the current capacity table – see the type-level comment above.
                return L10n.text("69.0 kWh Standard Range (CATL · 64.0 kWh Usable · 400V)")
            }
        case .volvoXC60, .volvoXC90, .volvoS60, .volvoS90, .volvoV60, .volvoV90:
            if powertrain == .phev {
                if nominal >= 16.0 {
                    return L10n.format("%@ kWh T8 Recharge PHEV (96 Cells · %@ kWh Usable)", nominalText, usableText)
                } else {
                    return L10n.format("%@ kWh T8 Twin Engine PHEV (%@ kWh Usable)", nominalText, usableText)
                }
            }
            return L10n.format("%@ kWh High-Voltage Pack", nominalText)
        default:
            if nominal > 0 {
                return L10n.format("%@ kWh Lithium-ion Pack", nominalText)
            }
            return L10n.text("High-Voltage Traction Battery")
        }
    }

    /// Derived label. Neither provider exposes a measured SoH, so `batteryDegradationPercent` is
    /// always nil and this always reads "Unavailable". The Optimal / Good / Normal / Service
    /// Advised ladder that used to sit behind that check is unreachable and was removed; restore
    /// it from history when a verified SoH source lands.
    var batteryHealthStatus: String {
        L10n.text("Unavailable")
    }

    /// Fuel reading at or below which the summary reports "Low fuel".
    private static let lowFuelPercentage = 12.0

    var stateSummary: VehicleStateSummary {
        if exteriorStatus?.alarmTriggered == true {
            return VehicleStateSummary(message: L10n.text("Alarm triggered"), severity: .critical, kind: .alarm)
        }
        // A plugged-in pack is already being fixed, so the summary only raises the alarm while it
        // is discharging. The hero gauge's `batteryLevel` stays critical either way.
        if let battery = batteryPercentage, battery <= BatteryLevel.criticalPercentage, !isCharging, powertrain.hasElectricRange {
            return VehicleStateSummary(message: L10n.text("Low battery"), severity: .critical, kind: .lowBattery)
        }
        if let fuel = fuelLevelPercent, fuel <= Self.lowFuelPercentage, powertrain.hasFuelRange {
            return VehicleStateSummary(message: L10n.text("Low fuel"), severity: .critical, kind: .lowFuel)
        }
        if let openings = exteriorStatus?.itemsNeedingAttention, !openings.isEmpty {
            if openings.count == 1, let only = openings.first {
                return VehicleStateSummary(message: L10n.format("%@ open", only.displayName), severity: .warning, kind: .openings)
            }
            return VehicleStateSummary(message: L10n.format("%d items open", openings.count), severity: .warning, kind: .openings)
        }
        if exteriorStatus?.isLocked == false {
            return VehicleStateSummary(message: L10n.text("Unlocked"), severity: .warning, kind: .unlocked)
        }
        if chargingState == .fault {
            return VehicleStateSummary(message: L10n.text("Charging fault"), severity: .warning, kind: .chargingFault)
        }
        if serviceWarning {
            return VehicleStateSummary(message: L10n.text("Service warning"), severity: .warning, kind: .service)
        }
        if let fluid = fluidWarnings.first {
            return VehicleStateSummary(message: fluid, severity: .warning, kind: .fluid)
        }
        if let warning = healthDetails?.warnings.first {
            return VehicleStateSummary(message: warning.displayName, severity: .warning, kind: .warning(warning))
        }
        if healthDetails?.tyres.contains(where: { $0.warning.needsAttention }) == true {
            return VehicleStateSummary(message: L10n.text("Tyre pressure warning"), severity: .warning, kind: .tyrePressure)
        }
        if softwareInfo?.hasActionableFailure() == true {
            return VehicleStateSummary(message: L10n.text("Software update failed"), severity: .warning, kind: .softwareFailure)
        }
        if case .unavailable = availability {
            return VehicleStateSummary(message: availability.displayName, severity: .warning, kind: .unavailable)
        }
        if isEngineRunning == true {
            return VehicleStateSummary(message: L10n.text("Engine running"), severity: .good, kind: .engineRunning)
        }
        if exteriorStatus?.isLocked == true {
            return VehicleStateSummary(message: L10n.text("Vehicle secured"), severity: .good, kind: .secured)
        }
        return VehicleStateSummary(message: L10n.text("No active warnings reported"), severity: .neutral, kind: .quiet)
    }

    var capabilityProfile: VehicleCapabilityProfile {
        VehicleCapabilityProfile(modelName: modelName, vin: vin, probed: probedCapabilities,
                                 advertised: otaCapabilities?.advertisedCapabilities ?? [:])
    }

    var isPluggedIn: Bool? {
        switch chargerConnection {
        case .connected, .fault: return true
        case .disconnected: return false
        case .unknown: return nil
        }
    }

    var isComplete: Bool {
        if chargingState == .complete { return true }
        guard let batteryPercentage else { return false }
        if let chargeTargetPercentage {
            return batteryPercentage >= Double(chargeTargetPercentage) - 0.5
        }
        return batteryPercentage >= 99.5
    }

    var model: VehicleModel { VehicleModel(modelName: modelName, vin: vin) }

    var isVolvo: Bool {
        VehicleBrand.isVolvoVIN(vin)
    }

    var estimatedChargingCompletion: Date? {
        guard isCharging, let minutes = remainingChargingMinutes, minutes > 0 else { return nil }
        guard !hasOldData() else { return nil }
        let completion = (reportedDate(for: .charging) ?? vehicleReportedAt ?? fetchedAt).addingTimeInterval(TimeInterval(minutes * 60))
        return completion > Date() ? completion : nil
    }

    var formattedCompletionTime: String? {
        guard let minutes = remainingChargingMinutes, minutes > 0, isCharging else { return nil }
        // Same guard as `estimatedChargingCompletion` above, and for the same reason. Without
        // it a retained "80 minutes remaining" reported three hours ago rendered as
        // "Ready at 14:05 · 1h20m remaining" at 17:00: a completion time already in the past,
        // stated in the present tense on the Charging card's second line.
        guard !hasOldData() else { return nil }
        return Format.completionTime(from: minutes, baseDate: reportedDate(for: .charging) ?? vehicleReportedAt ?? fetchedAt)
    }

    func liveChargingDraw(now: Date = Date()) -> String? {
        guard isCharging, hasFreshReading(.charging, now: now),
              !freshness.retainedDataCategories.contains(.chargingDetails) else { return nil }
        var readings: [String] = []
        if let watts = chargingPowerWatts, watts >= 0 { readings.append(Format.kilowatts(watts: watts)) }
        if let amps = chargingCurrentAmps, amps >= 0 { readings.append(Format.amps(amps)) }
        return readings.isEmpty ? nil : readings.joined(separator: " · ")
    }

    func formattedChargingRate(unit: DistanceUnit) -> String? {
        guard let watts = chargingPowerWatts, watts > 0, isCharging else { return nil }


        guard let consumption = model.averageConsumptionWhPerKm else { return nil }
        return Format.chargingRateFormatted(powerWatts: watts, consumptionWhPerKm: consumption, unit: unit)
    }

    /// What the car is doing right now, in one sentence built only from reported signals.
    /// `nil` when nothing is actively happening, so the header can show the data age instead.
    /// Energy first, then cabin: this is the operational answer, while `stateSummary` is the
    /// safety answer; the two are shown together and never say the same thing.
    var activeVerdict: String? { activeVerdict(now: Date()) }

    /// Minutes of climate left, counted down from the car's own report. Nil when the car gave no
    /// time, or gave one without saying when: an undated figure cannot be counted down.
    func climateMinutesRemaining(now: Date = Date()) -> Int? {
        guard let minutes = climateStatus?.timeRemainingMinutes,
              let reportedAt = reportedDate(for: .climateStatus) else { return nil }
        return ClimateCountdown.minutesRemaining(reported: minutes, at: reportedAt, now: now)
    }

    func activeVerdict(now: Date) -> String? {
        if isCharging {
            if let minutes = remainingChargingMinutes, minutes > 0, !hasOldData() {
                return L10n.format("Charging, ready at %@",
                                   Format.completionTime(
                                       from: minutes,
                                       baseDate: reportedDate(for: .charging) ?? vehicleReportedAt ?? fetchedAt))
            }
            if let watts = chargingPowerWatts, watts > 0 {
                return L10n.format("Charging at %@", Format.powerKw(Double(watts) / 1000))
            }
            return L10n.text("Charging")
        }
        if chargingState == .discharging {
            return L10n.text("Discharging")
        }
        // "Charging complete" is only honest while the reading is: an hours-old
        // snapshot must fall through so the header can show the data age instead.
        if chargingState == .complete, batteryPercentage != nil, !hasOldData() {
            return L10n.text("Charging complete")
        }
        if isClimateActive {
            if let minutes = climateMinutesRemaining(now: now) {
                return L10n.format("Climate running, %d min remaining", minutes)
            }
            return L10n.text("Climate running")
        }
        return nil
    }

    var freshnessDescription: String {
        var base: String
        if hasOldData() {
            base = L10n.format("Vehicle asleep · Updated %@", Format.relativeAge(since: dataTimestamp))
            // A refresh against a sleeping car returns the same reading, so without the check
            // time a successful refresh changed nothing on screen and read as broken.
            if vehicleReportedAt != nil {
                base = L10n.format("%@ · Checked %@", base, Format.relativeAge(since: fetchedAt))
            }
        } else {
            base = L10n.format("Updated %@", Format.relativeAge(since: dataTimestamp))
        }
        // The configured primary is the Developer Portal; when the consumer Polestar ID
        // session served this reading instead, the age line says which credential answered.
        guard freshness.servedByFallback == true else { return base }
        return L10n.format("%@ (via Polestar ID)", base)
    }

    var dataTimestamp: Date { vehicleReportedAt ?? fetchedAt }

    /// Whether the *reading* is old. A statement about the car, and what presentation should
    /// follow.
    ///
    /// This is separate from ``isStale(at:)`` because the two questions have different answers.
    /// The 120-second grace below belongs to the app's polling, not to the data: applying it to
    /// `isStale()` meant that for two minutes after every poll a three-hour-old reading rendered
    /// as fresh — exactly the window a user is most likely to be looking at it.
    func hasOldData(at date: Date = Date()) -> Bool {
        let threshold: TimeInterval = isCharging ? 15 * 60 : 60 * 60
        return date.timeIntervalSince(dataTimestamp) > threshold
    }

    /// Whether the connection looks broken: nothing polled recently *and* the reading is old.
    /// Kept for the surfaces that speak about Hisingen's connection — the menu-bar offline glyph
    /// and the notification conditions — rather than about the car.
    func isStale(at date: Date = Date()) -> Bool {
        if date.timeIntervalSince(fetchedAt) < 120 { return false }
        return hasOldData(at: date)
    }

    /// Readings whose own report time is older than `maximumAge`, oldest first.
    ///
    /// `hasOldData()` judges the whole snapshot by its newest timestamp. That cannot express what
    /// providers actually do: Volvo refreshes each resource on its own schedule, so one successful
    /// refresh can carry today's doors and yesterday's odometer. Per-reading dates make the
    /// difference visible, and this names the domains it affects.
    ///
    /// Readings with no report time are omitted rather than guessed at; a provider that does not
    /// timestamp a domain is not evidence that the domain is stale.
    func staleReadings(maximumAge: TimeInterval = 12 * 60 * 60,
                       at date: Date = Date()) -> [VehicleReading] {
        VehicleReading.allCases
            .compactMap { reading -> (reading: VehicleReading, reportedAt: Date)? in
                guard let reportedAt = reportedDate(for: reading) else { return nil }
                return (reading, reportedAt)
            }
            .filter { date.timeIntervalSince($0.reportedAt) > maximumAge }
            .sorted { $0.reportedAt < $1.reportedAt }
            .map(\.reading)
    }
}
