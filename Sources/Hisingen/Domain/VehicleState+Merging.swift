import Foundation

extension VehicleState {
    mutating func applyLiveUpdate(_ update: VehicleLiveUpdate, receivedAt: Date = Date()) {
        switch update {
        case .connected:
            return
        case .battery(let battery):
            let reportedAt = battery.reportedAt
            var appliedReading = false
            if shouldApplyLiveReading(.battery, reportedAt: reportedAt) {
                if let value = battery.batteryPercentage {
                    energy.batteryPercentage = value
                    freshness.readingObservations?[.battery] = .init(fetchedAt: receivedAt, source: .liveStream)
                    if let reportedAt { freshness.readingDates[.battery] = reportedAt }
                }
                energy.diagnostics = battery.diagnostics
                energy.diagnostics?.unknownWireFields = battery.unknownFields
                energy.reportedBatteryCapacityKwh = battery.reportedBatteryCapacityKwh
                    ?? energy.reportedBatteryCapacityKwh
                appliedReading = true
            }
            if let value = battery.rangeKm,
               shouldApplyLiveReading(.range, reportedAt: reportedAt) {
                energy.rangeKm = value
                freshness.readingObservations?[.range] = .init(fetchedAt: receivedAt, source: .liveStream)
                if let reportedAt { freshness.readingDates[.range] = reportedAt }
                appliedReading = true
            }
            let hasChargingReading = battery.estimatedChargingTimeToFullMinutes != nil
                || battery.chargingState != nil
                || battery.chargerConnection != .unknown
                || battery.chargingType != .unknown
                || battery.chargingPowerWatts != nil
                || battery.chargingCurrentAmps != nil
                || battery.chargingVoltageVolts != nil
            if hasChargingReading,
               shouldApplyLiveReading(.charging, reportedAt: reportedAt) {
                energy.estimatedTimeToFullMinutes = battery.estimatedChargingTimeToFullMinutes
                    ?? energy.estimatedTimeToFullMinutes
                energy.chargingState = battery.chargingState ?? energy.chargingState
                if battery.chargingState != nil {
                    freshness.readingObservations?[.charging] = .init(fetchedAt: receivedAt, source: .liveStream)
                }
                if battery.chargerConnection != .unknown {
                    energy.connection = battery.chargerConnection
                }
                if battery.chargingType != .unknown {
                    energy.type = battery.chargingType
                }
                energy.powerWatts = battery.chargingPowerWatts ?? energy.powerWatts
                energy.currentAmps = battery.chargingCurrentAmps ?? energy.currentAmps
                energy.voltageVolts = battery.chargingVoltageVolts ?? energy.voltageVolts
                energy.dropStalePowerFlow()
                if let reportedAt { freshness.readingDates[.charging] = reportedAt }
                appliedReading = true
            }
            if appliedReading { advanceVehicleReportedAt(to: reportedAt) }
        case .exterior(let exterior, let reportedAt):
            let date = exterior.reportedAt ?? reportedAt
            let merged = exterior.merging(previous: exteriorStatus)
            var next = exteriorStatus ?? merged
            var appliedReading = false
            if shouldApplyLiveReading(.openings, reportedAt: date) {
                next.openings = merged.openings
                if !exterior.openings.isEmpty {
                    freshness.readingObservations?[.openings] = .init(fetchedAt: receivedAt, source: .liveStream)
                }
                next.isTailgateLocked = merged.isTailgateLocked
                if let date { freshness.readingDates[.openings] = date }
                appliedReading = true
            }
            if (exterior.isLocked != nil || exterior.alarmTriggered != nil),
               shouldApplyLiveReading(.locks, reportedAt: date) {
                next.isLocked = merged.isLocked
                if exterior.isLocked != nil {
                    freshness.readingObservations?[.locks] = .init(fetchedAt: receivedAt, source: .liveStream)
                }
                next.alarmTriggered = merged.alarmTriggered
                if let date { freshness.readingDates[.locks] = date }
                appliedReading = true
            }
            if appliedReading {
                if let date {
                    next.reportedAt = max(next.reportedAt ?? .distantPast, date)
                }
                exteriorStatus = next
                advanceVehicleReportedAt(to: date)
            }
        }
        freshness.fetchedAt = receivedAt
        freshness.isCached = false
    }

