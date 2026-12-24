import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Privacy & Data → History on this Mac: what is kept, getting it out, upkeep, and
/// erasing it, each in its own group.
@MainActor
struct SettingsDatabaseCard: View {
    let state: VehicleState?
    /// The garage, so the per-vehicle log picker can name every car rather than only the
    /// partitions that happen to hold rows.
    var fleet = FleetSnapshot()
    let database: VehicleDatabase
    /// The tier the maintenance actions must drop alongside the rows. This is the app's cache,
    /// not `CarImageCache.shared` – the two are different instances and dropping the wrong one
    /// leaves erased artwork resident in memory.
    let imageCache: CarImageCache
    var onExportDiagnosticLogs: (() -> Void)? = nil
    var onPresentationChanged: () -> Void = {}
    var onOpenHistory: (() -> Void)? = nil

    @Environment(\.preferencesStore) private var preferences

    @State private var isMaintaining = false
    @State private var showPruneConfirmation = false
    @State private var showLocationClearConfirmation = false
    @State private var showWipeConfirmation = false
    @State private var showFleetLocationClearConfirmation = false
    @State private var showFleetWipeConfirmation = false
    @State private var erasePreview = ""
    @State private var showAPIDiagnosticInspector = false
    @State private var revision = 0
    @State private var feedback: (message: String, isError: Bool)?
    @State private var stats = Stats(
        counts: (snapshots: 0, chargingSessions: 0, chargingSamples: 0,
                 batteryHealth: 0, telemetry: 0, commands: 0),
        sizeBytes: 0)

    struct Stats: Sendable {
        let counts: (snapshots: Int, chargingSessions: Int, chargingSamples: Int,
                     batteryHealth: Int, telemetry: Int, commands: Int)
        let sizeBytes: Int64
    }

    private var retentionDays: Int { preferences.historySampleRetentionDays }

