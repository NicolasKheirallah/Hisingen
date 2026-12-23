import AppKit
@testable import HisingenDomain
@testable import HisingenSupport

/// `NSMenuItem.representedObject` crosses into Objective-C, so the exact command a row sends
/// travels in an object rather than a boxed Swift enum with associated values.
private final class QuickControlCommand: NSObject {
    let command: RemoteCommand

    init(_ command: RemoteCommand) {
        self.command = command
    }
}

extension StatusItemController {
    func presentContextMenu(from button: NSStatusBarButton) {
        let menu = NSMenu()

        if let state = latestState {
            let vehicleName = preferences.formattedVehicleTitle(
                vin: state.identity.vin,
                modelName: state.identity.modelName,
                modelYear: state.identity.modelYear,
                registrationNo: state.identity.registrationNo
            )
            let battery = state.energy.batteryPercentage.map { String(format: "%.0f%%", locale: L10n.displayLocale, $0) } ?? "--"
            let range = state.energy.rangeKm.map {
                "\(preferences.distanceUnit.convert(km: $0)) \(preferences.distanceUnit.suffix)"
            } ?? "--"
            let summary = "\(vehicleName) · \(battery) (\(range))"
            let headerItem = NSMenuItem(title: summary, action: nil, keyEquivalent: "")
            headerItem.attributedTitle = NSAttributedString(
                string: summary,
                // Tabular digits: this string carries a live battery percentage and range, and
                // the status-item button a few lines up already uses a monospaced-digit face.
                attributes: [.font: NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .semibold)]
            )
            menu.addItem(headerItem)

            if state.isCharging {
                let power = state.energy.powerWatts.map { Format.kilowatts(watts: $0) } ?? ""
                let title = power.isEmpty
                    ? "⚡ \(L10n.text("Charging Active"))"
                    : "⚡ \(L10n.format("Charging at %@", power))"
                menu.addItem(withTitle: title, action: nil, keyEquivalent: "")
            }

            if let locked = state.exteriorStatus?.isLocked {
                let title = locked ? L10n.text("Vehicle Locked") : L10n.text("Vehicle Unlocked")
                menu.addItem(withTitle: "\(locked ? "🔒" : "🔓") \(title)", action: nil, keyEquivalent: "")
            }
            menu.addItem(.separator())
        }

        menu.addItem(exceptionsMenuItem())
        menu.addItem(.separator())

        let refreshItem = menu.addItem(
            withTitle: L10n.text("Refresh Telemetry"),
            action: #selector(contextRefresh),
            keyEquivalent: "r"
        )
        refreshItem.target = self

        let dashboardWindowItem = menu.addItem(
            withTitle: L10n.text("Open Dashboard Window"),
            action: #selector(contextOpenDashboardWindow),
            keyEquivalent: ""
        )
        dashboardWindowItem.target = self

        let historyWindowItem = menu.addItem(
            withTitle: L10n.text("Open History Window"),
            action: #selector(contextOpenHistoryWindow),
            keyEquivalent: ""
        )
        historyWindowItem.target = self

        if let location = latestState?.location,
           location.latitude != nil, location.longitude != nil {
            let mapsItem = menu.addItem(
                withTitle: L10n.text("Open in Apple Maps"),
                action: #selector(contextOpenMaps),
                keyEquivalent: "l"
            )
            mapsItem.target = self
        }

        if let vin = latestState?.identity.vin, !vin.isEmpty {
            let copyItem = menu.addItem(
                withTitle: L10n.format("Copy VIN (%@)…", String(vin.prefix(8))),
                action: #selector(contextCopyVIN),
                keyEquivalent: ""
            )
            copyItem.target = self
        }

        let otherBrand: VehicleBrand = preferences.activeBrand == .polestar ? .volvo : .polestar
        let otherBrandResumable = preferences.hasResumableSession(for: otherBrand)
        let vins = availableVehicleVINs

