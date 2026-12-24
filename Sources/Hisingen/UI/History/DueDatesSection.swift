import SwiftUI
import UserNotifications
@testable import HisingenDomain
@testable import HisingenSupport

/// Inspection, insurance and tax dates for one car. Changing, renewing or removing a date
/// reschedules its single reminder.
struct DueDatesSection: View {
    let history: HistoryWorkspace
    let vin: String

    @Environment(\.preferencesStore) private var preferences
    @State private var dates: [DueDateKind: VehicleDueDate] = [:]
    @State private var editing: DueDateKind?
    @State private var draft = Date()
    @State private var notificationsDenied = false
    @State private var saveFailed = false

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Due dates")).hisType(.caption, weight: .semibold)
                .accessibilityAddTraits(.isHeader)
            ForEach(DueDateKind.allCases) { kind in
                row(kind)
            }
            if saveFailed {
                Text(L10n.text("The entry could not be saved."))
                    .hisType(.micro).foregroundStyle(HisingenTheme.semanticWarning)
            }
            Text(notificationsDenied
                 ? L10n.text("Notifications are off for Hisingen in System Settings, so no reminder will appear.")
                 : L10n.text("One reminder per date, two weeks ahead, while Hisingen notifications are on."))
                .hisType(.micro).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .task(id: vin) { await reload() }
    }

    private func row(_ kind: DueDateKind) -> some View {
        HStack(spacing: 8) {
            Text(kind.title).hisType(.caption)
            Spacer(minLength: 6)
            if let due = dates[kind] {
                let days = due.daysLeft()
                Text(Format.shortDate(date: due.dueDate) + " · "
                     + (days < 0 ? L10n.text("Overdue") : L10n.format("%d days", days)))
                    .hisType(.micro)
                    .foregroundStyle(days < 0 ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
                    .monospacedDigit()
                Menu {
                    Button(L10n.text("Change date")) { edit(kind) }
                    Button(L10n.text("Renew for one year")) { save(due.renewed()) }
                    Button(L10n.text("Remove date"), role: .destructive) { remove(kind) }
                } label: {
                    Image(systemName: "ellipsis.circle")
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .accessibilityLabel(L10n.format("Actions for %@", kind.title))
            } else {
                Button(L10n.text("Set date")) { edit(kind) }
                    .buttonStyle(.pressable)
                    .hisType(.micro)
                    .accessibilityLabel(L10n.format("Set date for %@", kind.title))
            }
        }
        .popover(isPresented: Binding(get: { editing == kind }, set: { if !$0 { editing = nil } })) {
            VStack(alignment: .leading, spacing: 10) {
                DatePicker(kind.title, selection: $draft, displayedComponents: .date)
                HStack {
                    Spacer()
                    Button(L10n.text("Cancel"), role: .cancel) { editing = nil }
                    Button(L10n.text("Save")) {
                        save(VehicleDueDate(vin: vin, kind: kind, dueDate: draft))
                        editing = nil
                    }
                    .keyboardShortcut(.defaultAction)
                }
            }
            .padding(12)
            .frame(width: 260)
        }
    }

    private func edit(_ kind: DueDateKind) {
        draft = dates[kind]?.dueDate ?? Date()
        editing = kind
    }

    private func save(_ due: VehicleDueDate) {
        saveFailed = !history.database.saveDueDate(due)
        changed()
    }

    private func remove(_ kind: DueDateKind) {
        saveFailed = !history.database.deleteDueDate(vin: vin, kind: kind)
        changed()
    }

    private func changed() {
        Task { @MainActor in
            await DueDateReminders.syncStored(database: history.database, preferences: preferences)
            await reload()
        }
    }

    private func reload() async {
        dates = Dictionary(history.database.dueDates(for: vin).map { ($0.kind, $0) },
                           uniquingKeysWith: { _, last in last })
        guard Bundle.main.bundleURL.pathExtension == "app" else { return }
        let settings = await UNUserNotificationCenter.current().notificationSettings()
        notificationsDenied = settings.authorizationStatus == .denied
    }
}
