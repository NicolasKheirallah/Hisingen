import EventKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct CalendarPreconditioningSettingsCard: View {
    let binder: PreferenceBinder
    let fleet: FleetSnapshot

    /// One long-lived store for the whole card (EventKit prefers this over ad-hoc instances).
    @State private var eventStore = EKEventStore()
    @State private var calendars: [EKCalendar] = []
    @State private var permissionDenied = false
    @State private var requestingAccess = false
    @State private var nextPreview: (title: String, eventStart: Date, fireAt: Date)?
    @State private var previewTask: Task<Void, Never>?

    private var preferences: PreferencesStore { binder.preferences }

    private var targetVIN: String? {
        AutomationCommandPolicy.targetVIN(preferences.calendarPreconditioningTargetVIN, knownVINs: fleet.vehicles)
    }

    private var enabledBinding: Binding<Bool> {
        Binding(
            get: { preferences.calendarPreconditioningEnabled },
            set: { enabled in
                if enabled { Task { await enable() } }
                else {
                    preferences.calendarPreconditioningEnabled = false
                    binder.notify(.automation)
                    binder.bump()
                }
            }
        )
    }

    var body: some View {
        SettingsCard(L10n.text("Calendar Preconditioning"), note: L10n.text("Only timed events count, and only in the calendars you choose.")) {
            SettingsToggleRow(
                L10n.text("Start climate before calendar events"),
                detail: preferences.requireBiometricsForRemoteControls
                    ? L10n.text("Because you require device-owner authentication for remote controls, calendar-triggered climate starts run without that prompt, because nobody is present to answer it when they fire.")
                    : nil,
                isOn: enabledBinding
            ) {
                if requestingAccess { ProgressView().controlSize(.small).transition(.opacity) }
            }
            if permissionDenied {
                SettingsNotice(symbol: "lock", title: L10n.text("Calendar access is denied. Allow Hisingen in System Settings → Privacy & Security → Calendars."),
                               tint: HisingenTheme.semanticWarning)
                    .padding(.vertical, 6)
                    .transition(.opacity)
            }
            if preferences.calendarPreconditioningEnabled, CalendarPreconditioningController.hasCalendarAccess {
                Group {
                    AutomationVehiclePicker(
                        fleet: fleet,
                        targetVIN: Binding(
                            get: { preferences.calendarPreconditioningTargetVIN },
                            set: { vin in
                                preferences.calendarPreconditioningTargetVIN = vin
                                binder.notify(.automation)
                                binder.bump()
                            }))
                    SettingsPickerRow(L10n.text("Lead Time"), detail: previewText, isDependent: true, selection: Binding(
                        get: { preferences.calendarPreconditioningLeadTimeMinutes },
                        set: { value in
                            preferences.calendarPreconditioningLeadTimeMinutes = value
                            binder.notify(.automation)
                            binder.bump()
                            refreshPreview()
                        }), options: [5, 10, 15, 20, 30, 45, 60]) { L10n.format("%d minutes", $0) }
                    SettingsGroupHeading(L10n.text("Selected calendars"))
                    if calendars.isEmpty {
                        SettingsNote(L10n.text("No event calendars are available."))
                    }
                    ForEach(calendars, id: \.calendarIdentifier) { calendar in
                        SettingsToggleRow(calendar.title, detail: calendar.source.title,
                                          isOn: calendarBinding(calendar.calendarIdentifier)) {
                            Rectangle().fill(Color(nsColor: calendar.color))
                                .frame(width: 8, height: 8)
                                .accessibilityHidden(true)
                        }
                    }
                }
                .transition(.hisDrop)
            }
        }
        // State writers here run from Task continuations and EventKit callbacks
        // outside any transaction; these bindings power their reveals.
        .hisAnimation(Motion.stateChange, value: requestingAccess)
        .hisAnimation(Motion.stateChange, value: permissionDenied)
        .hisAnimation(Motion.stateChange, value: nextPreview?.fireAt)
        .hisAnimation(Motion.cardChange, value: preferences.calendarPreconditioningEnabled)
        .task { loadCalendars(); refreshPreview() }
        .onChange(of: targetVIN) { _, _ in refreshPreview() }
    }

    private var previewText: String? {
        guard targetVIN != nil, let nextPreview else { return nil }
        return L10n.format("Next: %@ at %@, climate starts %@", nextPreview.title,
                           Format.shortTime(date: nextPreview.eventStart), Format.shortTime(date: nextPreview.fireAt))
    }

    private func calendarBinding(_ identifier: String) -> Binding<Bool> {
        Binding(
            get: { preferences.calendarPreconditioningCalendarIDs.contains(identifier) },
            set: { selected in
                var ids = preferences.calendarPreconditioningCalendarIDs
                if selected { ids.insert(identifier) } else { ids.remove(identifier) }
                preferences.calendarPreconditioningCalendarIDs = ids
                binder.notify(.automation)
                binder.bump()
                refreshPreview()
            }
        )
    }

    private func enable() async {
        requestingAccess = true
        defer { requestingAccess = false }
        let granted: Bool
        do { granted = try await eventStore.requestFullAccessToEvents() }
        catch { granted = false }
        withAnimation(Motion.resolveCrossfade(Motion.stateChange)) {
            permissionDenied = !granted
        }
        guard granted else {
            preferences.calendarPreconditioningEnabled = false
            binder.bump()
            return
        }
        // The section's insert is driven by bump(); keeping it in the transaction
        // (notify stays out – the app-level refresh must not inherit this motion)
        // is what makes the calendar UI ease in after the grant.
        withAnimation(Motion.resolve(Motion.cardChange)) {
            calendars = eventStore.calendars(for: .event).sorted { $0.title < $1.title }
            if preferences.calendarPreconditioningCalendarIDs.isEmpty,
               let defaultCalendar = eventStore.defaultCalendarForNewEvents {
                preferences.calendarPreconditioningCalendarIDs = [defaultCalendar.calendarIdentifier]
            }
            preferences.calendarPreconditioningEnabled = true
            binder.bump()
        }
        binder.notify(.automation)
        refreshPreview()
    }

    private func loadCalendars() {
        permissionDenied = EKEventStore.authorizationStatus(for: .event) == .denied
        guard CalendarPreconditioningController.hasCalendarAccess else { return }
        calendars = eventStore.calendars(for: .event).sorted { $0.title < $1.title }
    }

    /// The blocking EventKit fetch must not run on the main thread. `nextTrigger` cannot
    /// simply be detached (the controller is MainActor-isolated, so the call would hop
    /// straight back to main), so the Sendable inputs are snapshotted here and the fetch is
    /// mirrored off-main. EKEventStore is documented thread-safe for reads, hence the
    /// `nonisolated(unsafe)` hand-off. Cancelling the previous task debounces the
    /// per-toggle refreshes.
    private func refreshPreview() {
        previewTask?.cancel()
        guard preferences.calendarPreconditioningEnabled, targetVIN != nil else {
            nextPreview = nil
            return
        }
        let hasAccess = CalendarPreconditioningController.hasCalendarAccess
        let calendarIDs = preferences.calendarPreconditioningCalendarIDs
        let lead = TimeInterval(preferences.calendarPreconditioningLeadTimeMinutes * 60)
        let fired = Set(preferences.calendarPreconditioningFiredOccurrences.keys)
        let fallbackTitle = L10n.text("Calendar event")
        nonisolated(unsafe) let store = eventStore
        previewTask = Task {
            let next = await Task.detached(priority: .userInitiated) { () -> (String, Date, Date)? in
                guard hasAccess, !calendarIDs.isEmpty else { return nil }
                let now = Date()
                let calendars = store.calendars(for: .event).filter {
                    calendarIDs.contains($0.calendarIdentifier)
                }
                guard !calendars.isEmpty else { return nil }
                // Matches CalendarPreconditioningController's private 72 h lookahead window.
                let lookahead = TimeInterval(3 * 24 * 3_600)
                let predicate = store.predicateForEvents(
                    withStart: now, end: now.addingTimeInterval(lookahead), calendars: calendars)
                return store.events(matching: predicate)
                    .filter { !$0.isAllDay && $0.startDate > now }
                    .compactMap { event -> (String, Date, Date)? in
                        let key = "\(event.calendarItemIdentifier)|\(Int(event.startDate.timeIntervalSince1970))"
                        guard !fired.contains(key) else { return nil }
                        let fireAt = max(event.startDate.addingTimeInterval(-lead), now)
                        return (event.title ?? fallbackTitle, event.startDate, fireAt)
                    }
                    .min { $0.1 < $1.1 }
            }.value
            guard !Task.isCancelled else { return }
            nextPreview = next
        }
    }
}