    func shouldApplyLiveReading(_ reading: VehicleReading, reportedAt: Date?) -> Bool {
        guard let reportedAt, let current = readingDates[reading] else { return true }
        // Strictly newer wins; equal timestamps re-applying would let out-of-order
        // same-second delivery overwrite newer with older. Future-dated clock skew
        // more than 5 minutes ahead is ignored to avoid pinning the horizon.
        if reportedAt.timeIntervalSinceNow > 5 * 60 { return false }
        return reportedAt > current
    }

    private mutating func advanceVehicleReportedAt(to reportedAt: Date?) {
        guard let reportedAt else { return }
        guard reportedAt.timeIntervalSinceNow <= 5 * 60 else { return }
        freshness.vehicleReportedAt = max(freshness.vehicleReportedAt ?? .distantPast, reportedAt)
    }

    /// How long a carried-forward reading may still stand in for a live one and earn the
    /// last-known banner. Some providers can never serve a domain again after a mode switch
    /// (the Developer Portal has no software or connectivity endpoints), so without a horizon
    /// a retained value would pin the banner forever while aging without bound. Past this
    /// window the value is stale history: the merge drops it and the freshness line carries
    /// the age instead.
    static let retainedDataHorizon: TimeInterval = 7 * 24 * 3600

    /// Whether a snapshot holds a value for `feature`, so a retained mark has something to stand
    /// in for. Without this a dwell on a domain the provider structurally never serves kept the
    /// last-known banner alive indefinitely.
    func hasRetainedValue(for feature: AppFeature) -> Bool {
        switch feature {
        case .softwareUpdates: return softwareInfo != nil
        case .vehicleWeather: return weather != nil
        case .chargingSchedule: return !energy.schedules.isEmpty || !climateTimers.isEmpty
        case .exteriorStatus: return exteriorStatus != nil
        case .tyreAndWarnings: return healthDetails != nil
        case .tripMeters: return tripComputer.manualTripKm != nil || tripComputer.automaticTripKm != nil
        case .connectivityDiagnostics: return connectivity != nil
        case .airQuality: return airQuality != nil
        case .batteryDiagnostics: return energy.diagnostics != nil
        case .vehicleLocation: return location != nil
        case .climateStatus: return climateStatus != nil
        case .vehicleHealth: return healthDetails != nil
        // Capabilities and write features have no reading of their own to retain.
        default: return false
        }
    }

    /// The date a carried-forward domain's data is anchored to, for horizon checks.
    private func lastKnownAnchorDate(for reading: VehicleReading) -> Date? {
        reportedDate(for: reading) ?? freshness.retainedDataAt
            ?? freshness.vehicleReportedAt ?? freshness.fetchedAt
    }