        if vins.count > 1 || otherBrandResumable {
            let switchMenu = NSMenu()
            for (index, vin) in vins.enumerated() {
                let snapshot = fleet.snapshot(for: vin)
                let name: String = {
                    if let snapshot {
                        return preferences.formattedVehicleTitle(
                            vin: snapshot.identity.vin, modelName: snapshot.identity.modelName, modelYear: snapshot.identity.modelYear, registrationNo: snapshot.identity.registrationNo, fallbackBrand: snapshot.model.brand
                        )
                    }
                    if let car = cars.first(where: { $0.vin == vin }) {
                        return car.displayTitle(preferences: preferences)
                    }
                    return preferences.privacyRedactionEnabled ? preferences.activeBrand.displayName : vin
                }()
                let battery = snapshot?.energy.batteryPercentage.map { " · \(Int($0))%" } ?? ""
                let shortcut = index < 9 ? "⌃⌥\(index + 1)" : ""
                let identifier = preferences.privacyRedactionEnabled ? "" : " (\(vin.prefix(8))...)"
                let title = "\(name)\(battery)\(identifier)" + (shortcut.isEmpty ? "" : "   [\(shortcut)]")
                let item = NSMenuItem(title: title, action: #selector(contextSwitchCar(_:)), keyEquivalent: "")
                item.representedObject = vin
                item.state = vin == activeVin ? .on : .off
                item.target = self
                switchMenu.addItem(item)
            }
            if otherBrandResumable, !vins.contains(where: { fleet.snapshot(for: $0)?.model.brand == otherBrand }) {
                if !vins.isEmpty { switchMenu.addItem(.separator()) }
                let label = preferences.lastVehicleLabel(for: otherBrand)
                let item = NSMenuItem(
                    title: L10n.format("Switch to %@ (%@)…", otherBrand.displayName, label),
                    action: #selector(contextSwitchBrand(_:)), keyEquivalent: ""
                )
                item.representedObject = otherBrand.rawValue
                item.target = self
                switchMenu.addItem(item)
            }
            let switchItem = menu.addItem(
                withTitle: L10n.text("Switch Vehicle (⌃⌥[ / ⌃⌥])"),
                action: nil,
                keyEquivalent: ""
            )
            switchItem.submenu = switchMenu
        }

        if let state = latestState {
            // Live session brand, not preferences.activeBrand: during a brand-switch
            // rebuild window the two can disagree and the quick-controls layout must
            // match the session that would receive the commands.
            let isVolvo = onCommandBrand() == .volvo
            let controlsMenu = Self.quickControlsMenu(
                for: state, isVolvo: isVolvo, preferences: preferences, target: self)
            let remoteSection = menu.addItem(withTitle: L10n.text("Quick Controls"), action: nil, keyEquivalent: "")
            remoteSection.submenu = controlsMenu

            // Timers, OTA and charge locations sit beside the quick controls but stay their own
            // sections: each row is a complete action, and everything that needs a value from
            // the reader stays in the Controls tab.
            let gate = commandGate(for: state)
            if let timersItem = timersMenuItem(for: state, gate: gate) {
                menu.addItem(timersItem)
            }
            if let softwareItem = softwareMenuItem(for: state, gate: gate) {
                menu.addItem(softwareItem)
            }
            if let locationsItem = chargeLocationsMenuItem(for: state, gate: gate) {
                menu.addItem(locationsItem)
            }
        }

        // Quick panel geometry switching without a trip into Settings → General.
        // Mirrors the Settings writes exactly (preset clears any custom override);
        // applyPopoverRefresh resizes an open dropdown on the next runloop tick.
        let sizeMenu = NSMenu()
        for size in PanelSize.allCases {
            let item = NSMenuItem(
                title: "\(size.title)  (\(size.dimensionsLabel))",
                action: #selector(contextSetPanelSize(_:)),
                keyEquivalent: ""
            )
            item.representedObject = size.rawValue
            item.state = (!preferences.customPanelSizeEnabled && preferences.panelSize == size) ? .on : .off
            item.target = self
            sizeMenu.addItem(item)
        }
        let sizeItem = menu.addItem(withTitle: L10n.text("Panel Size"), action: nil, keyEquivalent: "")
        sizeItem.submenu = sizeMenu

        let densityMenu = NSMenu()
        for density in ContentDensity.allCases {
            let item = NSMenuItem(
                title: density.title,
                action: #selector(contextSetContentDensity(_:)),
                keyEquivalent: ""
            )
            item.representedObject = density.rawValue
            item.state = preferences.contentDensity == density ? .on : .off
            item.target = self
            densityMenu.addItem(item)
        }
        let densityItem = menu.addItem(withTitle: L10n.text("Content Density"), action: nil, keyEquivalent: "")
        densityItem.submenu = densityMenu

        let textSizeMenu = NSMenu()
        for size in TextSize.allCases {
            let item = NSMenuItem(title: size.title, action: #selector(contextSetTextSize(_:)), keyEquivalent: "")
            item.representedObject = size.rawValue
            item.state = preferences.textSize == size ? .on : .off
            item.target = self
            textSizeMenu.addItem(item)
        }
        let textSizeItem = menu.addItem(withTitle: L10n.text("Text Size"), action: nil, keyEquivalent: "")
        textSizeItem.submenu = textSizeMenu

        menu.addItem(.separator())
        let updateItem = menu.addItem(
            withTitle: updateVersion.map { L10n.format("Update Available: Hisingen %@", $0) }
                ?? L10n.text("Check for Updates…"),
            action: #selector(contextCheckForUpdates), keyEquivalent: ""
        )
        updateItem.target = self
        let settingsItem = menu.addItem(
            withTitle: L10n.text("Preferences…"),
            action: #selector(contextSettings),
            keyEquivalent: ","
        )
        settingsItem.target = self
        let quitItem = menu.addItem(
            withTitle: L10n.text("Quit Hisingen"),
            action: #selector(contextQuit),
            keyEquivalent: "q"
        )
        quitItem.target = self
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.height + 4), in: button)
    }

    /// Adds one action row wired to `target`. The brand extras in `quickControlsMenu` are all
    /// this shape; keeping the target assignment in one place stops a row being added unwired.
    @discardableResult
    private static func addTargetItem(
        to menu: NSMenu, title: String, action: Selector, target: NSObject?
    ) -> NSMenuItem {
        let item = menu.addItem(withTitle: title, action: action, keyEquivalent: "")
        item.target = target
        return item
    }

    /// Both brands' quick-controls submenu in one builder, so the entries that differ by
    /// brand and the order they appear in are characterised in one place. Static with an
    /// explicit target (the controller in production) so menu construction can be tested
    /// without a status item.
    static func quickControlsMenu(
        for state: VehicleState, isVolvo: Bool, preferences: PreferencesStore, target: NSObject?
    ) -> NSMenu {
        let controlsMenu = NSMenu()

        if isVolvo {
            controlsMenu.addItem(lockMenuItem(for: state, target: target))
            controlsMenu.addItem(climateMenuItem(for: state, preferences: preferences, target: target))
            controlsMenu.addItem(flashLightsMenuItem(target: target))
            controlsMenu.addItem(honkHornMenuItem(target: target))
            controlsMenu.addItem(honkAndFlashMenuItem(target: target))
        } else {
            // Polestar quick controls
            controlsMenu.addItem(lockMenuItem(for: state, target: target))

            // Tailgate toggle if supported
            if state.otaCapabilities?.supportsTrunkControl == true {
                let tailgateIsOpen = state.exteriorStatus?.isTailgateOpen ?? false
                let tailgateItem = addTargetItem(
                    to: controlsMenu,
                    title: tailgateIsOpen ? L10n.text("Close Tailgate") : L10n.text("Open Tailgate"),
                    action: #selector(contextToggleTailgate),
                    target: target
                )
                tailgateItem.image = NSImage(systemSymbolName: tailgateIsOpen ? "car.side" : "car.side.rear.open",
                                            accessibilityDescription: nil)
            }

            // Trunk unlock if supported
            if state.otaCapabilities?.supportsTrunkUnlock == true {
                addTargetItem(
                    to: controlsMenu, title: L10n.text("Unlock Trunk"),
                    action: #selector(contextUnlockTrunk), target: target)
            }

            controlsMenu.addItem(.separator())

            // Windows and charging were reachable only by opening the panel. They use the
            // same command path as the cards, so capability, authorization and confirmation
            // behave identically.
            if state.capabilityProfile.permits(.windows) {
                let windowsOpen = state.exteriorStatus?.windowStates.contains { $0 == .open || $0 == .ajar } ?? false
                addTargetItem(
                    to: controlsMenu,
                    title: windowsOpen ? L10n.text("Close Windows") : L10n.text("Vent Windows"),
                    action: #selector(contextToggleWindows), target: target)
            }

            let chargeNow = state.energy.chargeNowActive == true
            addTargetItem(
                to: controlsMenu,
                title: chargeNow ? L10n.text("Resume Schedule") : L10n.text("Charge Now"),
                action: #selector(contextToggleChargingOverride), target: target)

            if state.airQuality?.canTogglePreCleaning == true {
                let cleaning = state.airQuality?.cleaningState == .on || state.airQuality?.cleaningState == .pending
                addTargetItem(
                    to: controlsMenu,
                    title: cleaning ? L10n.text("Stop Pre-cleaning") : L10n.text("Start Pre-cleaning"),
                    action: #selector(contextTogglePreCleaning), target: target)
            }

            controlsMenu.addItem(climateMenuItem(for: state, preferences: preferences, target: target))
            controlsMenu.addItem(flashLightsMenuItem(target: target))
            controlsMenu.addItem(honkAndFlashMenuItem(target: target))
        }

        return controlsMenu
    }

    // MARK: - Quick-control menu items

    // Both brands show the same lock, climate, flash and honk/flash entries; only the
    // brand-specific extras and their order differ. One factory each keeps the titles,
    // selectors and target wiring from being edited in two places.

    private static func lockMenuItem(for state: VehicleState, target: NSObject?) -> NSMenuItem {
        let isLocked = state.exteriorStatus?.isLocked == true
        let item = NSMenuItem(
            title: isLocked ? L10n.text("Unlock Doors") : L10n.text("Lock Doors"),
            action: #selector(contextToggleLock),
            keyEquivalent: ""
        )
        item.target = target
        return item
    }

    private static func climateMenuItem(for state: VehicleState, preferences: PreferencesStore, target: NSObject?) -> NSMenuItem {
        let active = state.isClimateActive
        let item = NSMenuItem(
            title: active ? L10n.text("Stop Climate") : L10n.format("Start Climate (%@)", Format.temperature(celsius: preferences.remoteClimateTemperature, unit: preferences.temperatureUnit, decimals: 0)),
            action: #selector(contextToggleClimate),
            keyEquivalent: ""
        )
        item.target = target
        return item
    }

    private static func flashLightsMenuItem(target: NSObject?) -> NSMenuItem {
        let item = NSMenuItem(
            title: L10n.text("Flash Lights"),
            action: #selector(contextFlashLights),
            keyEquivalent: ""
        )
        item.target = target
        return item
    }

    private static func honkHornMenuItem(target: NSObject?) -> NSMenuItem {
        let item = NSMenuItem(
            title: L10n.text("Honk Horn"),
            action: #selector(contextHonkHorn),
            keyEquivalent: ""
        )
        item.target = target
        return item
    }

    private static func honkAndFlashMenuItem(target: NSObject?) -> NSMenuItem {
        let item = NSMenuItem(
            title: L10n.text("Honk & Flash"),
            action: #selector(contextHonkAndFlash),
            keyEquivalent: ""
        )
        item.target = target
        return item
    }

    // MARK: - Timers, software updates and charge locations

    /// The gate the Controls tab builds, from the same authority the dispatch uses: the live
    /// session's brand, not `preferences.activeBrand`. Every new row below is asked of it, and
    /// every row dispatches through `gate.send`, so the menu cannot offer what the tab refuses.
    func commandGate(for state: VehicleState) -> ControlsCommandGate {
        ControlsCommandGate(
            state: state,
            brand: onCommandBrand(),
            preferences: preferences,
            remoteCommandInProgress: remoteCommandInProgress,
            inFlightCommandID: inFlightRemoteCommandID,
            onRemoteCommand: onRemoteCommand
        )
    }

    /// Nil when the reader switched schedules off or the provider cannot write them. The section
    /// must not claim "No timers reported." for a question the app never asked.
    private func timersMenuItem(for state: VehicleState, gate: ControlsCommandGate) -> NSMenuItem? {
        guard MenuBarQuickControls.canOfferTimers(gate: gate) else { return nil }
        let submenu = NSMenu()
        let rows = MenuBarQuickControls.timerRows(for: state, gate: gate)
        if rows.isEmpty {
            // A blank submenu looks broken. This row says the car reported none, which is a
            // different statement from "this Mac has none" and is the one the app can make.
            let empty = NSMenuItem(title: L10n.text("No timers reported."), action: nil, keyEquivalent: "")
            empty.isEnabled = false
            submenu.addItem(empty)
        } else {
            for (index, row) in rows.enumerated() {
                let item = quickControlItem(
                    title: row.title, command: row.command,
                    availability: row.availability, index: index
                )
                item.state = row.isOn ? .on : .off
                submenu.addItem(item)
            }
        }
        let item = NSMenuItem(title: L10n.text("Timers"), action: nil, keyEquivalent: "")
        item.submenu = submenu
        return item
    }

    /// Nil when the car reports no software state that the tab would act on. An installable or
    /// scheduled update is the only reason a menu row exists; every other state is status, and
    /// status stays in the tab.
    private func softwareMenuItem(for state: VehicleState, gate: ControlsCommandGate) -> NSMenuItem? {
        let rows = MenuBarQuickControls.softwareRows(for: state.softwareInfo, gate: gate)
        guard !rows.isEmpty else { return nil }

        let submenu = NSMenu()
        var scheduleMenu: NSMenu?
        for row in rows {
            if case .schedule = row.kind {
                let menu = scheduleMenu ?? NSMenu()
                scheduleMenu = menu
                menu.addItem(quickControlItem(
                    title: row.title, command: row.command,
                    availability: row.availability, index: menu.items.count
                ))
            } else {
                let item = quickControlItem(
                    title: row.title, command: row.command,
                    availability: row.availability, index: nil
                )
                switch row.kind {
                case .installNow: item.keyEquivalent = "i"
                case .cancel: item.keyEquivalent = "c"
                case .schedule: break
                }
                submenu.addItem(item)
            }
        }
        if let scheduleMenu {
            let scheduleItem = NSMenuItem(title: L10n.text("Schedule"), action: nil, keyEquivalent: "")
            scheduleItem.submenu = scheduleMenu
            scheduleItem.keyEquivalent = "s"
            // The direct install stays first; the three delays are one level in, the same order
            // the OTA card draws them.
            submenu.insertItem(scheduleItem, at: min(1, submenu.items.count))
        }

        let item = NSMenuItem(title: L10n.text("Software Updates"), action: nil, keyEquivalent: "")
        item.submenu = submenu
        return item
    }

    private func chargeLocationsMenuItem(for state: VehicleState, gate: ControlsCommandGate) -> NSMenuItem? {
        guard gate.features.contains(.chargeLocations) else { return nil }
        let submenu = NSMenu()

        if MenuBarQuickControls.canSaveCurrentLocation(in: state, gate: gate) {
            let add = NSMenuItem(
                title: L10n.text("Save Current Location…"),
                action: #selector(contextSaveCurrentLocation),
                keyEquivalent: "a"
            )
            add.target = self
            add.toolTip = L10n.text("Saves the vehicle's current position. Do this while parked where you normally charge.")
            submenu.addItem(add)
        }

        let rows = MenuBarQuickControls.locationRows(for: state, gate: gate)
        if !rows.isEmpty {
            if !submenu.items.isEmpty { submenu.addItem(.separator()) }
            for (index, row) in rows.enumerated() {
                let item = quickControlItem(
                    title: row.title, command: row.command,
                    availability: row.availability, index: index
                )
                item.state = row.isOn ? .on : .off
                submenu.addItem(item)
            }
        }

        guard !submenu.items.isEmpty else { return nil }
        let item = NSMenuItem(title: L10n.text("Charge Locations"), action: nil, keyEquivalent: "")
        item.submenu = submenu
        return item
    }

    /// One row bound to the exact command it sends. The row is disabled when the gate would
    /// refuse it, and the reason rides along as the tooltip so a dimmed row explains itself.
    private func quickControlItem(
        title: String,
        command: RemoteCommand,
        availability: CommandAvailability,
        index: Int?
    ) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: #selector(contextRunQuickControl(_:)), keyEquivalent: "")
        item.target = self
        item.representedObject = QuickControlCommand(command)
        item.isEnabled = availability.isAvailable
        item.toolTip = availability.shortReason
        if let index, index < 9 {
            // A menu item's key equivalent is live only while a menu is tracking. It is not a
            // global shortcut, which keeps remote commands off a keystroke the reader did not
            // ask for (DESIGN.md leaves those to a separate decision).
            item.keyEquivalent = "\(index + 1)"
        }
        return item
    }

    @objc private func contextRunQuickControl(_ sender: NSMenuItem) {
        guard let control = sender.representedObject as? QuickControlCommand else { return }
        runQuickControl(control.command)
    }

    func runQuickControl(_ command: RemoteCommand) {
        guard let state = latestState else { return }
        commandGate(for: state).send(command)
    }

    @objc func contextSaveCurrentLocation() {
        guard let state = latestState else { return }
        let gate = commandGate(for: state)
        guard MenuBarQuickControls.canSaveCurrentLocation(in: state, gate: gate) else { return }
        guard let alias = Self.promptForChargeLocationAlias() else { return }

        // A name is the only value the car needs. The other fields take the sheet's defaults,
        // so saving this parking spot does not require opening the panel.
        let bounds = VehicleChargeBounds(capabilities: state.otaCapabilities).amperageRange
        let reported = state.energy.currentLimitAmps.flatMap { $0 > 0 ? $0 : nil } ?? 16
        gate.send(.createChargeLocationAtCar(
            alias: alias,
            ampLimit: min(bounds.upperBound, max(bounds.lowerBound, reported)),
            minimumSoc: 0,
            optimisedCharging: false
        ))
    }

    /// A blank name used to become an unnamed location, so an empty Save is refused with the
    /// same sentence the sheet shows, instead of saving something the reader did not name.
    private static func promptForChargeLocationAlias() -> String? {
        var problem: String?
        while true {
            let alert = NSAlert()
            alert.alertStyle = .informational
            alert.messageText = L10n.text("Save Charge Location")
            alert.informativeText = [
                L10n.text("Saves the vehicle's current position. Do this while parked where you normally charge."),
                problem
            ]
            .compactMap { $0 }
            .joined(separator: "\n\n")

            let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24))
            field.placeholderString = L10n.text("Home, Office…")
            field.setAccessibilityLabel(L10n.text("Name"))
            alert.accessoryView = field
            alert.addButton(withTitle: L10n.text("Save"))
            alert.addButton(withTitle: L10n.text("Cancel"))
            alert.window.initialFirstResponder = field

            NSApp.activate(ignoringOtherApps: true)
            guard alert.runModal() == .alertFirstButtonReturn else { return nil }

            let alias = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
            if !alias.isEmpty { return alias }
            problem = L10n.text("Give this location a name.")
        }
    }

    @objc private func contextOpenMaps() {
        guard let location = latestState?.location,
              let latitude = location.latitude,
              let longitude = location.longitude else { return }
        guard let url = Self.appleMapsURL(
            latitude: latitude,
            longitude: longitude,
            label: preferences.activeBrand.displayName
        ) else { return }
        NSWorkspace.shared.open(url)
    }

    static func appleMapsURL(latitude: Double, longitude: Double, label: String) -> URL? {
        MapLinks.appleMapsPin(latitude: latitude, longitude: longitude, label: label)
    }

    @objc private func contextCopyVIN() {
        guard let vin = latestState?.identity.vin, !vin.isEmpty else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(vin, forType: .string)
    }

    @objc private func contextSwitchCar(_ sender: NSMenuItem) {
        guard let vin = sender.representedObject as? String else { return }
        selectCar(vin)
    }

    @objc private func contextSwitchBrand(_ sender: NSMenuItem) {
        guard let raw = sender.representedObject as? String, let brand = VehicleBrand(rawValue: raw) else { return }
        onSettingsChanged(.switchToBrand(brand))
    }

    @objc private func contextSetPanelSize(_ sender: NSMenuItem) {
        guard let raw = sender.representedObject as? String, let size = PanelSize(rawValue: raw) else { return }
        preferences.panelSize = size
        // A picked preset replaces any custom override, matching Settings behavior.
        preferences.customPanelSizeEnabled = false
        refreshPopoverIfNeeded()
    }

    @objc private func contextSetContentDensity(_ sender: NSMenuItem) {
        guard let raw = sender.representedObject as? String, let density = ContentDensity(rawValue: raw) else { return }
        preferences.contentDensity = density
        refreshPopoverIfNeeded()
    }

    @objc private func contextSetTextSize(_ sender: NSMenuItem) {
        guard let raw = sender.representedObject as? Int, let size = TextSize(rawValue: raw) else { return }
        preferences.textSize = size
        refreshPopoverIfNeeded()
    }

    @objc private func contextSettings() {
        onSettings()
    }

    @objc func contextRefresh() {
        onRefresh()
    }

    @objc func contextOpenDashboardWindow() {
        openDetachedWindow()
    }

    @objc func contextOpenHistoryWindow() {
        openDetachedWindow(initialTab: .history)
    }

    @objc private func contextCheckForUpdates() {
        if updateVersion != nil { onOpenUpdate() } else { onCheckForUpdates() }
    }

    @objc private func contextQuit() {
        NSApplication.shared.terminate(nil)
    }

    @objc func contextToggleLock() {
        onRemoteCommand(Self.lockCommand(for: latestState))
    }

    @objc private func contextToggleTailgate() {
        let tailgateIsOpen = latestState?.exteriorStatus?.isTailgateOpen ?? false
        onRemoteCommand(tailgateIsOpen ? .closeTailgate : .openTailgate)
    }

    @objc private func contextUnlockTrunk() {
        onRemoteCommand(.unlockTrunk)
    }

    @objc func contextToggleClimate() {
        onRemoteCommand(Self.climateCommand(for: latestState, preferences: preferences))
    }

    @objc private func contextToggleWindows() {
        let windowsOpen = latestState?.exteriorStatus?.windowStates.contains {
            $0 == .open || $0 == .ajar
        } ?? false
        onRemoteCommand(windowsOpen ? .closeWindows : .openWindows)
    }

    @objc private func contextToggleChargingOverride() {
        let active = latestState?.energy.chargeNowActive == true
        onRemoteCommand(active ? .stopChargingOverride : .startChargingOverride)
    }

    @objc private func contextTogglePreCleaning() {
        let cleaning = latestState?.airQuality?.cleaningState == .on
            || latestState?.airQuality?.cleaningState == .pending
        onRemoteCommand(cleaning ? .stopPreCleaning : .startPreCleaning)
    }

    @objc private func contextFlashLights() {
        onRemoteCommand(.flashLights)
    }

    @objc private func contextHonkHorn() {
        onRemoteCommand(.honkHorn)
    }

    @objc private func contextHonkAndFlash() {
        guard onCommandBrand() == .volvo else { return }
        onRemoteCommand(.honkAndFlash)
    }
}