    var body: some View {
        let _ = revision
        confirmationDialogs(
            VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                historyCard
                exportCard
                eraseCard
            }
            .task { await loadStats() }
            .sheet(isPresented: $showAPIDiagnosticInspector) {
                APIDiagnosticInspectorView(fleet: fleet, activeVIN: state?.identity.vin)
            }
        )
    }

    // MARK: - What is kept

    private var historyCard: some View {
        let counts = stats.counts
        let count = { (value: Int) in Format.count(value) }
        return SettingsCard(
            L10n.text("History on This Mac"),
            note: L10n.format("%@ on disk: %@ charging sessions, %@ vehicle readings and %@ remote commands.",
                              stats.sizeBytes.formatted(.byteCount(style: .file, spellsOutZero: false).locale(L10n.displayLocale)),
                              count(counts.chargingSessions), count(counts.snapshots + counts.telemetry), count(counts.commands))
        ) {
            // The store was written by a newer build. This is where the reader learns why their
            // history looks empty and that nothing was deleted, above the controls that would
            // otherwise act on a database this build cannot read.
            if let incompatibility = database.schemaIncompatibility {
                SettingsNotice(symbol: "exclamationmark.triangle", title: incompatibility.message)
            }
            SettingsToggleRow(
                L10n.text("Charging Session History"),
                detail: L10n.format("Charging sessions are kept for %d days, monthly totals until you erase the vehicle.",
                                    VehicleDatabase.sessionRetentionDays),
                isOn: Binding(get: { preferences.storeChargingHistory }, set: {
                    preferences.storeChargingHistory = $0
                    changed()
                }))
            SettingsPickerRow(
                L10n.text("Keep detailed readings for"),
                detail: L10n.text("The minute-by-minute samples behind the charts."),
                selection: Binding(get: { retentionDays }, set: {
                    preferences.historySampleRetentionDays = $0
                    changed()
                }), options: [30, 90, 180, 365]) { L10n.format("%d days", $0) }
            SettingsToggleRow(
                L10n.text("Store precise location history"),
                detail: L10n.text("Off by default. Live parking location still works, but coordinates are not written to history."),
                isOn: locationHistory)
            SettingsToggleRow(
                L10n.text("Erase local history on sign out"),
                detail: L10n.text("Off by default. Signing out keeps charging, trip and health history on this Mac; turn on to remove it with the session."),
                isOn: Binding(get: { preferences.eraseHistoryOnSignOut }, set: {
                    preferences.eraseHistoryOnSignOut = $0
                    changed()
                }))
        }
    }

    /// Turning this off can also remove what is already stored, so it asks which was meant. The
    /// switch stays on until the reader answers.
    private var locationHistory: Binding<Bool> {
        Binding(get: { preferences.persistLocationHistory }, set: { isOn in
            if isOn {
                preferences.persistLocationHistory = true
                changed()
            } else if selectedVIN == nil {
                // Nothing is loaded to name, and an unnamed clear used to widen to every vehicle.
                // Fleet-wide clearing is its own action below.
                stopStoringLocations()
            } else {
                showLocationClearConfirmation = true
            }
        })
    }

    private func stopStoringLocations() {
        preferences.persistLocationHistory = false
        changed()
        setFeedback((L10n.text("New locations will no longer be stored. Existing saved locations are kept."), false))
    }

    private func changed() {
        revision += 1
        onPresentationChanged()
    }

    // MARK: - Getting it out, and upkeep

    private var exportCard: some View {
        SettingsCard(
            L10n.text("Export & Maintenance"),
            note: L10n.text("Exports may contain vehicle identifiers and telemetry. Review files before sharing them.")
        ) {
            SettingsRow(L10n.text("Export history"),
                        detail: selectedVIN == nil ? nil : L10n.text("Tables cover the car on screen, the JSON file every car.")) {
                exportMenu
            }
            if let onOpenHistory, state != nil {
                NavigationRow(title: L10n.text("Export from Log"),
                              detail: L10n.text("Choose the period and the columns yourself."), action: onOpenHistory)
                    .settingsNavigationRow()
            }
            SettingsActionRow(
                title: L10n.text("Diagnostic logs"),
                detail: L10n.text("Bundles recent app log entries, refresh diagnostics, and redacted API request metadata into one file you can attach to a bug report."),
                button: L10n.text("Export…")) { onExportDiagnosticLogs?() }
            SettingsActionRow(
                title: L10n.text("Live API log"),
                detail: L10n.text("Shows the in-memory redacted request log with live filters. No raw credentials, VINs, or locations are retained."),
                button: L10n.text("button.open")) { showAPIDiagnosticInspector = true }
            SettingsActionRow(
                title: L10n.text("Compact history file"), detail: L10n.text("Gives unused space back to the disk. Nothing is removed."),
                button: L10n.text("button.compact")) { runMaintenance(.vacuum) }
                .disabled(isMaintaining)
            SettingsActionRow(
                title: L10n.text("Remove old readings now"),
                detail: L10n.format("Clears samples older than %d days, which otherwise happens by itself.", retentionDays),
                button: L10n.text("Remove…")) { showPruneConfirmation = true }
                .disabled(isMaintaining)
            status
        }
        .hisAnimation(Motion.stateChange, value: isMaintaining)
    }

    @ViewBuilder
    private var status: some View {
        if isMaintaining {
            HStack(spacing: 6) {
                ProgressView().controlSize(.small)
                Text(L10n.text("Database maintenance in progress…"))
            }
            .hisType(.label)
            .foregroundStyle(HisingenTheme.inkMuted)
            .padding(.vertical, 8)
            .accessibilityElement(children: .combine)
            .transition(.opacity)
        }
        if let feedback { SettingsFeedbackLine(message: feedback.message, isError: feedback.isError) }
    }

    private var exportMenu: some View {
        let vin = selectedVIN
        return SettingsMenu(L10n.text("Export"), name: L10n.text("Export history")) {
            Button(L10n.text("Charging sessions (CSV)")) {
                exportCSV("charging_sessions", vin) { $0.charging.exportChargingSessionsCSV(for: vin) }
            }
            Button(L10n.text("Battery health (CSV)")) {
                exportCSV("battery_health", vin) { $0.history.exportBatteryHealthCSV(for: vin) }
            }
            if let vin {
                Button(L10n.text("Trips (CSV)")) { exportCSV("telemetry", vin) { $0.history.exportTelemetryCSV(for: vin) } }
                Button(L10n.text("Remote commands (CSV)")) { exportCSV("command_audit", vin) { $0.history.exportCommandAuditsCSV(for: vin) } }
                Button(L10n.text("Air quality (CSV)")) { exportCSV("air_quality", vin) { $0.history.exportAirQualityCSV(for: vin) } }
            }
            Divider()
            Button(L10n.text("All History (JSON)"), action: exportEverything)
        }
    }

    private func exportEverything() {
        // Coordinates are included only when location history is opted in, mirroring the
        // retention choice above.
        let includeCoords = preferences.persistLocationHistory
        let db = database
        Task { @MainActor in
            let data: Data? = await Task.detached(priority: .userInitiated) {
                try? db.exportBackupJSON(includeCoordinates: includeCoords)
            }.value
            guard let data else {
                setFeedback((L10n.text("The backup could not be created."), true))
                return
            }
            saveDataWithPanel(suggestedFilename: "hisingen_backup_\(Int(Date().timeIntervalSince1970)).json",
                              contentType: .json, data: data)
        }
    }

    // MARK: - Erasing

    /// Every button names its own scope: the per-vehicle one must not be able to mean "every
    /// vehicle" by being pressed while no vehicle is loaded.
    private var eraseCard: some View {
        SettingsCard(L10n.text("Erase"), note: L10n.text("Each of these asks first and cannot be undone.")) {
            SettingsActionRow(title: L10n.text("Saved locations of every vehicle"), button: L10n.text("Erase…"), isDestructive: true) {
                showFleetLocationClearConfirmation = true
            }
            .disabled(isMaintaining)
            SettingsActionRow(title: L10n.text("Everything saved about this vehicle"),
                              detail: selectedVIN == nil ? L10n.text("No vehicle selected") : nil,
                              button: L10n.text("Erase…"), isDestructive: true) {
                guard let vin = selectedVIN else { return }
                erasePreview = previewText(.vehicle(vin))
                showWipeConfirmation = true
            }
                .disabled(selectedVIN == nil || isMaintaining)
            SettingsActionRow(title: L10n.text("Everything saved about every vehicle"),
                              detail: L10n.text("Also removes saved vehicle and home charging sign-ins."),
                              button: L10n.text("Erase…"), isDestructive: true) {
                erasePreview = previewText(.all)
                showFleetWipeConfirmation = true
            }
                .disabled(isMaintaining)
        }
    }

    // MARK: - Confirmation dialogs

    /// Attaches every destructive confirmation to the card. Applied last so the presentation
    /// chain matches the original modifier order exactly.
    private func confirmationDialogs<Content: View>(_ content: Content) -> some View {
        content
            .confirmationDialog(
                L10n.text("Prune old historical samples?"),
                isPresented: $showPruneConfirmation,
                titleVisibility: .visible
            ) {
                Button(L10n.format("Prune Samples Older Than %d Days", retentionDays), role: .destructive) {
                    runMaintenance(.prune(days: retentionDays))
                }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: {
                Text(L10n.format("Charging samples and telemetry older than %d days will be permanently removed. Summary sessions are kept.", retentionDays))
            }
            .confirmationDialog(
                L10n.text("Stop storing and clear saved locations?"),
                isPresented: $showLocationClearConfirmation,
                titleVisibility: .visible
            ) {
                // Three answers, not two. The only non-cancel option was deletion, so a reader who wanted
                // to stop *recording* location while keeping what already exists had no path at all:
                // destroy the data or stay opted in.
                Button(L10n.text("Stop Storing, Keep Locations")) {
                    stopStoringLocations()
                }
                // Offered only with a loaded vehicle: this dialog used to clear every vehicle's
                // coordinates whenever no snapshot was loaded. That is a fleet-wide action, and it has
                // its own labelled button and confirmation instead.
                if let vin = selectedVIN {
                    Button(L10n.text("Stop Storing & Clear Locations"), role: .destructive) {
                        runMaintenance(.clearLocations(.vehicle(vin)))
                    }
                }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: {
                Text(L10n.text("Saved coordinates for the current vehicle will be permanently removed. Live parking location will still work."))
            }
            .confirmationDialog(
                L10n.text("Clear saved locations for every vehicle?"),
                isPresented: $showFleetLocationClearConfirmation,
                titleVisibility: .visible
            ) {
                Button(L10n.text("Clear All Locations"), role: .destructive) {
                    runMaintenance(.clearLocations(.all))
                }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: {
                Text(L10n.text("Saved coordinates for every vehicle will be permanently removed. Live parking location will still work."))
            }
            .confirmationDialog(
                L10n.text("Erase this vehicle’s local data?"),
                isPresented: $showWipeConfirmation,
                titleVisibility: .visible
            ) {
                Button(L10n.text("Erase Permanently"), role: .destructive) {
                    guard let vin = selectedVIN else { return }
                    runMaintenance(.wipe(.vehicle(vin)))
                }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: {
                Text(L10n.text("Snapshots, cached images, charging and fuel history, telemetry, health logs, air quality, command audits, and this vehicle’s name and theme will be permanently removed. Account credentials are kept.")
                     + "\n\n" + erasePreview)
            }
            .confirmationDialog(
                L10n.text("Erase all local vehicle data?"),
                isPresented: $showFleetWipeConfirmation,
                titleVisibility: .visible
            ) {
                Button(L10n.text("Erase Everything Permanently"), role: .destructive) {
                    runMaintenance(.wipe(.all))
                }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: {
                Text(L10n.text("This permanently deletes all vehicle history, cached images, settings for each vehicle, and saved vehicle and home charging credentials from this Mac.")
                     + "\n\n" + erasePreview)
            }
    }

    // MARK: - Maintenance

    private func previewText(_ scope: VehicleScope) -> String {
        let preview = ErasePreview(scope: scope, knownVINs: fleet.vehicles, database: database,
                                   defaults: preferences.d)
        let names = preview.vins.map {
            StatusItemController.exceptionName(vin: $0, state: fleet.snapshot(for: $0), cars: fleet.cars,
                                               preferences: preferences)
        }
        return preview.text(carNames: names, wholeFleet: scope == .all)
    }

    private enum MaintenanceOperation: Equatable {
        case vacuum
        case prune(days: Int)
        case clearLocations(VehicleScope)
        case wipe(VehicleScope)
    }

    /// The vehicle the destructive actions act on. A snapshot with no VIN is no vehicle: the
    /// scope must be spellable, and these actions used to widen to the whole database when it
    /// was not.
    private var selectedVIN: String? {
        guard let vin = state?.identity.vin, !vin.isEmpty else { return nil }
        return vin
    }

    /// Single animation context for the feedback banner: its writers include
    /// NSSavePanel callbacks that run outside any SwiftUI transaction.
    private func setFeedback(_ value: (message: String, isError: Bool)?) {
        withAnimation(Motion.resolveCrossfade(Motion.stateChange)) {
            feedback = value
        }
    }

    private func runMaintenance(_ operation: MaintenanceOperation) {
        guard !isMaintaining else { return }
        isMaintaining = true
        setFeedback(nil)
        let eraser = LocalDataEraser(
            database: database, preferences: preferences, imageCache: imageCache,
            revokeGrants: StoredGrantRevoker.revoke)
        let scope: LocalDataEraser.Scope = switch operation {
        case .vacuum: .compact
        case .prune(let days): .samples(olderThanDays: days)
        case .clearLocations(let vehicles): .locations(vehicles)
        case .wipe(let vehicles): .everything(vehicles)
        }
        Task { @MainActor in
            do {
                try await eraser.performInBackground(scope)
                await loadStats()
                // Clearing locations also turns their preference off.
                revision += 1
                switch operation {
                case .vacuum: setFeedback((L10n.text("Database optimization completed."), false))
                case .prune: setFeedback((L10n.text("Old historical samples were pruned."), false))
                case .clearLocations: setFeedback((L10n.text("Saved location history was cleared."), false))
                case .wipe: setFeedback((L10n.text("Local vehicle data was erased."), false))
                }
            } catch let error as CredentialEraseError {
                await loadStats()
                let erased = L10n.text("Local vehicle data was erased.")
                setFeedback(("\(erased) \(error.localizedDescription)", true))
            } catch {
                setFeedback((L10n.format("Database maintenance failed: %@", error.localizedDescription), true))
            }
            isMaintaining = false
        }
    }

    private func loadStats() async {
        let db = database
        let loaded = await Task.detached(priority: .utility) {
            Stats(counts: db.recordCounts(), sizeBytes: db.databaseSizeBytes)
        }.value
        guard !Task.isCancelled else { return }
        stats = loaded
    }

    private func exportCSV(_ name: String, _ vin: String?, generate: @escaping @Sendable (VehicleDatabase) -> String) {
        let db = database
        Task { @MainActor in
            let csv = await Task.detached(priority: .userInitiated) { generate(db) }.value
            saveDataWithPanel(suggestedFilename: "\(name)_\(vin.map(preferences.exportVINComponent) ?? "all").csv",
                              contentType: .commaSeparatedText, data: Data(csv.utf8))
        }
    }

    private func saveDataWithPanel(suggestedFilename: String, contentType: UTType, data: Data) {
        FileExport.save(data, type: contentType, filename: suggestedFilename) { _, error in
            if let error {
                setFeedback((L10n.format("Export failed: %@", error.localizedDescription), true))
            } else {
                setFeedback((L10n.text("Export saved."), false))
                NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
            }
        }
    }
}
