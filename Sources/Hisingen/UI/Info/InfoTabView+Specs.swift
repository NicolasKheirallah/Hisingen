import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension InfoTabView {
    // MARK: - Exterior & styling

    var exteriorStylingCard: some View {
        var rows: [KVRow] = []

        if let color = state.identity.externalColour, !color.isEmpty {
            rows.append(KVRow(L10n.text("Exterior Paint"), color, symbol: "paintpalette"))
        }
        if let doors = state.identity.numberOfDoors, doors > 0 {
            rows.append(KVRow(L10n.text("Doors"), "\(doors)", symbol: "car.side"))
        } else if let doorCount = state.exteriorStatus?.physicalDoorCount, doorCount > 0 {
            rows.append(KVRow(L10n.text("Door Sensors Reported"), L10n.format("%d Doors", doorCount), symbol: "car.side", info: L10n.text("Count of physical door records returned by the vehicle API; this is not a decoded body-style specification.")))
        }

        guard !rows.isEmpty else { return AnyView(EmptyView()) }

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "car", title: L10n.text("Exterior & Styling"), color: HisingenTheme.semanticActive)

                VStack(spacing: 6) {
                    ForEach(rows.indices, id: \.self) { rows[$0] }

                }
            }
        })
    }

    // MARK: - Interior & cabin

    var interiorCabinCard: some View {
        var rows: [KVRow] = []

        if let upholstery = state.identity.upholstery, !upholstery.isEmpty {
            rows.append(KVRow(L10n.text("Interior Trim"), upholstery, symbol: "carseat.left"))
        }
        if let seats = state.identity.numberOfSeats, seats > 0 {
            rows.append(KVRow(L10n.text("Seats"), "\(seats)", symbol: "person.2"))
        }
        if let steering = state.formattedSteeringOrientation, !steering.isEmpty {
            rows.append(KVRow(L10n.text("Steering Orientation"), steering, symbol: "steeringwheel"))
        }
        if let climate = state.climateStatus {
            if climate.activity != .unknown {
                var status = climate.activity.displayName
                if let minutes = state.climateMinutesRemaining(), minutes > 0 {
                    status += " · \(Format.shortDuration(minutes: minutes))"
                }
                rows.append(KVRow(L10n.text("Cabin Climate"), status,
                                  symbol: climate.activity.isActiveSession ? "fan" : "fan"))
            }
            if let ventilation = climate.ventilationName, climate.activity.isActiveSession {
                rows.append(KVRow(L10n.text("Ventilation"), ventilation, symbol: "wind"))
            }
            if let main = climate.mainClimateRunningName {
                rows.append(KVRow(L10n.text("Main Climate"), main, symbol: "thermometer.medium"))
            }
            if let interior = climate.interiorTemperatureCelsius {
                rows.append(KVRow(L10n.text("Cabin Temperature"),
                                  Format.temperature(celsius: interior, unit: preferences.temperatureUnit),
                                  symbol: "thermometer.medium"))
            }
            if let requested = climate.requestedTemperatureCelsius {
                rows.append(KVRow(L10n.text("Requested Temperature"),
                                  Format.temperature(celsius: requested, unit: preferences.temperatureUnit),
                                  symbol: "thermometer.and.liquid.waves"))
            }
            if let level = climate.driverSeatHeatingLevel, level > 0 {
                rows.append(KVRow(L10n.text("Driver Seat Heating"), L10n.format("Level %d", level), symbol: "carseat.left.and.heat.waves"))
            }
            if let level = climate.passengerSeatHeatingLevel, level > 0 {
                rows.append(KVRow(L10n.text("Passenger Seat Heating"), L10n.format("Level %d", level), symbol: "carseat.right.and.heat.waves"))
            }
            if let level = climate.steeringWheelHeatingLevel, level > 0 {
                rows.append(KVRow(L10n.text("Steering Wheel Heating"), L10n.format("Level %d", level), symbol: "steeringwheel.and.heat.waves"))
            }
            if let level = climate.rearLeftSeatHeatingLevel, level > 0 {
                rows.append(KVRow(L10n.text("Rear Left Seat Heating"), L10n.format("Level %d", level), symbol: "carseat.left.and.heat.waves"))
            }
            if let level = climate.rearRightSeatHeatingLevel, level > 0 {
                rows.append(KVRow(L10n.text("Rear Right Seat Heating"), L10n.format("Level %d", level), symbol: "carseat.right.and.heat.waves"))
            }
            if let reason = climate.startReason,
               climate.activity != .idle && climate.activity != .unknown {
                rows.append(KVRow(L10n.text("Started By"), reason.displayName, symbol: "play.circle"))
            } else if climate.timerTriggered,
               climate.activity != .idle && climate.activity != .unknown {
                // The gRPC surface keeps reporting the timer origin through
                // `timerTriggered` when no named start reason is available.
                rows.append(KVRow(L10n.text("Started By"), VehicleStartReason.timer.displayName, symbol: "play.circle"))
            }
            if let startedAt = climate.sessionStartedAt,
               climate.activity != .idle && climate.activity != .unknown {
                rows.append(KVRow(L10n.text("Session Started"), Format.timeFormatter.string(from: startedAt),
                                  symbol: "clock"))
            }
            if let endsAt = climate.sessionEndsAt, endsAt.timeIntervalSinceNow > 0 {
                rows.append(KVRow(L10n.text("Cycle Ends"), Format.timeFormatter.string(from: endsAt),
                                  symbol: "clock.badge.checkmark"))
            }
        }
        guard !rows.isEmpty else { return AnyView(EmptyView()) }

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "carseat.left", title: L10n.text("Interior & Cabin"), color: HisingenTheme.chartInfo)
                VStack(spacing: 6) { ForEach(rows.indices, id: \.self) { rows[$0] } }
                if let onNavigateToPlan, preferences.features.contains(.remoteClimate) {
                    NavigationRow(
                        title: L10n.text("Open in Plan"),
                        accessibilityName: "\(L10n.text("Open in Plan")), \(L10n.text("Climate"))"
                    ) { onNavigateToPlan(.controlsClimate) }
                }
                if let rawFields = state.climateStatus?.unknownWireFields, !rawFields.isEmpty {
                    DisclosureGroup(L10n.format("Undecoded Backend Fields (%d)", rawFields.count)) {
                        ForEach(rawFields.indices, id: \.self) { index in
                            rawCapabilityFieldRow(rawFields[index])
                        }
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                    .padding(.top, 4)
                }
                if let climate = state.climateStatus {
                    CabinThermalMatrix(
                        driverSeatLevel: climate.driverSeatHeatingLevel,
                        passengerSeatLevel: climate.passengerSeatHeatingLevel,
                        steeringWheelLevel: climate.steeringWheelHeatingLevel,
                        interiorTemperatureCelsius: climate.interiorTemperatureCelsius,
                        requestedTemperatureCelsius: climate.requestedTemperatureCelsius,
                        activity: climate.activity
                    )
                    .padding(.top, 4)
                }
            }
        })
    }

    // MARK: - Powertrain & specs

    var powertrainSpecsCard: some View {
        var rows: [KVRow] = []

        rows.append(KVRow(L10n.text("Architecture"), state.powertrain.displayName, symbol: "bolt.car"))
        if let driveType = state.identity.driveType, !driveType.isEmpty {
            rows.append(KVRow(L10n.text("Drive Type"), driveType, symbol: "car.2"))
        }
        if let power = state.identity.enginePowerKw, power > 0 {
            rows.append(KVRow(L10n.text("Engine Power"), L10n.format("%d kW", Int(power.rounded())), symbol: "speedometer"))
        }
        let specification = preferences.vehicleSpecificationOverride(for: state.identity.vin)
        let capacityReference = state.powertrain.hasElectricRange
            ? state.measuredCapacityReference(specification: specification)
            : nil
        if let reference = capacityReference, reference.kwh > 0 {
            // The row label comes from the same resolution as the number, so the two can't
            // describe different sources.
            let title: String
            let info: String
            switch reference {
            case .userEntered:
                title = L10n.text("User-Entered Usable Capacity")
                info = L10n.text("VIN-specific reference entered in Settings. Used for calculated energy and SoH estimates; not provider telemetry.")
            case .providerReported:
                title = L10n.text("Reported Battery Capacity")
                info = L10n.text("Vehicle specification returned by the provider. This is not measured battery health or current usable capacity.")
            case .modelReference:
                title = L10n.text("Model-Reference Battery Capacity")
                info = L10n.text("Static model-family reference used because the provider did not report the exact vehicle variant capacity.")
            }
            rows.append(KVRow(
                title,
                String(format: "%.1f kWh", locale: L10n.displayLocale, reference.kwh),
                symbol: "battery.100.bolt",
                info: info
            ))
        }
        let wltp = specification?.wltpRangeKm ?? state.referenceElectricWltpRangeKm ?? 0
        if state.powertrain.hasElectricRange && wltp > 0 {
            rows.append(KVRow(
                specification?.wltpRangeKm != nil ? L10n.text("User-Entered WLTP Range") : L10n.text("Model-Reference WLTP Range"),
                Format.distance(km: wltp, decimals: 0, unit: preferences.distanceUnit), symbol: "road.lanes",
                info: specification?.wltpRangeKm != nil
                    ? L10n.text("VIN-specific reference entered in Settings. It is not a live range value.")
                    : L10n.text("Static model-family benchmark, not a VIN-specific rating or live vehicle estimate. Exact range varies by variant, wheels, market and model year.")
            ))
        }
        if state.powertrain.hasElectricRange, let connector = state.model.connectorSpec {
            rows.append(KVRow(
                L10n.text("Charge Port (reference)"),
                L10n.format("%@ · %d kW AC / %d kW DC", connector.connector, Int(connector.acKw), Int(connector.dcKw)),
                symbol: "powerplug",
                info: L10n.text("Static model-family reference. Connector standard and peak charging rates vary by market and model year; this is not a VIN-specific rating.")
            ))
        }
        if let weight = state.otaCapabilities?.equipment?.grossVehicleWeightRatingKg, weight > 0 {
            rows.append(KVRow(
                L10n.text("Gross Vehicle Weight"),
                String(format: "%.0f kg", locale: L10n.displayLocale, weight),
                symbol: "scalemass",
                info: L10n.text("Maximum permissible weight reported by the vehicle's backend, not the car's current weight.")
            ))
        } else if let weight = state.identity.grossWeightKg, weight > 0 {
            // Same weight as the backend figure above, so one row is enough.
            rows.append(KVRow(L10n.text("Gross Weight"), L10n.format("%d kg", weight), symbol: "scalemass"))
        }
        if let gearbox = state.identity.gearbox, !gearbox.isEmpty {
            rows.append(KVRow(L10n.text("Transmission"), gearbox.capitalized, symbol: "gearshape.2"))
        }
        if let fuel = state.fuelSystem.type, !fuel.isEmpty {
            rows.append(KVRow(L10n.text("Fuel Type"), fuel, symbol: "fuelpump"))
        }
        if let liters = state.fuelSystem.amountLiters, liters > 0 {
            rows.append(KVRow(L10n.text("Fuel Level"), Format.fuelVolume(liters: liters, unit: preferences.fuelVolumeUnit), symbol: "drop", info: L10n.text("Vehicle Sensor. Liquid fuel volume remaining in the tank.")))
        }
        if let avgFuel = state.fuelSystem.averageConsumptionLPer100Km, avgFuel > 0 {
            rows.append(KVRow(L10n.text("Avg Consumption"), Format.fuelEconomy(lPer100Km: avgFuel, unit: preferences.fuelEconomyUnit), symbol: "chart.line.uptrend.xyaxis", info: L10n.text("Vehicle Calculation. Average fuel consumption recorded by the vehicle trip computer.")))
        }

        return Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "bolt", title: L10n.text("Powertrain & Specs"), color: HisingenTheme.semanticGood)
                VStack(spacing: 6) { ForEach(rows.indices, id: \.self) { rows[$0] } }
                factoryContentCodes
            }
        }
    }

    /// The visual-identity groups behind the "Factory Content Codes" row. Named where the code
    /// meaning is verified; everything else keeps its position so a new code stays visible without
    /// a guess. Same disclosure idea as the raw backend lists, but readable.
    @ViewBuilder
    private var factoryContentCodes: some View {
        if let entries = state.otaCapabilities?.equipment?.contentCodeEntries, !entries.isEmpty {
            DisclosureGroup(L10n.text("Factory Content Codes")) {
                VStack(spacing: 6) {
                    ForEach(entries) { entry in
                        KVRow(entry.label ?? L10n.format("Group %d", entry.index),
                              entry.code,
                              symbol: "barcode",
                              info: entry.index == 12 && entry.label != nil
                                  ? L10n.text("Body-coloured trim; this group selects the front grille variant.")
                                  : nil)
                    }
                    Text(L10n.text("Only groups with a verified meaning are named; the rest keep their position."))
                        .hisType(.micro)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .padding(.top, 6)
            }
            .disclosureGroupStyle(WholeRowDisclosureStyle())
            .padding(.top, 4)
        }
    }

    // MARK: - Service schedule

    var serviceAndHealthCard: some View {
        var rows: [KVRow] = []

        if let days = state.maintenance.service.daysToService {
            var val = L10n.format("in %d days", days)
            if let km = state.maintenance.service.distanceToServiceKm { val += " / \(Format.distance(km: km, unit: preferences.distanceUnit))" }
            if let trigger = state.formattedServiceTrigger { val += " (\(trigger))" }
            rows.append(KVRow(L10n.text("Service Due"), val, symbol: "wrench.and.screwdriver", valueWarning: days < 30))
        }
        if let forecast = serviceForecast {
            rows.append(KVRow(L10n.text("Estimated Service Date"),
                              L10n.format("Due around %@ at your current driving rate", serviceForecastDayText(forecast.dueDate)),
                              symbol: "chart.line.uptrend.xyaxis"))
        }
        if let hours = state.maintenance.service.engineHoursToService, hours > 0 {
            rows.append(KVRow(L10n.text("Engine Hours to Service"), L10n.format("%d hrs", hours), symbol: "timer"))
        }
        if let workshopName = state.maintenance.service.preferredWorkshopName, !workshopName.isEmpty {
            var val = workshopName
            if let id = state.maintenance.service.preferredWorkshopID, !id.isEmpty { val += " (\(id))" }
            rows.append(KVRow(L10n.text("Service Center"), val, symbol: "building.2"))
        } else if let id = state.maintenance.service.preferredWorkshopID, !id.isEmpty {
            rows.append(KVRow(L10n.text("Service Center ID"), id, symbol: "building.2"))
        }

        guard !rows.isEmpty else { return AnyView(EmptyView()) }

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "heart.text.square", title: L10n.text("Service Schedule"), color: HisingenTheme.semanticWarning)
                VStack(spacing: 6) { ForEach(rows.indices, id: \.self) { rows[$0] } }
            }
        })
    }

    // MARK: - Factory build & identity

    var factoryBuildCard: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "slider.horizontal.2.square.on.square", title: L10n.text("Factory Build & Identity"), color: HisingenTheme.accent)

                VStack(spacing: 6) {
                    HStack {
                        HStack(spacing: 6) {
                            Image(systemName: "number.square")
                                .hisType(.label)
                                .foregroundStyle(HisingenTheme.accent)
                                .frame(width: 14)
                            Text(L10n.text("VIN"))
                                .hisType(.label, weight: .medium)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button {
                            NSPasteboard.general.clearContents()
                            NSPasteboard.general.setString(state.identity.vin, forType: .string)
                            withAnimation(Motion.resolve(Motion.selection)) {
                                vinCopied = true
                            }
                            Task {
                                try? await Task.sleep(nanoseconds: 1_500_000_000)
                                withAnimation(Motion.resolve(Motion.interaction)) { vinCopied = false }
                            }
                        } label: {
                            HStack(spacing: 4) {
                                Text(state.identity.vin)
                                    .hisType(.caption, design: .monospaced)
                                    .foregroundStyle(.primary)
                                    .privacySensitive()
                                Image(systemName: vinCopied ? "checkmark" : "doc.on.doc")
                                    .hisType(.micro)
                                    .foregroundStyle(vinCopied ? HisingenTheme.semanticGood : Color.secondary)
                                    .contentTransition(.symbolEffect(.replace))
                            }
                            .padding(.horizontal, 4)
                            .padding(.vertical, 1)
                            .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 0))
                        }
                        .buttonStyle(.pressable)
                        .accessibilityLabel(L10n.text("Copy VIN"))
                    }
                    .padding(.vertical, 2)

                    if let internalID = state.identity.internalVehicleIdentifier, !internalID.isEmpty {
                        KVRow(L10n.text("Vehicle ID"), internalID, symbol: "barcode")
                            .privacySensitive()
                    }
                    if let week = state.formattedBuildWeek ?? state.identity.structureWeek, !week.isEmpty {
                        KVRow(L10n.text("Factory Build Week"), week, symbol: "calendar")
                    }
                    if let pno = state.identity.pno34, !pno.isEmpty {
                        KVRow(L10n.text("Factory Spec (PNO34)"), pno, symbol: "tag")
                    }
                    if let market = state.otaCapabilities?.identity?.market ?? state.identity.accountMarket, !market.isEmpty {
                        KVRow(L10n.text("Market Delivery"), market, symbol: "globe")
                    }
                    if state.identity.availability == .available {
                        KVRow(L10n.text("Cloud Connectivity"), state.identity.availability.displayName, symbol: "antenna.radiowaves.left.and.right")
                    }
                    if let sw = state.softwareInfo?.installedVersion ?? state.softwareInfo?.version, !sw.isEmpty {
                        KVRow(L10n.text("Backend-Reported Software"), sw, symbol: "arrow.triangle.2.circlepath.doc.on.clipboard", info: L10n.text("Unverified value from an undocumented Polestar backend field; compare it with the version shown in the vehicle."))
                    }
                }

                HStack {
                    Spacer()
                    Button {
                        FileExport.save(Self.factoryPassportCSV(state: state, preferences: preferences),
                                        type: .commaSeparatedText,
                                        filename: "Hisingen-Factory-Passport-\(preferences.exportVINComponent(state.identity.vin)).csv",
                                        modal: true) { url, error in
                            if let error {
                                reportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
                            }
                        }
                    } label: {
                        Label(L10n.text("Export Factory Passport (CSV)"), systemImage: "square.and.arrow.down")
                            .hisType(.caption, weight: .medium)
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .help(L10n.text("Exports the factory identity and specification as a CSV file."))
                }
                .padding(.top, 4)
            }
        }
    }

    /// Machine-readable factory identity ("window sticker"). Values come exclusively from
    /// what the providers reported for this VIN – an absent field exports as an empty cell,
    /// never a placeholder – so the file is honest about what is and is not known.
    static func factoryPassportCSV(state: VehicleState, preferences: PreferencesStore) -> String {
        let model = [state.identity.modelName, state.identity.modelYear].compactMap { $0 }.joined(separator: " ")
        let paint = state.identity.externalColour
        let interior = state.identity.upholstery
        let nickname = preferences.vehicleNickname(for: state.identity.vin)
        let market = state.otaCapabilities?.identity?.market ?? state.identity.accountMarket
        // Screenshot-privacy mode redacts identity cells here too, as the handover export
        // already does: a CSV carries the same identifiers a screenshot would.
        let redacted = preferences.privacyRedactionEnabled
        let vinCell = redacted ? "VIN •••·\(state.identity.vin.suffix(4))" : state.identity.vin
        let registrationCell = redacted ? "<redacted>" : (state.identity.registrationNo ?? "")
        let internalIDCell = redacted ? "<redacted>" : (state.identity.internalVehicleIdentifier ?? "")
        var rows: [[String]] = [
            ["Field", "Value"],
            ["VIN", vinCell],
            ["Nickname", nickname],
            ["Model", model],
            ["Registration No", registrationCell],
            ["Internal Vehicle ID", internalIDCell],
            ["Factory Spec (PNO34)", state.identity.pno34 ?? ""],
            ["Factory Build Week", state.formattedBuildWeek ?? state.identity.structureWeek ?? ""],
            ["Market", market ?? ""],
            ["Exterior Paint", paint ?? ""],
            ["Upholstery", interior ?? ""],
        ]
        if let equipment = state.otaCapabilities?.equipment {
            rows.append(contentsOf: equipment.details.map { [$0.title, $0.value] })
            rows.append(["Equipment Source", "Polestar MyCars"])
        }
        rows.append(["Exported", Format.dateTimeFormatter.string(from: Date())])
        return rows
            .map { $0.map(CSV.field).joined(separator: ",") }
            .joined(separator: "\n") + "\n"
    }

    // MARK: - Warranty & protection

    var warrantyAndProtectionCard: AnyView {
        let warranty = state.maintenance.warranty
        let userInServiceDate = preferences.warrantyInServiceDate(for: state.identity.vin)
        let isVolvo = (state.identity.modelName?.lowercased().contains("volvo") == true) || state.isVolvo
        let planTitle = warranty?.planName
        let brandColor = isVolvo ? HisingenTheme.volvoBlue : HisingenTheme.polestarAmber
        let brandIcon = "checkmark.shield"

        return AnyView(Card {
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    CardHeader(
                        symbol: "shield.lefthalf.filled.badge.checkmark",
                        title: L10n.text("Warranty & Protection"),
                        color: brandColor
                    )
                    Spacer()
                    if let planTitle {
                        Pill(text: planTitle, color: brandColor, symbol: brandIcon)
                    }
                }

                VStack(spacing: 6) {
                    if warranty == nil, userInServiceDate == nil {
                        HStack(alignment: .top, spacing: 7) {
                            Image(systemName: "calendar.badge.exclamationmark")
                                .foregroundStyle(.secondary)
                            Text(L10n.text("Add the in-service date from your warranty documents."))
                                .hisType(.caption)
                                .foregroundStyle(.secondary)
                                .hisCaptionLeading()
                                .fixedSize(horizontal: false, vertical: true)
                            Spacer(minLength: 0)
                        }
                        .padding(8)
                        .background(Color.primary.opacity(0.035), in: RoundedRectangle(cornerRadius: 0, style: .continuous))
                    }

                    if let onNavigateToSettings {
                        NavigationRow(title: L10n.text("Edit In-Service Date")) { onNavigateToSettings(.vehicleReferences) }
                    }

                    if let userInServiceDate {
                        KVRow(
                            L10n.text("In-Service Date"),
                            Format.dateFormatter.string(from: userInServiceDate),
                            symbol: "calendar.badge.checkmark",
                            info: L10n.text("User-entered from warranty or delivery documents. The vehicle API does not provide this date.")
                        )
                    }

                    if let status = warranty?.status, !status.isEmpty {
                        KVRow(
                            L10n.text("Warranty Status"),
                            status,
                            symbol: "checkmark.shield",
                            info: L10n.text("The provider's own word for the warranty state, shown exactly as reported. No connected provider returns one today, so the row stays hidden until one does.")
                        )
                    }

                    if let factoryDate = warranty?.factoryWarrantyValidUntil {
                        let isExpired = factoryDate < Date()
                        KVRow(
                            L10n.text("Manufacturer Warranty"),
                            Format.dateFormatter.string(from: factoryDate),
                            symbol: "checkmark.shield.fill",
                            warning: isExpired
                        )
                    }

                    if let batteryDate = warranty?.batteryWarrantyValidUntil, state.powertrain.hasElectricRange {
                        let isExpired = batteryDate < Date()
                        let termDistance = Format.distance(
                            km: warranty?.batteryWarrantyKm ?? 160_000,
                            grouped: true,
                            unit: preferences.distanceUnit
                        )
                        KVRow(
                            L10n.format("EV Battery (8 yr / %@)", termDistance),
                            Format.dateFormatter.string(from: batteryDate),
                            symbol: "bolt.shield",
                            warning: isExpired
                        )
                    }

                    if state.powertrain.hasElectricRange,
                       let maxKm = warranty?.batteryWarrantyKm,
                       let odo = state.maintenance.odometerKm {
                        let remainingKm = max(0, maxKm - odo)
                        let isMileageExpired = odo >= maxKm
                        KVRow(
                            L10n.text("Battery Warranty Remaining"),
                            Format.distance(km: remainingKm, grouped: true, unit: preferences.distanceUnit),
                            symbol: "gauge.with.needle",
                            warning: isMileageExpired
                        )
                    }

                    if let roadsideDate = warranty?.roadsideAssistanceValidUntil {
                        let isExpired = roadsideDate < Date()
                        let label = warranty?.assistanceContact ?? L10n.text("Roadside Assistance")
                        KVRow(
                            label,
                            Format.dateFormatter.string(from: roadsideDate),
                            symbol: "phone.badge.checkmark",
                            warning: isExpired
                        )
                    }

                    if warranty?.includedMaintenance == true {
                        KVRow(
                            L10n.text("Scheduled Maintenance"),
                            L10n.text("Included (3 Years / 50,000 km)"),
                            symbol: "wrench.and.screwdriver"
                        )
                    }

                    if let digitalDate = warranty?.digitalServicesValidUntil {
                        let isExpired = digitalDate < Date()
                        KVRow(
                            L10n.text("Digital Services & Data"),
                            Format.dateFormatter.string(from: digitalDate),
                            symbol: "antenna.radiowaves.left.and.right",
                            warning: isExpired
                        )
                    }

                    if let corrosionDate = warranty?.corrosionWarrantyValidUntil {
                        let isExpired = corrosionDate < Date()
                        KVRow(
                            L10n.text("Corrosion Protection (12 yr)"),
                            Format.dateFormatter.string(from: corrosionDate),
                            symbol: "shield",
                            warning: isExpired
                        )
                    }
                }
            }
        })
    }
}