    func mergingLastKnown(
        from previous: VehicleState?,
        features: FeatureSelection,
        refreshedFeatures: Set<AppFeature>? = nil,
        imageBackfill: VehicleImageBackfill = .empty
    ) -> VehicleState {
        guard let previous, previous.vin == vin else {
            var unmerged = self
            unmerged.chargeLocationPresence = ChargeLocationPresence.resolve(
                location: location, locations: energy.locations, previous: nil)
            unmerged.freshness.serviceLog = ServiceRefreshLog.merging(
                incoming: self, previous: nil,
                policy: SnapshotMergePolicy(features: features, refreshedFeatures: refreshedFeatures,
                                            failedFeatures: unavailableFeatures, isCommandLocked: false, fetchedAt: fetchedAt))
            return unmerged
        }
        let isCommandLocked = (previous.optimisticCommandLockUntil ?? .distantPast) > Date()
        let policy = SnapshotMergePolicy(
            features: features,
            refreshedFeatures: refreshedFeatures,
            failedFeatures: unavailableFeatures,
            isCommandLocked: isCommandLocked,
            fetchedAt: fetchedAt
        )
        let mergedUnavailableFeatures = policy.failedFeatures.union(
            previous.unavailableFeatures.filter { !policy.wasRefreshed($0) }
        ).sorted { $0.title < $1.title }
        let connectivityIsUnsupported = probedCapabilities?.support(for: .connectivity) == .unavailable
        let mergedProbes: VehicleProbedCapabilities? = {
            guard let probedCapabilities else { return previous.probedCapabilities }
            return previous.probedCapabilities?.merging(newerProbe: probedCapabilities) ?? probedCapabilities
        }()
        // Polestar reports a single version string whose meaning flips once an update is
        // pending, so the running version drops out of the payload for the whole rollout.
        // Carry the last settled reading forward – otherwise "Installed Version" disappears
        // from the moment an update is offered until it finishes installing. The carry
        // respects the retention horizon: a provider that can no longer serve this domain
        // must not hold a nine-day-old reading up as last-known forever. The anchor date is
        // the PREVIOUS snapshot's reading date — the incoming refresh, by definition, has
        // nothing for a domain it did not serve.
        func previousReadingIsRecent(_ reading: VehicleReading) -> Bool {
            guard let date = previous.lastKnownAnchorDate(for: reading) else { return false }
            return fetchedAt.timeIntervalSince(date) < Self.retainedDataHorizon
        }
        let mergedSoftware: VehicleSoftwareInfo? = {
            guard var current = softwareInfo else {
                return policy.keep(.softwareUpdates) && previousReadingIsRecent(.software)
                    ? previous.softwareInfo : nil
            }
            if current.installedVersion == nil {
                current.installedVersion = previous.softwareInfo?.installedVersion
            }
            return current
        }()

        var merged = VehicleState(
            energy: energy.merging(previous: previous.energy, policy: policy),
            identity: identity.merging(previous: previous.identity, policy: policy, imageBackfill: imageBackfill),
            maintenance: maintenance.merging(previous: previous.maintenance, policy: policy),
            freshness: freshness.merging(previous: previous.freshness, unavailableFeatures: mergedUnavailableFeatures),
            exteriorStatus: exteriorStatus ?? (features.contains(.exteriorStatus) ? previous.exteriorStatus : nil),
            softwareInfo: mergedSoftware,
            climateStatus: VehicleClimateStatus.merging(incoming: climateStatus, previous: previous.climateStatus, policy: policy),
            climateTimers: !climateTimers.isEmpty ? climateTimers
                : (features.contains(.climateStatus) ? previous.climateTimers : []),
            tripComputer: tripComputer.merging(previous: previous.tripComputer, policy: policy),
            connectivity: connectivity ?? (features.contains(.connectivityDiagnostics) && !connectivityIsUnsupported
                && previousReadingIsRecent(.connectivity) ? previous.connectivity : nil),
            airQuality: VehicleAirQuality.merging(incoming: airQuality, previous: previous.airQuality, policy: policy),
            weather: weather ?? (features.contains(.vehicleWeather) ? previous.weather : nil),
            location: location ?? (features.contains(.vehicleLocation) ? previous.location : nil),
            probedCapabilities: mergedProbes,
            providerReport: providerReport ?? previous.providerReport,
            powertrain: powertrain == .unknown ? previous.powertrain : powertrain,
            fuelSystem: fuelSystem.merging(previous: previous.fuelSystem, policy: policy),
            // Capability data is static for a VIN and is not re-read on every refresh. Without
            // this carry-forward it survives exactly one merge, so OTA gates and control
            // settings quietly disappear a minute after launch.
            otaCapabilities: otaCapabilities ?? previous.otaCapabilities
        )
        merged.chargeLocationPresence = ChargeLocationPresence.resolve(
            location: merged.location, locations: merged.energy.locations,
            previous: previous.chargeLocationPresence)
        merged.freshness.readingDates = readingDates
        merged.freshness.metaReceivedDates = freshness.metaReceivedDates ?? previous.freshness.metaReceivedDates
        if freshness.metaEventIDs != nil || previous.freshness.metaEventIDs != nil {
            var mergedEventIDs = previous.freshness.metaEventIDs ?? [:]
            for (reading, eventID) in freshness.metaEventIDs ?? [:] {
                mergedEventIDs[reading] = eventID
            }
            merged.freshness.metaEventIDs = mergedEventIDs.isEmpty ? nil : mergedEventIDs
        }
        if energy.batteryPercentage == nil { merged.freshness.readingDates[.battery] = previous.reportedDate(for: .battery) }
        if energy.rangeKm == nil { merged.freshness.readingDates[.range] = previous.reportedDate(for: .range) }
        if maintenance.odometerKm == nil { merged.freshness.readingDates[.odometer] = previous.reportedDate(for: .odometer) }
        if maintenance.details == nil { merged.freshness.readingDates[.health] = previous.reportedDate(for: .health) }
        // A narrow poll (trip meters only, or a garage scan) fetches none of the exterior or fuel
        // resources. Their values are carried forward above, so their dates must be too – otherwise
        // the card loses the age it had and falls back to the whole snapshot's newest timestamp.
        if exteriorStatus == nil {
            merged.freshness.readingDates[.locks] = previous.reportedDate(for: .locks)
            merged.freshness.readingDates[.openings] = previous.reportedDate(for: .openings)
        }
        if fuelSystem.levelPercent == nil { merged.freshness.readingDates[.fuel] = previous.reportedDate(for: .fuel) }

        // A retained mark means "the newest refresh did not include this, and the reading we
        // kept is still recent enough to stand in for a live one". Data past the horizon is
        // stale history, not a stand-in: drop the mark so the banner cannot pin forever on a
        // domain the current provider structurally never serves.
        let previousRetainedDataIsRecent = {
            let date = previous.retainedDataAt
                ?? previous.vehicleReportedAt ?? previous.fetchedAt
            return fetchedAt.timeIntervalSince(date) < Self.retainedDataHorizon
        }
        var retained = previousRetainedDataIsRecent()
            ? Set(previous.retainedDataCategories.filter { !policy.wasRefreshed($0) })
            : []
        func markRetained(_ feature: AppFeature, currentIsMissing: Bool, previousWasPresent: Bool) {
            guard previousRetainedDataIsRecent() else { return }
            if features.contains(feature), policy.wasRefreshed(feature), currentIsMissing, previousWasPresent {
                retained.insert(feature)
            }
        }
        markRetained(.exteriorStatus, currentIsMissing: exteriorStatus == nil, previousWasPresent: previous.exteriorStatus != nil)
        markRetained(.tyreAndWarnings, currentIsMissing: healthDetails == nil, previousWasPresent: previous.healthDetails != nil)
        markRetained(.softwareUpdates, currentIsMissing: softwareInfo == nil, previousWasPresent: previous.softwareInfo != nil)
        markRetained(.climateStatus, currentIsMissing: climateStatus == nil, previousWasPresent: previous.climateStatus != nil)
        markRetained(.tripMeters, currentIsMissing: tripMeterManualKm == nil && tripMeterAutomaticKm == nil,
                     previousWasPresent: previous.tripMeterManualKm != nil || previous.tripMeterAutomaticKm != nil)
        if !connectivityIsUnsupported {
            markRetained(.connectivityDiagnostics, currentIsMissing: connectivity == nil,
                         previousWasPresent: previous.connectivity != nil)
        }
        markRetained(.airQuality, currentIsMissing: airQuality == nil, previousWasPresent: previous.airQuality != nil)
        markRetained(.batteryDiagnostics, currentIsMissing: batteryDiagnostics == nil, previousWasPresent: previous.batteryDiagnostics != nil)
        markRetained(.vehicleWeather, currentIsMissing: weather == nil, previousWasPresent: previous.weather != nil)
        markRetained(.vehicleLocation, currentIsMissing: location == nil, previousWasPresent: previous.location != nil)
        // Only a feature this snapshot can actually show as last-known earns a retained mark.
        // A provider that never serves a domain reports it unavailable on every refresh, and
        // unioning those unconditionally pinned the "Showing last-known values" banner on data
        // from hours earlier: it could never clear, because the feature could never be refreshed.
        retained.formUnion(policy.failedFeatures.filter {
            features.contains($0) && previous.hasRetainedValue(for: $0)
        })
        merged.freshness.retainedDataCategories = retained.sorted { $0.title < $1.title }
        merged.freshness.retainedDataAt = retained.isEmpty ? nil : (previous.retainedDataAt ?? previous.vehicleReportedAt ?? previous.fetchedAt)
        merged.retainReadingsNewerThanIncoming(incoming: self, previous: previous)
        merged.freshness.serviceLog = ServiceRefreshLog.merging(incoming: self, previous: previous, policy: policy)
        merged.setOptimisticLock(isCommandLocked ? previous.optimisticCommandLockUntil : nil)
        return merged
    }

