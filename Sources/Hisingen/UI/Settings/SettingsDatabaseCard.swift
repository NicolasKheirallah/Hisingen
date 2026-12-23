import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// SQLite storage statistics, maintenance actions, and history exports – extracted from
/// `SettingsView` so data-management UI lives beside the persistence layer it drives.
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

    /// True only for a few seconds after the action, so the acknowledgement is an acknowledgement
    /// rather than a label that stays pinned until the next run.
    @State private var justOptimised = false
    @State private var justPruned = false
    @State private var isMaintaining = false
    @State private var showPruneConfirmation = false
    @State private var showLocationClearConfirmation = false
    @State private var showWipeConfirmation = false
    @State private var showFleetLocationClearConfirmation = false
    @State private var showFleetWipeConfirmation = false
    @State private var erasePreview = ""
    @State private var showAPIDiagnosticInspector = false
    @State private var persistLocationHistory = false
    @State private var retentionDays = 90
    @State private var eraseHistoryOnSignOut = false
    @State private var feedback: (message: String, isError: Bool)?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var stats = Stats(
        counts: (snapshots: 0, chargingSessions: 0, chargingSamples: 0,
                 batteryHealth: 0, telemetry: 0, commands: 0),
        sizeBytes: 0)

    struct Stats: Sendable {
        let counts: (snapshots: Int, chargingSessions: Int, chargingSamples: Int,
                     batteryHealth: Int, telemetry: Int, commands: Int)
        let sizeBytes: Int64
    }

    var body: some View {
        let counts = stats.counts
        let sizeStr = ByteCountFormatter.string(fromByteCount: stats.sizeBytes, countStyle: .file)

        confirmationDialogs(
            Card {
                VStack(alignment: .leading, spacing: 10) {
                    headerSection
                    statsSection(counts: counts, sizeStr: sizeStr)

                    if let incompatibility = database.schemaIncompatibility {
                        schemaIncompatibilityRow(incompatibility)
                    }

                    Divider().opacity(HisingenTheme.dividerOpacity)

                    locationHistoryRow

                    Divider().opacity(HisingenTheme.dividerOpacity)
                        .padding(.vertical, 2)

                    eraseOnSignOutRow

                    Divider().opacity(HisingenTheme.dividerOpacity)
                        .padding(.vertical, 2)

                    Toggle(L10n.text("Charging Session History"), isOn: Binding(
                        get: { preferences.storeChargingHistory },
                        set: {
                            preferences.storeChargingHistory = $0
                            onPresentationChanged()
                        }
                    ))
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    Text(L10n.text("Keep up to 20 local per-vehicle charging summaries"))
                        .hisType(.caption)
                        .foregroundStyle(.secondary)
                    retentionRow

                    Divider().opacity(HisingenTheme.dividerOpacity)
                        .padding(.vertical, 2)

                    Text(L10n.text("Exports may contain vehicle identifiers and telemetry. Review files before sharing them."))
                        .hisType(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    maintenanceSection
                }
            }
            .task {
                persistLocationHistory = preferences.persistLocationHistory
                retentionDays = preferences.historySampleRetentionDays
                eraseHistoryOnSignOut = preferences.eraseHistoryOnSignOut
                await loadStats()
            }
            .sheet(isPresented: $showAPIDiagnosticInspector) {
                APIDiagnosticInspectorView(fleet: fleet, activeVIN: state?.identity.vin)
            }
        )
    }

    // MARK: - Sections

    /// The store was written by a newer build. This is where the reader learns why their
    /// history looks empty and that nothing was deleted, above the controls that would
    /// otherwise act on a database this build cannot read.
    @ViewBuilder
    private func schemaIncompatibilityRow(
        _ incompatibility: VehicleDatabase.SchemaIncompatibility
    ) -> some View {
        Divider().opacity(HisingenTheme.dividerOpacity)
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundStyle(HisingenTheme.semanticWarning)
            Text(incompatibility.message)
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var headerSection: some View {
        CardHeader(symbol: "cylinder.split.1x2", title: L10n.text("SQLite Storage & Data"), color: HisingenTheme.semanticActive)
    }

    @ViewBuilder
    private func statsSection(counts: (snapshots: Int, chargingSessions: Int, chargingSamples: Int,
                                        batteryHealth: Int, telemetry: Int, commands: Int),
                              sizeStr: String) -> some View {
        VStack(spacing: 6) {
            KVRow(L10n.text("Database Engine"), "SQLite 3 · WAL Mode", symbol: "server.rack")
            KVRow(L10n.text("Storage Size"), sizeStr, symbol: "internaldrive")
            KVRow(L10n.text("Vehicle Snapshots"), "\(counts.snapshots)", symbol: "car.side")
            KVRow(L10n.text("Charging Sessions"), "\(counts.chargingSessions) (\(counts.chargingSamples) samples)", symbol: "bolt")
            KVRow(L10n.text("Battery Health Logs"), "\(counts.batteryHealth)", symbol: "heart")
            KVRow(L10n.text("Telemetry Entries"), "\(counts.telemetry)", symbol: "chart.xyaxis.line")
            KVRow(L10n.text("Remote Command Audit"), "\(counts.commands)", symbol: "checklist")
        }
    }

    @ViewBuilder
    private var locationHistoryRow: some View {
        HStack(spacing: 8) {
            Image(systemName: "location.slash")
                .hisType(.body)
                .foregroundStyle(.secondary)
                .frame(width: 16)
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Store precise location history"))
                    .hisType(.label, weight: .medium)
                Text(L10n.text("Off by default. Live parking location still works, but coordinates are not written to history."))
                    .hisType(.micro)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: $persistLocationHistory)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.mini)
                .onChange(of: persistLocationHistory) { _, value in
                    if value {
                        preferences.persistLocationHistory = true
                    } else if preferences.persistLocationHistory {
                        guard selectedVIN != nil else {
                            // Nothing is loaded to name, and an unnamed clear used to widen
                            // to every vehicle. Fleet-wide clearing is its own action below.
                            preferences.persistLocationHistory = false
                            setFeedback((L10n.text("New locations will no longer be stored. Existing saved locations are kept."), false))
                            return
                        }
                        // Clearing retained coordinates is destructive; keep the
                        // effective value on until the user confirms it below.
                        persistLocationHistory = true
                        showLocationClearConfirmation = true
                    }
                }
                .accessibilityLabel(L10n.text("Store precise location history"))
        }
    }

    @ViewBuilder
    private var eraseOnSignOutRow: some View {
        HStack(spacing: 8) {
            Image(systemName: "clock.arrow.2.circlepath")
                .hisType(.body)
                .foregroundStyle(.secondary)
                .frame(width: 16)
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Erase local history on sign out"))
                    .hisType(.label, weight: .medium)
                Text(L10n.text("Off by default. Signing out keeps charging, trip and health history on this Mac; turn on to remove it with the session."))
                    .hisType(.micro)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: $eraseHistoryOnSignOut)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.mini)
                .onChange(of: eraseHistoryOnSignOut) { _, value in
                    preferences.eraseHistoryOnSignOut = value
                    NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
                }
                .accessibilityLabel(L10n.text("Erase local history on sign out"))
        }
    }

    @ViewBuilder
    private var retentionRow: some View {
        HStack(spacing: 8) {
            Image(systemName: "calendar.badge.clock")
                .hisType(.body)
                .foregroundStyle(.secondary)
                .frame(width: 16)
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("High-volume sample retention"))
                    .hisType(.label, weight: .medium)
                Text(L10n.format("Keeps samples %d days and charging sessions %d days. Monthly totals stay until you erase the vehicle.",
                                 retentionDays, VehicleDatabase.sessionRetentionDays))
                    .hisType(.micro)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker("", selection: $retentionDays) {
                ForEach([30, 90, 180, 365], id: \.self) { days in
                    Text(L10n.format("%d days", days)).tag(days)
                }
            }
            .labelsHidden()
            .controlSize(.small)
            .onChange(of: retentionDays) { _, value in preferences.historySampleRetentionDays = value }
            .accessibilityLabel(L10n.text("High-volume sample retention"))
        }
    }

    /// Maintenance actions, status, exports and destructive actions. The animation applies to
    /// the whole group because `isMaintaining` flips inside Task continuations without a
    /// transaction; this binding is what crossfades the spinner row in and out.
    @ViewBuilder
    private var maintenanceSection: some View {
        VStack(spacing: 8) {
            maintenanceButtons
            maintenanceStatus
            if let onOpenHistory, state != nil {
                NavigationRow(title: L10n.text("Export from Log"), action: onOpenHistory)
            } else {
                csvExportButtons
            }
            backupAndDiagnosticButtons
            destructiveButtons
        }
        .hisAnimation(Motion.stateChange, value: isMaintaining)
    }

    @ViewBuilder
    private var maintenanceButtons: some View {
        HStack(spacing: 8) {
            Button {
                runMaintenance(.vacuum)
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: justOptimised ? "checkmark.circle.fill" : "arrow.triangle.2.circlepath")
                    Text(justOptimised ? L10n.text("Optimized!") : L10n.text("Vacuum & Checkpoint"))
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.hisSecondary(justOptimised ? HisingenTheme.semanticGood : nil))
            .controlSize(.small)
            .disabled(isMaintaining)

            Button {
                showPruneConfirmation = true
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: justPruned ? "checkmark.circle.fill" : "clock.arrow.circlepath")
                    Text(justPruned ? L10n.text("Pruned!") : L10n.text("Prune Old Samples"))
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.hisSecondary(justPruned ? HisingenTheme.semanticGood : nil))
            .controlSize(.small)
            .disabled(isMaintaining)
        }
    }

    @ViewBuilder
    private var maintenanceStatus: some View {
        if isMaintaining {
            HStack(spacing: 6) {
                ProgressView().controlSize(.small)
                Text(L10n.text("Database maintenance in progress…"))
            }
            .hisType(.caption)
            .foregroundStyle(.secondary)
            .accessibilityElement(children: .combine)
            .transition(.opacity)
        }

        if let feedback {
            Label(feedback.message, systemImage: feedback.isError ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                .hisType(.caption, weight: .medium)
                .foregroundStyle(feedback.isError ? HisingenTheme.semanticCritical : HisingenTheme.semanticGood)
                .textSelection(.enabled)
                .transition(.opacity.combined(with: .move(edge: .top)))
        }
    }

    @ViewBuilder
    private var csvExportButtons: some View {
        HStack(spacing: 8) {
            Button {
                let vin = state?.identity.vin
                exportCSV(suggestedFilename: "charging_sessions_\(vin?.prefix(8) ?? "all").csv") {
                    $0.charging.exportChargingSessionsCSV(for: vin)
                }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "square.and.arrow.up")
                    Text(L10n.text("Export Charging (CSV)"))
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)

            Button {
                let vin = state?.identity.vin
                exportCSV(suggestedFilename: "battery_health_\(vin?.prefix(8) ?? "all").csv") {
                    $0.history.exportBatteryHealthCSV(for: vin)
                }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "square.and.arrow.up")
                    Text(L10n.text("Export Health (CSV)"))
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }

        HStack(spacing: 8) {
            Button {
                guard let vin = state?.identity.vin else { return }
                exportCSV(suggestedFilename: "telemetry_\(vin.prefix(8)).csv") {
                    $0.history.exportTelemetryCSV(for: vin)
                }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "square.and.arrow.up")
                    Text(L10n.text("Export Trips (CSV)"))
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .disabled(state == nil)

            Button {
                guard let vin = state?.identity.vin else { return }
                exportCSV(suggestedFilename: "command_audit_\(vin.prefix(8)).csv") {
                    $0.history.exportCommandAuditsCSV(for: vin)
                }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "square.and.arrow.up")
                    Text(L10n.text("Export Commands (CSV)"))
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .disabled(state == nil)
        }

        Button {
            guard let vin = state?.identity.vin else { return }
            exportCSV(suggestedFilename: "air_quality_\(vin.prefix(8)).csv") {
                $0.history.exportAirQualityCSV(for: vin)
            }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "square.and.arrow.up")
                Text(L10n.text("Export Air Quality (CSV)"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
    }

    @ViewBuilder
    private var backupAndDiagnosticButtons: some View {
        Button {
            // Full local-history backup across every stored vehicle.
            // Coordinates are included only when location history is opted in,
            // mirroring the retention preference elsewhere in this pane.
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
                saveDataWithPanel(
                    suggestedFilename: "hisingen_backup_\(Int(Date().timeIntervalSince1970)).json",
                    contentType: .json,
                    data: data
                )
            }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "archivebox")
                Text(L10n.text("Export All History (JSON)"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)

        Button {
            showAPIDiagnosticInspector = true
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "waveform.path.ecg.rectangle")
                Text(L10n.text("Inspect Live API Log"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
        .help(L10n.text("Shows the in-memory redacted request log with live filters. No raw credentials, VINs, or locations are retained."))

        Button {
            onExportDiagnosticLogs?()
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "doc.badge.clock")
                Text(L10n.text("Export Diagnostic Logs"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
        .help(L10n.text("Bundles recent app log entries, refresh diagnostics, and redacted API request metadata into one file you can attach to a bug report."))
    }

    @ViewBuilder
    private var destructiveButtons: some View {
        Button(role: .destructive) {
            guard let vin = selectedVIN else { return }
            erasePreview = previewText(.vehicle(vin))
            showWipeConfirmation = true
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "trash")
                Text(L10n.text("Erase This Vehicle’s Local Data"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary(HisingenTheme.semanticCritical))
        .controlSize(.small)
        .disabled(selectedVIN == nil || isMaintaining)

        // Fleet-wide erasing is its own labelled action with its own confirmation:
        // the per-vehicle button must not be able to mean "every vehicle" by being
        // pressed while no vehicle is loaded.
        Button(role: .destructive) {
            erasePreview = previewText(.all)
            showFleetWipeConfirmation = true
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "trash.slash")
                Text(L10n.text("Erase All Local Vehicle Data"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary(HisingenTheme.semanticCritical))
        .controlSize(.small)
        .disabled(isMaintaining)

        // The location toggle's dialog can only clear the loaded vehicle, so the
        // fleet-wide clear needs an entry point of its own.
        Button(role: .destructive) {
            showFleetLocationClearConfirmation = true
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "location.slash")
                Text(L10n.text("Clear All Vehicles’ Locations"))
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.hisSecondary(HisingenTheme.semanticCritical))
        .controlSize(.small)
        .disabled(isMaintaining)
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
                    // The preference first, so the toggle's own `onChange` sees the effective value already
                    // off and does not re-open this dialog.
                    preferences.persistLocationHistory = false
                    persistLocationHistory = false
                    setFeedback((L10n.text("New locations will no longer be stored. Existing saved locations are kept."), false))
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

        /// The two maintenance buttons each keep a short-lived checkmark; matched by name
        /// rather than by equality because the destructive cases carry their target.
        var isVacuum: Bool { self == .vacuum }
        var isPrune: Bool { if case .prune = self { return true } else { return false } }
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
                if case .clearLocations = operation {
                    // The eraser turned the preference off; mirror that into the toggle above.
                    persistLocationHistory = false
                }
                await loadStats()
                NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
                withAnimation(reduceMotion ? nil : Motion.stateChange) {
                    justOptimised = operation.isVacuum
                    justPruned = operation.isPrune
                }
                Task {
                    try? await Task.sleep(for: .seconds(Motion.pulseDwell * 3))
                    withAnimation(reduceMotion ? nil : Motion.stateChange) {
                        justOptimised = false
                        justPruned = false
                    }
                }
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

    private func exportCSV(suggestedFilename: String, generate: @escaping @Sendable (VehicleDatabase) -> String) {
        let db = database
        Task { @MainActor in
            let csv = await Task.detached(priority: .userInitiated) { generate(db) }.value
            saveCSVWithPanel(suggestedFilename: suggestedFilename, csvContent: csv)
        }
    }

    private func saveCSVWithPanel(suggestedFilename: String, csvContent: String) {
        saveDataWithPanel(suggestedFilename: suggestedFilename, contentType: .commaSeparatedText,
                          data: Data(csvContent.utf8))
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
