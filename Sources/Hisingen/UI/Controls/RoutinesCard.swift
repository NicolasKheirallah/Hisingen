import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Saved sequences of commands, run against the selected vehicle. Each step goes through the same
/// dispatch as the cards above, so the gate and authorization apply to every step, not only the
/// start.
@MainActor
struct RoutinesCard: View {
    @Environment(\.preferencesStore) private var preferences
    let state: VehicleState
    let gate: ControlsCommandGate
    /// A routine waits for a running command to finish. Its first step would otherwise be refused.
    let isBusy: Bool

    @State private var routines: [CommandRoutine] = []
    @State private var showEditor = false
    @State private var editingRoutine: CommandRoutine?
    @State private var runner = CommandRoutineRunner.shared

    /// Commands the vehicle supports right now. Busy is ignored, since a routine is started only
    /// when nothing else is running.
    private var stepChoices: [RemoteCommand] {
        CommandRoutine.stepChoices(engineRuntimeMinutes: preferences.remoteEngineRuntimeMinutes).filter { command in
            switch gate.availability(command, ignoreBusy: true) {
            case .available, .unavailableUntilRefresh: return true
            default: return false
            }
        }
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    Text(L10n.text("Routines"))
                        .hisType(.heading, weight: .semibold)
                    Spacer()
                    Button(L10n.text("New Routine")) {
                        editingRoutine = nil
                        showEditor = true
                    }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .disabled(stepChoices.isEmpty)
                }

                if routines.isEmpty {
                    Text(L10n.text("Save a sequence of commands to send in order, such as starting climate, setting a charge target and locking."))
                        .hisType(.label)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                } else {
                    ForEach(routines) { routine in
                        routineRow(routine)
                    }
                }

                if let progress = runner.progress {
                    progressRow(progress)
                } else if let report = runner.lastReport,
                          report.vin.normalizedVIN == state.identity.vin.normalizedVIN {
                    RoutineReportView(report: report, isBusy: isBusy, onRunSelected: run)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(14)
        }
        .onAppear { routines = preferences.commandRoutines }
        .sheet(isPresented: $showEditor) {
            RoutineEditorSheet(
                initial: editingRoutine,
                choices: stepChoices,
                brand: gate.brand,
                onSave: save,
                onDelete: delete
            )
        }
    }

    private func routineRow(_ routine: CommandRoutine) -> some View {
        let running = runner.progress?.routineID == routine.id
        return HStack(alignment: .center, spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text(routine.name)
                    .hisType(.label, weight: .semibold)
                Text(routine.steps.map(\.title).joined(separator: ", "))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 6)
            Button {
                editingRoutine = routine
                showEditor = true
            } label: {
                Image(systemName: "pencil")
                    .hisType(.label)
            }
            .buttonStyle(.pressable)
            .accessibilityLabel(L10n.text("Edit routine"))

            Button {
                run(routine)
            } label: {
                if running {
                    ProgressView().controlSize(.small)
                } else {
                    Text(L10n.text("Run"))
                }
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .frame(minWidth: 44)
            .disabled(isBusy || runner.progress != nil)
            .help(isBusy ? L10n.text("Another remote command is still running.") : "")
        }
    }

    private func progressRow(_ progress: CommandRoutineRunner.Progress) -> some View {
        HStack(spacing: 8) {
            Text(L10n.format(progress.isWaiting ? "%@: waiting for the car to confirm step %d of %d."
                                                : "%@: sending step %d of %d.",
                             progress.routineName, progress.stepIndex + 1, progress.totalSteps))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 6)
            Button(L10n.text("Stop")) { runner.cancel() }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(L10n.text("Stops before the next step. Steps already sent are not undone."))
        }
    }

    private func run(_ routine: CommandRoutine) {
        let vin = state.identity.vin
        Task { await AutomationHandoff.context?.runRoutine(routine, targetVIN: vin, confirm: Self.confirmStart) }
    }

    /// Lists every step, not only the ones that need approval, so the reader sees the whole run
    /// before anything is sent. Each approval-requiring step still asks again on its own turn.
    private static func confirmStart(_ routine: CommandRoutine) -> Bool {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = L10n.format("Run %@?", routine.name)
        let steps = routine.steps.enumerated()
            .map { "\($0.offset + 1). \($0.element.title)" }
            .joined(separator: "\n")
        alert.informativeText = L10n.text("These steps are sent to the vehicle in order:") + "\n"
            + steps + "\n\n"
            + L10n.text("A step that unlocks the car, opens windows or the tailgate, or starts the engine asks for approval when its turn comes.")
        alert.addButton(withTitle: L10n.text("Run Routine"))
        alert.addButton(withTitle: L10n.text("Cancel"))
        return alert.runModal() == .alertFirstButtonReturn
    }

    private func save(_ routine: CommandRoutine) {
        if let index = routines.firstIndex(where: { $0.id == routine.id }) {
            routines[index] = routine
        } else {
            routines.append(routine)
        }
        preferences.commandRoutines = routines
    }

    private func delete(_ routine: CommandRoutine) {
        routines.removeAll { $0.id == routine.id }
        preferences.commandRoutines = routines
    }
}

/// Name and ordered steps for one routine. Steps are picked from what the vehicle supports, and
/// reordered with the buttons beside each row.
@MainActor
struct RoutineEditorSheet: View {
    let initial: CommandRoutine?
    let choices: [RemoteCommand]
    let brand: VehicleBrand
    let onSave: (CommandRoutine) -> Void
    let onDelete: (CommandRoutine) -> Void

    /// The wait belongs to its step, so it follows the step when the order changes.
    private struct DraftStep {
        let command: RemoteCommand
        var waits = false
    }

