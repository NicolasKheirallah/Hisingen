import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension InfoTabView {
    // MARK: - Capability inspector (Polestar GetMyCars flags)

    /// Capability flags observed in the undocumented GetMyCars response. A true flag is a
    /// positive observation; false can also mean the field was absent, so it is not proof that
    /// the vehicle lacks the capability.
    var capabilityInspectorCard: some View {
        guard let caps = state.otaCapabilities, state.isVolvo == false else { return AnyView(EmptyView()) }

        struct Flag { let title: String; let reported: Bool; let symbol: String }
        let flags: [Flag] = [
            Flag(title: L10n.text("Full OTA Updates"), reported: caps.supportsFullOtaUpdates, symbol: "arrow.down.circle"),
            Flag(title: L10n.text("Remote Install Scheduling"), reported: caps.supportsRemoteOtaInstallSchedule, symbol: "calendar.badge.clock"),
            Flag(title: L10n.text("Cloud Download Consent"), reported: caps.supportsCloudBasedOtaDownloadConsent, symbol: "icloud.and.arrow.down"),
            Flag(title: L10n.text("Tailgate Open/Close"), reported: caps.supportsTrunkControl, symbol: "car.side.rear.open"),
            Flag(title: L10n.text("Trunk Unlock"), reported: caps.supportsTrunkUnlock, symbol: "lock.open"),
            Flag(title: L10n.text("Honk & Flash"), reported: caps.supportsHonkAndFlash, symbol: "light.beacon"),
            Flag(title: L10n.text("Windows Control"), reported: caps.supportsWindowsControl, symbol: "rectangle.arrowtriangle.2.outward"),
            Flag(title: L10n.text("Charging Functions"), reported: caps.supportsChargingFunctions, symbol: "bolt")
        ]
        let positive = flags.filter(\.reported)
        let negative = flags.filter { !$0.reported }

        func row(_ flag: Flag) -> KVRow {
            KVRow(flag.title,
                  flag.reported ? L10n.text("Reported supported") : L10n.text("Not reported"),
                  symbol: flag.symbol)
        }

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "checklist", title: L10n.text("Vehicle Capabilities"), color: HisingenTheme.chartPositive)
                Text(L10n.text("Positive flags were reported by the backend. “Not reported” does not prove that the vehicle lacks a capability."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)

                VStack(spacing: 6) {
                    ForEach(positive.indices, id: \.self) { row(positive[$0]) }
                    if caps.supportsPlugAndCharge {
                        // The flag and the certificate are two separate reports, and neither says
                        // that a charging contract is active. The ID is never shown.
                        KVRow(L10n.text("Plug & Charge"), L10n.text("Reported supported"), symbol: "plug")
                        KVRow(L10n.text("Contract certificate"),
                              caps.hasPlugAndChargeCertificate ? L10n.text("Present") : L10n.text("Not reported"),
                              symbol: "checkmark.seal",
                              info: L10n.text("The vehicle service does not report whether Plug & Charge is activated."))
                    }
                    // Polestar fits a fixed panoramic glass roof and this app has no sunroof
                    // command, so the label deliberately omits "Remote Control": the row reports
                    // the roof the car describes, never a control the app cannot offer. Volvo
                    // models with an operable sunroof belong to the Volvo command-list path.
                    if let sunroof = caps.supportsSunroofControl {
                        KVRow(L10n.text("Sunroof"),
                              sunroof ? L10n.text("Reported supported") : L10n.text("Not reported"),
                              symbol: "sun.max")
                    }
                    if let plate = caps.registrationPlate?.trimmingCharacters(in: .whitespacesAndNewlines), !plate.isEmpty {
                        KVRow(L10n.text("Backend Registration Plate"), plate, symbol: "rectangle.inset.filled.badge.record")
                    }
                    if let linked = caps.userIsLinked {
                        KVRow(L10n.text("Account Linked To Vehicle"),
                              linked ? L10n.text("Yes") : L10n.text("No"), symbol: "person.2")
                    }
                    if let owner = caps.userIsOwner {
                        KVRow(L10n.text("Account Owns Vehicle"),
                              owner ? L10n.text("Yes") : L10n.text("No"), symbol: "person.crop.square.badge.checkmark")
                    }
                    if caps.hasPerformanceSoftwareUpgrade {
                        KVRow(L10n.text("Performance Software Upgrade"), L10n.text("Available"), symbol: "gauge.with.needle.100percent.high")
                    }
                    if let installed = caps.installedSoftwareVersion {
                        KVRow(L10n.text("Backend-Reported Software"), installed, symbol: "checkmark.seal",
                              info: L10n.text("Installed software version reported by MyCars."))
                    }
                    if let equipment = caps.equipment {
                        ForEach(equipment.details) { detail in
                            KVRow(L10n.text(detail.title), detail.value, symbol: "info.circle")
                        }
                        if equipment.softwareVersionDisagrees(with: caps.installedSoftwareVersion) {
                            KVRow(L10n.text("Software Version Disagreement"),
                                  equipment.restrictedSoftwareVersion ?? "", symbol: "exclamationmark.triangle")
                        }
                        if let lights = equipment.supportedLightWarnings, !lights.isEmpty {
                            DisclosureGroup(L10n.text("Monitored Lights")) {
                                Text(lights.joined(separator: ", "))
                                    .hisType(.caption)
                                    .foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .disclosureGroupStyle(WholeRowDisclosureStyle())
                        }
                    }
                }

                if !negative.isEmpty {
                    DisclosureGroup(isExpanded: $showAllCapabilities) {
                        VStack(spacing: 6) {
                            ForEach(negative.indices, id: \.self) { row(negative[$0]) }
                        }
                        .padding(.top, 6)
                    } label: {
                        Text(L10n.format("%d not reported by the backend", negative.count))
                            .hisType(.label, weight: .medium)
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                }

                DisclosureGroup(L10n.text("Effective Control Capabilities")) {
                    ForEach(VehicleCapability.displayed, id: \.self) { capability in
                        KVRow(capability.title, state.capabilityProfile.support(for: capability).displayName,
                              symbol: state.capabilityProfile.support(for: capability).symbolName,
                              info: state.capabilityProfile.supportSource(for: capability))
                    }
                }
                .disclosureGroupStyle(WholeRowDisclosureStyle())

                if let settings = caps.controlSettings {
                    let limits: [(title: String, value: Int?, symbol: String)] = [
                        (L10n.text("Charging Locations"), settings.chargeLocationMaximum, "mappin.and.ellipse"),
                        (L10n.text("Timers per Location"), settings.timersPerLocationMaximum, "timer"),
                        (L10n.text("Departure Times per Location"),
                         settings.departureTimesPerLocationMaximum, "calendar.badge.clock"),
                        (L10n.text("Climate timers"), settings.climateTimerMaximum, "clock")
                    ]
                    let reportedLimits = limits.compactMap { item in
                        item.value.map { (item.title, String($0), item.symbol) }
                    }
                    let locationFlags: [(title: String, value: Bool?, symbol: String)] = [
                        (L10n.text("Location Departure Times"), settings.locationDepartureTimes, "calendar.badge.clock"),
                        (L10n.text("Location Current Limits"), settings.locationAmperage, "gauge.with.dots.needle.bottom.50percent"),
                        (L10n.text("Location Optimised Charging"), settings.locationOptimization, "leaf")
                    ]
                    let reportedFlags = locationFlags.compactMap { item -> (String, String, String)? in
                        guard let value = item.value else { return nil }
                        return (item.title, value ? L10n.text("Supported") : L10n.text("Not reported"), item.symbol)
                    }
                    let reported = reportedLimits + reportedFlags
                    if !reported.isEmpty {
                        DisclosureGroup(L10n.text("Backend Control Settings")) {
                            VStack(spacing: 6) {
                                ForEach(reported.indices, id: \.self) { index in
                                    KVRow(reported[index].0, reported[index].1,
                                          symbol: reported[index].2)
                                }
                            }
                            .padding(.top, 6)
                        }
                        .disclosureGroupStyle(WholeRowDisclosureStyle())
                    }
                }

                if let equipment = caps.equipment, !equipment.reportingDetails.isEmpty {
                    DisclosureGroup(L10n.text("Backend Reporting")) {
                        VStack(spacing: 6) {
                            ForEach(equipment.reportingDetails.indices, id: \.self) { index in
                                KVRow(L10n.text(equipment.reportingDetails[index].title),
                                      equipment.reportingDetails[index].value,
                                      symbol: "doc.text")
                            }
                            Text(L10n.text("Rows appear only when the backend sent the field. They are backend statements, not controls."))
                                .hisType(.micro)
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        }
                        .padding(.top, 6)
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                }

                if let rawFields = caps.unknownWireFields, !rawFields.isEmpty {
                    DisclosureGroup(L10n.format("Unwired Backend Fields (%d)", rawFields.count)) {
                        ForEach(rawFields.indices, id: \.self) { index in
                            rawCapabilityFieldRow(rawFields[index], info: L10n.text("The backend sends this and Hisingen decodes it, but no control uses it yet. Shown raw so new data stays visible; support exports report it unchanged."))
                        }
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                }

                Text(L10n.text("Controls also depend on account permissions, enabled features and available command implementations."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
            }
        })
    }

    /// One raw `GetMyCars` wire field. The label carries the parent message number when the
    /// field lives inside a known sub-message, e.g. "Field 35.5".
    /// `info` defaults to the climate parser's wording because that list still holds a truly
    /// undecoded tag; the `GetMyCars` list passes its own, since those tags are decoded.
    func rawCapabilityFieldRow(_ field: VehicleRawWireField,
                               info: String = L10n.text("Wire field the backend sent but Hisingen has not yet decoded. Shown raw so new backend data is visible; reported unchanged in support exports.")) -> KVRow {
        let path = field.subfield.map { "\($0).\(field.field)" } ?? String(field.field)
        let label = field.isBinary ? L10n.format("Field %@ (raw)", path) : L10n.format("Field %@", path)
        return KVRow(label, field.value, symbol: "curlybraces", info: info)
    }

    // MARK: - Capability profile (brand-agnostic, from VehicleCapabilityProfile)

    var capabilityProfileEntries: (positive: [(VehicleCapability, VehicleCapabilitySupport)],
                                   negative: [(VehicleCapability, VehicleCapabilitySupport)]) {
        // Only shown when the Polestar GetMyCars flag list isn't (Volvo, or a Polestar without
        // that payload) – otherwise the two capability cards would say much the same thing.
        guard state.otaCapabilities == nil || state.isVolvo else { return ([], []) }
        let profile = state.capabilityProfile
        var positive: [(VehicleCapability, VehicleCapabilitySupport)] = []
        var negative: [(VehicleCapability, VehicleCapabilitySupport)] = []
        for capability in VehicleCapability.allCases {
            let support = profile.support(for: capability)
            if support == .unavailable {
                negative.append((capability, support))
            } else {
                positive.append((capability, support))
            }
        }
        return (positive, negative)
    }

    var vehicleCapabilityCard: some View {
        let entries = capabilityProfileEntries
        guard !entries.positive.isEmpty || !entries.negative.isEmpty else { return AnyView(EmptyView()) }

        func row(_ pair: (VehicleCapability, VehicleCapabilitySupport)) -> KVRow {
            KVRow(pair.0.title, pair.1.displayName, symbol: pair.1.symbolName,
                  info: state.capabilityProfile.supportSource(for: pair.0))
        }

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "checklist", title: L10n.text("Vehicle Capabilities"), color: HisingenTheme.chartPositive)
                Text(L10n.text("Derived from the model profile and any capabilities probed at runtime. Not a live per-VIN guarantee."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)

                VStack(spacing: 6) {
                    ForEach(entries.positive.indices, id: \.self) { row(entries.positive[$0]) }
                }

                if !entries.negative.isEmpty {
                    DisclosureGroup(isExpanded: $showAllCapabilities) {
                        VStack(spacing: 6) {
                            ForEach(entries.negative.indices, id: \.self) { row(entries.negative[$0]) }
                        }
                        .padding(.top, 6)
                    } label: {
                        Text(L10n.format("%d not available on this model", entries.negative.count))
                            .hisType(.label, weight: .medium)
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                }
            }
        })
    }
}

// MARK: - Provider connection inspector

extension InfoTabView {
    /// What the active connection was granted, and which readings the provider answered with a
    /// status instead of a value. A Volvo token response states the granted scopes; a portal
    /// refresh states which channel served it. Both travel on `state.providerReport`, so the
    /// card explains the same snapshot the rest of the tab is showing.
    var providerConnectionInspectorCard: some View {
        guard let report = state.providerReport else { return AnyView(EmptyView()) }
        let scopeRows = report.grants.filter { $0.state != .notRequested }
        let degraded = report.degradedReadings
        let fallbackNote = report.connectionNote
            ?? (report.servedByFallback
                ? L10n.text("The fallback connection served this refresh.")
                : nil)

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "person.badge.key",
                           title: L10n.text("Provider access"),
                           color: HisingenTheme.chartInfo)
                Text(report.hasScopeEvidence
                     ? L10n.text("Scopes this connection was granted, and readings the provider answered with a status.")
                     : L10n.text("No scope grant has been recorded yet. Sign in again to record what the provider granted."))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)

                VStack(spacing: 6) {
                    KVRow(L10n.text("Connection"),
                          "\(report.channel.displayName) · \(report.providerName)",
                          symbol: "network")
                    if let granted = report.grantedScopes {
                        KVRow(L10n.text("Granted scopes"), granted.joined(separator: " "),
                              symbol: "checkmark.seal")
                    }
                    if !report.requestedScopes.isEmpty {
                        KVRow(L10n.text("Requested scopes"),
                              report.requestedScopes.joined(separator: " "),
                              symbol: "paperplane")
                    }
                    KVRow(L10n.text("Domains this connection can read"),
                          report.supportedDomains.map(\.title).joined(separator: ", "),
                          symbol: "point.3.connected.trianglepath.dotted")
                    if let fallbackNote {
                        KVRow(L10n.text("Fallback"),
                              fallbackNote,
                              symbol: "arrow.triangle.swap")
                    }
                }

                if !scopeRows.isEmpty {
                    DisclosureGroup(L10n.text("Scopes by feature")) {
                        VStack(spacing: 6) {
                            ForEach(scopeRows, id: \.id) { grant in
                                KVRow(grant.domain.title, grant.state.label,
                                      symbol: grant.state.symbolName,
                                      info: grant.scopes.joined(separator: " · "))
                            }
                        }
                        .padding(.top, 6)
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                }

                if let failures = report.serviceFailures, !failures.isEmpty {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    Text(L10n.text("Services without data"))
                        .hisType(.label, weight: .semibold)
                    VStack(spacing: 6) {
                        ForEach(failures) { failure in
                            KVRow(failure.label, failure.cause.title, symbol: "exclamationmark.triangle",
                                  info: failure.cause.explanation)
                        }
                    }
                }

                if !degraded.isEmpty {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    Text(L10n.text("Readings the provider answered with a status"))
                        .hisType(.label, weight: .semibold)
                    Text(L10n.text("These are the provider's own status and reason, not a generic unavailability."))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    VStack(spacing: 6) {
                        ForEach(degraded, id: \.id) { reading in
                            KVRow(reading.label,
                                  reading.providerText ?? L10n.text("Unknown"),
                                  symbol: "exclamationmark.triangle",
                                  info: reading.field)
                        }
                    }
                }
            }
        })
    }
}
