import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension AppDelegate {
    func toggleSettingsInPopover() {
        showSettingsWindow()
    }

    func showSettingsWindow(destination: SettingsDestination? = nil) {
        updateSettingsWindow(force: true)
        let window = settingsWindow ?? makeSettingsWindow()
        if let destination { settingsModel.request = SettingsPageRequest(page: destination) }
        if !window.isVisible {
            preferences.settingsHistory.synchronize()
            statusController.dismissSettings()
        }
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func makeSettingsWindow() -> NSWindow {
        let settings = SettingsWindowView(
            model: settingsModel,
            database: vehicleDatabase,
            imageCache: imageCache,
            onSettingsChanged: { [weak self] change in
                guard let self else { return }
                if case .closeSettings = change {
                    self.closeSettingsWindow()
                } else {
                    self.settingsChanged(change)
                }
            },
            onSignOut: { [weak self] selection in self?.signOut(selection: selection) },
            liveFleet: { [weak self] in
                self?.fleetStore.snapshot(activeState: self?.vehicleSession.latest) ?? FleetSnapshot()
            },
            accountConnection: statusController.accountConnection,
            onTestConnection: { [weak self] brand in
                guard let self else {
                    return ConnectionCheck(success: false, message: L10n.text("Hisingen is no longer running."), failureKind: nil)
                }
                return await self.connectionTester.test(brand: brand)
            }
        )
        .environment(\.preferencesStore, preferences)
        .environment(\.homeCharging, homeCharging)

        let openingSize = Self.settingsOpeningSize(on: NSScreen.main ?? NSScreen.screens.first)
        let window = NSWindow(
            contentRect: NSRect(origin: .zero, size: openingSize),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        window.title = L10n.text("Hisingen Settings")
        let host = NSHostingController(rootView: settings)
        host.sizingOptions = []
        window.contentViewController = host
        window.contentMinSize = NSSize(width: 480, height: 480)
        window.isReleasedWhenClosed = false
        window.setContentSize(openingSize)
        window.center()
        // V4: the page is one readable column now, so frames saved for the wide cards would open half empty.
        window.setFrameAutosaveName("HisingenSettingsWindowV4")
        settingsWindow = window
        // Coming back from the panel or another window: what was changed there is not this window's to undo.
        NotificationCenter.default.addObserver(forName: NSWindow.didBecomeKeyNotification, object: window, queue: .main) { [preferences] _ in
            MainActor.assumeIsolated { preferences.settingsHistory.synchronize() }
        }
        return window
    }

    /// Hands an open window the current car, garage and permissions. It keeps its page, its scroll
    /// position and whatever is being typed.
    func updateSettingsWindow(force: Bool = false) {
        guard force || settingsWindow?.isVisible == true else { return }
        settingsModel.notificationPermission = statusController.notificationPermission
        settingsModel.state = vehicleSession.latest
        settingsModel.refreshError = vehicleSession.lastError
        settingsModel.fleet = fleetStore.snapshot(activeState: vehicleSession.latest)
        settingsModel.updateVersion = statusController.updateVersion
    }

    /// The sidebar plus one column of settings, as tall as the screen comfortably allows.
    static func settingsOpeningSize(on screen: NSScreen?) -> NSSize {
        let visible = screen?.visibleFrame.size ?? NSSize(width: 1_440, height: 900)
        return NSSize(
            width: min(1_020, visible.width),
            height: min(860, max(640, (visible.height * 0.86).rounded()))
        )
    }

    func closeSettingsWindow() {
        settingsWindow?.orderOut(nil)
    }

    func settingsChanged(_ change: SettingsChange) {
        switch change {
        case .credentials:
            preferences.accountStore.commitActiveAccount(for: .polestar)
            vehicleSession.credentialsDidChange(for: .polestar)
        case .accountAdded:
            // The new account is empty until the sign-in form below completes; do not resume a
            // provider session for it, or the app would try to authenticate with no credentials.
            Task { @MainActor [weak self] in self?.refreshSettingsSurface() }
        case .accountSwitched:
            vehicleSession.accountDidSwitch(to: preferences.activeBrand)
            Task { @MainActor [weak self] in self?.refreshSettingsSurface() }
        case .volvoSignIn(let clientID, let clientSecret, let vccApiKey, let nickname):
            signInCoordinator.beginVolvoSignIn(clientID: clientID, clientSecret: clientSecret, vccApiKey: vccApiKey, nickname: nickname)
        case .polestarCommandAuthorization:
            signInCoordinator.beginPolestarCommandAuthorization()
        case .polestarCommandAuthorizationForceLogin:
            signInCoordinator.beginPolestarCommandAuthorization(forceLogin: true)
        case .polestarWebSignIn:
            signInCoordinator.beginPolestarWebSignIn()
        case .reauthenticate(let brand):
            switch brand {
            case .polestar:
                if preferences.polestarConnectionMode == .dataPortal {
                    vehicleSession.credentialsDidChange(for: .polestar)
                } else {
                    // Interactive browser window – no Polestar ID password re-entry.
                    signInCoordinator.beginPolestarWebSignIn()
                }
            case .volvo:
                // Re-run the browser OAuth with the developer keys already on file.
                let volvoVIN = preferences.vin(for: .volvo)
                signInCoordinator.beginVolvoSignIn(
                    clientID: preferences.volvoClientID, clientSecret: "", vccApiKey: "",
                    nickname: volvoVIN.isEmpty ? "" : preferences.vehicleNickname(for: volvoVIN),
                    forceInteractive: true
                )
            }
        case .switchToBrand(let brand):
            switch brand {
            case .polestar:
                vehicleSession.switchToBrandAndResume(.polestar)
            case .volvo:
                if preferences.hasResumableSession(for: .volvo) {
                    vehicleSession.switchToBrandAndResume(.volvo)
                } else {
                    signInCoordinator.beginVolvoSignIn(clientID: preferences.volvoClientID, clientSecret: "", vccApiKey: "", nickname: "")
                }
            }
        case .selectVehicle(let vin):
            selectVehicle(vin: vin)
        case .reconnectVehicle(let vin):
            vehicleSession.reconnectVehicle(vin: vin)
            Task { @MainActor [weak self] in self?.refreshSettingsSurface() }
        case .closeSettings:
            closeSettingsWindow()
        case .demoMode(let enabled):
            preferences.isDemoMode = enabled
            // Anything typed while looking at the sample car goes with it.
            if !enabled { try? vehicleDatabase.wipeVehicleOrThrow(for: DemoMode.vin) }
            AppRelaunch.relaunch()
        case .exportDiagnosticLogs:
            exportDiagnosticLogs()
        case .features:
            notifier.featureSelectionDidChange()
            notifier.requestAuthorizationIfAnyAlertEnabled()
            updateController.applyConfiguration()
            vehicleSession.reloadVehicleMetadata()
            dockWarningBadge.refresh()
            chargingPlannerController.reload()
            priceAlertController.reload()
            Task { @MainActor [vehicleDatabase, preferences] in
                await DueDateReminders.syncStored(database: vehicleDatabase, preferences: preferences)
            }
        case .notifications:
            notifier.requestAuthorizationIfAnyAlertEnabled()
            Task { await notifier.rescheduleHeldAlerts() }
            dockWarningBadge.refresh()
            priceAlertController.reload()
        case .presentation:
            preferences.applyAppearance()
            vehicleSession.reloadVehicleMetadata()
            // The rate mode decides what the price alert compares against, so a switch between
            // automatic and fixed pricing arms or disarms it here.
            priceAlertController.reload()
        case .panelLayout, .timeFormat:
            break
        case .launchAtLogin:
            launchAtLoginController.reconcile(userInitiated: true)
        case .dockIcon:
            applyDockIconPolicy()
            dockWarningBadge.refresh()
        case .updater:
            updateController.applyConfiguration()
        case .checkForUpdates:
            updateController.checkNow()
        case .broadcastCommand(let command, let approved):
            Task { @MainActor [weak self] in
                await self?.runFleetBroadcast(command, approved: approved)
            }
        case .reporting:
            recurringReports.reload()
        case .automation:
            preferences.pruneRuleEffects()
            calendarPreconditioning.reload()
            scheduledCommands.reload()
            // The reader may have changed what a trigger watches; the next snapshot should
            // establish where the car is rather than compare against a location they removed.
            locationTriggers.resetObservations()
            conditionTriggers.reload()
        }
        render()
    }


    /// Applies the Dock icon preference. The bundle declares LSUIElement, so macOS starts the
    /// process as an accessory app and only this policy change can summon the Dock tile while
    /// running. The warning badge rides the same switch: a badge on a hidden tile paints
    /// nothing, and a freshly visible tile needs the current count.
    func applyDockIconPolicy() {
        NSApp.setActivationPolicy(preferences.showDockIcon ? .regular : .accessory)
    }
}