    /// A poll that started before a live frame can finish after it. Merging "incoming over
    /// previous" then rolls the display back to what the vehicle reported *before* the frame: a
    /// lock that just engaged reads unlocked, and nothing corrects it until the next change.
    /// Where both sides carry a report date and the held reading is strictly newer, the held
    /// reading stays. A missing date on either side leaves the incoming value in place, as
    /// before; the live path applies the same rule per reading in `shouldApplyLiveReading`.
    fileprivate mutating func retainReadingsNewerThanIncoming(incoming: VehicleState, previous: VehicleState) {
        func heldIsNewer(_ reading: VehicleReading) -> Bool {
            guard let held = previous.reportedDate(for: reading),
                  let arriving = incoming.reportedDate(for: reading) else { return false }
            return held > arriving
        }
        func keepHeldDate(of reading: VehicleReading) {
            if let held = previous.reportedDate(for: reading) {
                freshness.readingDates[reading] = held
            }
            if let observation = previous.freshness.readingObservations?[reading] {
                var observations = freshness.readingObservations ?? [:]
                observations[reading] = observation
                freshness.readingObservations = observations
            }
        }

        var retainedAny = false
        if heldIsNewer(.battery), incoming.energy.batteryPercentage != nil,
           let held = previous.energy.batteryPercentage {
            energy.batteryPercentage = held
            keepHeldDate(of: .battery)
            retainedAny = true
        }
        if heldIsNewer(.range), incoming.energy.rangeKm != nil, let held = previous.energy.rangeKm {
            energy.rangeKm = held
            keepHeldDate(of: .range)
            retainedAny = true
        }
        if heldIsNewer(.charging) {
            energy.chargingState = previous.energy.chargingState
            energy.estimatedTimeToFullMinutes = previous.energy.estimatedTimeToFullMinutes
            energy.connection = previous.energy.connection
            energy.type = previous.energy.type
            energy.powerWatts = previous.energy.powerWatts
            energy.currentAmps = previous.energy.currentAmps
            energy.voltageVolts = previous.energy.voltageVolts
            keepHeldDate(of: .charging)
            retainedAny = true
        }
        if var exterior = exteriorStatus, let heldExterior = previous.exteriorStatus {
            var retainedExterior = false
            if heldIsNewer(.locks) {
                exterior.isLocked = heldExterior.isLocked
                exterior.alarmTriggered = heldExterior.alarmTriggered
                keepHeldDate(of: .locks)
                retainedExterior = true
            }
            if heldIsNewer(.openings) {
                exterior.openings = heldExterior.openings
                exterior.isTailgateLocked = heldExterior.isTailgateLocked
                keepHeldDate(of: .openings)
                retainedExterior = true
            }
            if retainedExterior {
                exterior.reportedAt = [exterior.reportedAt, heldExterior.reportedAt].compactMap { $0 }.max()
                exteriorStatus = exterior
                retainedAny = true
            }
        }
        if retainedAny, let held = previous.freshness.vehicleReportedAt {
            freshness.vehicleReportedAt = max(freshness.vehicleReportedAt ?? .distantPast, held)
        }
    }