    @Environment(\.dismiss) private var dismiss
    @State private var name: String
    @State private var steps: [DraftStep]

    init(initial: CommandRoutine?, choices: [RemoteCommand], brand: VehicleBrand,
         onSave: @escaping (CommandRoutine) -> Void,
         onDelete: @escaping (CommandRoutine) -> Void) {
        self.initial = initial
        self.choices = choices
        self.brand = brand
        self.onSave = onSave
        self.onDelete = onDelete
        _name = State(initialValue: initial?.name ?? "")
        _steps = State(initialValue: (initial?.steps ?? []).enumerated().map { index, command in
            DraftStep(command: command, waits: initial?.confirmedSteps.contains(index) == true)
        })
    }

    private var trimmedName: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }
    private var canSave: Bool { !trimmedName.isEmpty && !steps.isEmpty }

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider().opacity(HisingenTheme.dividerOpacity)

            ScrollView(.vertical, showsIndicators: false) {
                VStack(alignment: .leading, spacing: 14) {
                    VStack(alignment: .leading, spacing: 6) {
                        Text(L10n.text("Name"))
                            .hisType(.label, weight: .semibold)
                            .foregroundStyle(.secondary)
                        HisTextField(L10n.text("Leave work"), text: $name)
                    }

                    VStack(alignment: .leading, spacing: 6) {
                        Text(L10n.text("Steps"))
                            .hisType(.label, weight: .semibold)
                            .foregroundStyle(.secondary)
                        if steps.isEmpty {
                            Text(L10n.text("No steps yet. Add a step to send it in order."))
                                .hisType(.label)
                                .foregroundStyle(.secondary)
                        } else {
                            ForEach(Array(steps.enumerated()), id: \.offset) { index, step in
                                stepRow(index: index, step: step)
                            }
                        }
                        addStepMenu
                    }
                }
                .padding(16)
            }

            Divider().opacity(HisingenTheme.dividerOpacity)
            footerButtons
        }
        .frame(width: 380)
        .frame(minHeight: 420, maxHeight: 520)
        .background(HisingenTheme.canvas)
    }

    private var header: some View {
        HStack {
            Image(systemName: "list.number")
                .foregroundStyle(HisingenTheme.accent)
                .hisType(.title)
            Text(initial == nil ? L10n.text("New Routine") : L10n.text("Edit Routine"))
                .hisType(.subhead, weight: .bold)
            Spacer()
            Button {
                dismiss()
            } label: {
                Image(systemName: "xmark.circle.fill")
                    .hisType(.subhead)
                    .foregroundStyle(.secondary)
            }
            .buttonStyle(.pressable)
            .accessibilityLabel(L10n.text("Close"))
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    private func stepRow(index: Int, step: DraftStep) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                Text("\(index + 1).")
                    .hisType(.label, weight: .semibold)
                    .foregroundStyle(.secondary)
                    .frame(width: 22, alignment: .leading)
                Text(step.command.title)
                    .hisType(.label)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 4)
                Button {
                    steps.swapAt(index, index - 1)
                } label: {
                    Image(systemName: "chevron.up").hisType(.label)
                }
                .buttonStyle(.pressable)
                .disabled(index == 0)
                .accessibilityLabel(L10n.text("Move step up"))

                Button {
                    steps.swapAt(index, index + 1)
                } label: {
                    Image(systemName: "chevron.down").hisType(.label)
                }
                .buttonStyle(.pressable)
                .disabled(index == steps.count - 1)
                .accessibilityLabel(L10n.text("Move step down"))

                Button {
                    steps.remove(at: index)
                } label: {
                    Image(systemName: "minus.circle").hisType(.label)
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(L10n.text("Remove step"))
            }
            if index < steps.count - 1 { waitRow(index: index, step: step) }
        }
    }

    /// A wait on something the car never reports could only time out, so it is not offered. One
    /// that is already saved stays visible, so it can be turned off.
    @ViewBuilder
    private func waitRow(index: Int, step: DraftStep) -> some View {
        let observable = step.command.isObservable(on: brand)
        if observable || step.waits {
            Toggle(L10n.text("Wait for the car to confirm"), isOn: Binding(
                get: { steps.indices.contains(index) && steps[index].waits },
                set: { if steps.indices.contains(index) { steps[index].waits = $0 } }))
                .toggleStyle(.checkbox)
                .hisType(.caption)
                .padding(.leading, 30)
                .accessibilityLabel(L10n.format("Wait for the car to confirm %@", step.command.title))
        }
        if !observable {
            Text(L10n.text("This car does not report the result of this step."))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .padding(.leading, 30)
        }
    }

    private var addStepMenu: some View {
        Menu {
            ForEach(choices, id: \.identifier) { choice in
                Button(choice.title) { steps.append(DraftStep(command: choice)) }
            }
        } label: {
            Label(L10n.text("Add Step"), systemImage: "plus")
                .hisType(.label, weight: .medium)
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .disabled(choices.isEmpty)
    }

    private var footerButtons: some View {
        HStack {
            if let initial {
                Button(L10n.text("Delete Routine"), role: .destructive) {
                    onDelete(initial)
                    dismiss()
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
            Spacer()
            Button(L10n.text("Cancel")) {
                dismiss()
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .keyboardShortcut(.cancelAction)

            Button(L10n.text("Save Routine")) {
                onSave(CommandRoutine(
                    id: initial?.id ?? UUID(), name: trimmedName, steps: steps.map(\.command),
                    confirmedSteps: Set(steps.indices.dropLast().filter { steps[$0].waits })))
                dismiss()
            }
            .buttonStyle(.hisProminent(HisingenTheme.accent))
            .controlSize(.small)
            .keyboardShortcut(.defaultAction)
            .disabled(!canSave)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }
}
