import Foundation
import Observation
@testable import HisingenDomain

/// The routine run the app is doing, or did last. It outlives the menu bar panel, so closing the
/// panel during a run neither stops it nor loses its result.
@MainActor
@Observable
final class CommandRoutineRunner {
    static let shared = CommandRoutineRunner()

    struct Progress: Equatable {
        let routineID: UUID
        let routineName: String
        let totalSteps: Int
        var stepIndex = 0
        var isWaiting = false
    }

    private(set) var progress: Progress?
    private(set) var lastReport: CommandRoutineReport?
    @ObservationIgnored private var task: Task<CommandRoutineReport, Never>?
    @ObservationIgnored private var follow: Task<Void, Never>?

    /// Runs one routine at a time. Returns nil when another is running.
    func run(_ routine: CommandRoutine, with executor: CommandRoutineExecutor,
             confirm: @escaping (CommandRoutine) -> Bool) async -> CommandRoutineReport? {
        guard task == nil else { return nil }
        follow?.cancel()
        lastReport = nil
        progress = Progress(routineID: routine.id, routineName: routine.name, totalSteps: routine.steps.count)
        var executor = executor
        executor.progress = { [weak self] index, waiting in
            self?.progress?.stepIndex = index
            self?.progress?.isWaiting = waiting
        }
        let running = executor
        let task = Task { await running.run(routine, confirm: confirm) }
        self.task = task
        let report = await task.value
        self.task = nil
        progress = nil
        lastReport = report
        followReceipts(with: running)
        return report
    }

    func cancel() { task?.cancel() }

    func dismissReport() {
        follow?.cancel()
        lastReport = nil
    }

    /// Steps nobody waited for can still be confirmed after the run, so their rows keep up with
    /// their receipts until each one settles.
    private func followReceipts(with executor: CommandRoutineExecutor) {
        follow = Task { [weak self] in
            for _ in 0..<CommandRoutineExecutor.maximumPolls {
                guard !Task.isCancelled, let self, var report = self.lastReport else { return }
                var isOpen = false
                for index in report.steps.indices where report.steps[index].result == .sent {
                    switch report.steps[index].receiptID.flatMap(executor.receiptStatus) {
                    case .confirmed: report.steps[index].result = .observed
                    case .awaiting: isOpen = true
                    case .acknowledged, .timedOut, nil: break
                    }
                }
                if report != self.lastReport { self.lastReport = report }
                guard isOpen else { return }
                await executor.pause()
            }
        }
    }
}