    /// Publishes the ledger's overlay. The receipts always come from that one producer, and the
    /// lock is replaced only when the overlay names one, so publishing receipts cannot silently
    /// drop a lock a command has just claimed.
    mutating func publish(_ overlay: CommandPresentationState) {
        commandState.receipts = overlay.receipts
        if let lock = overlay.optimisticLockUntil { commandState.optimisticLockUntil = lock }
    }

    /// Takes the display for a command that was just accepted: the lock starts here and the
    /// ledger's receipts arrive when the confirmation loop can show them.
    mutating func claimOptimisticLock(until lock: Date) {
        commandState = CommandPresentationState(optimisticLockUntil: lock)
    }

    /// Replaces the lock alone — `nil` ends the lock a superseded command claimed while the
    /// receipts stay on screen. The merge policy carries it forward while a command is unconfirmed.
    mutating func setOptimisticLock(_ lock: Date?) {
        commandState.optimisticLockUntil = lock
    }

    /// Drops the display-only command state a fresh provider read must never carry.
    ///
    /// Receipts and optimistic locks are Hisingen's presentation of a command, not telemetry:
    /// persisting them would put them in durable history and in the next snapshot. One call
    /// instead of two assignments at every point a read arrives, so adding a presentation field
    /// cannot leave a stale copy behind at whichever site was missed.
    mutating func stripPresentationState() {
        commandState = .empty
    }
}
