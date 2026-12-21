import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The paired Easee charger's night schedule, read from the charger's own schedule state.
@MainActor
struct EaseeScheduleRow: View {
    @ObservedObject var model: HomeChargingModel
    @State private var schedule: EaseeNightSchedule?
    @State private var loaded = false
    @State private var failure: String?
    @State private var revision = 0
    @State private var editing = false

    var body: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                Text(L10n.text("Charger Schedule")).hisType(.subhead)
                Text(L10n.format("%@ · %@", "Easee", status))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            Button(schedule == nil ? L10n.text("Set") : L10n.text("Edit")) { editing = true }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(!loaded || model.link != .live)
                .accessibilityLabel((schedule == nil ? L10n.text("Set") : L10n.text("Edit")) + " " + L10n.text("Charger Schedule"))
        }
        .padding(.vertical, 10)
        .task(id: "\(model.pairing?.chargerID ?? "")|\(model.link)|\(revision)") { await read() }
        .sheet(isPresented: $editing, onDismiss: { revision &+= 1 }) {
            EaseeScheduleSheet(model: model, current: schedule)
        }
    }

    private var status: String {
        if model.link != .live { return L10n.text("Charger is offline") }
        if let failure { return failure }
        guard loaded else { return L10n.text("Reading charger schedule…") }
        guard let schedule else { return L10n.text("No schedules configured.") }
        return L10n.format("%@ · %@", Self.range(schedule), schedule.enabled ? L10n.text("On") : L10n.text("Off"))
    }

    static func range(_ schedule: EaseeNightSchedule) -> String {
        L10n.format("%@–%@", Format.clockTime(hour: schedule.startMinute / 60, minute: schedule.startMinute % 60),
                    Format.clockTime(hour: schedule.stopMinute / 60, minute: schedule.stopMinute % 60))
    }

    private func read() async {
        loaded = false
        failure = nil
        guard model.link == .live else { return }
        do {
            let result = try await model.readEaseeNightSchedule()
            guard !Task.isCancelled else { return }
            schedule = result
            loaded = true
        } catch {
            guard !Task.isCancelled else { return }
            failure = error.localizedDescription
        }
    }
}

@MainActor
private struct EaseeScheduleSheet: View {
    @ObservedObject var model: HomeChargingModel
    let current: EaseeNightSchedule?
    @Environment(\.dismiss) private var dismiss
    @State private var start: Date
    @State private var end: Date
    @State private var amps: Int
    @State private var busy = false
    @State private var failure: String?

    init(model: HomeChargingModel, current: EaseeNightSchedule?) {
        self.model = model
        self.current = current
        _start = State(initialValue: Self.date(current?.startMinute ?? 23 * 60))
        _end = State(initialValue: Self.date(current?.stopMinute ?? 6 * 60))
        _amps = State(initialValue: current?.maximumAmps ?? 16)
    }

    private var edited: EaseeNightSchedule {
        EaseeNightSchedule(startMinute: Self.minute(start), stopMinute: Self.minute(end), maximumAmps: amps,
                           timeZone: current?.timeZone ?? model.pairing?.timeZone ?? .current)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Charge every night"))
                .hisType(.displaySmall, weight: HisingenTheme.headingWeight)
                .accessibilityAddTraits(.isHeader)
            Text(L10n.text("Easee keeps these hours on the charger, so they work while this Mac is asleep. The car charges only between them until you turn the schedule off."))
                .hisType(.body)
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
            PanelRule()
            DatePicker(L10n.text("Start"), selection: $start, displayedComponents: .hourAndMinute)
            DatePicker(L10n.text("End"), selection: $end, displayedComponents: .hourAndMinute)
            Stepper(value: $amps, in: EaseeNightSchedule.currentRange) {
                KVRow(L10n.text("Highest current"), Format.amps(amps))
            }
            Text(edited.timeZone.identifier).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
            if let failure {
                Text(failure)
                    .hisType(.body)
                    .foregroundStyle(HisingenTheme.semanticCritical)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Button(L10n.text("Cancel")) { dismiss() }
                    .buttonStyle(.hisSecondary)
                    .keyboardShortcut(.cancelAction)
                Spacer(minLength: 8)
                if busy { ProgressView().controlSize(.small).accessibilityLabel(L10n.text("Save")) }
                if current?.enabled == true {
                    Button(L10n.text("Turn Off")) { submit(nil) }
                        .buttonStyle(.hisSecondary)
                        .disabled(model.link != .live)
                }
                Button(L10n.text("Save")) { submit(edited) }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(model.link != .live || !edited.isValid || edited == current)
            }
        }
        .environment(\.timeZone, .gmt)
        .foregroundStyle(HisingenTheme.ink)
        .disabled(busy)
        .interactiveDismissDisabled(busy)
        .padding(16)
        .frame(width: 400, alignment: .leading)
        .background(HisingenTheme.canvas)
    }

    private func submit(_ schedule: EaseeNightSchedule?) {
        guard !busy else { return }
        busy = true
        failure = nil
        Task {
            defer { busy = false }
            do {
                try await model.saveEaseeNightSchedule(schedule, expected: current)
                dismiss()
            } catch {
                failure = error.localizedDescription
            }
        }
    }

    /// Clock times only; the sheet draws them in GMT so no time-zone shift can creep in.
    private static func date(_ minute: Int) -> Date { Date(timeIntervalSinceReferenceDate: Double(minute * 60)) }

    private static func minute(_ date: Date) -> Int {
        Int((date.timeIntervalSinceReferenceDate / 60).rounded(.down)) % 1_440
    }
}
