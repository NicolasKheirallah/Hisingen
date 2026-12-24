import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Always-running scheduler for the reader's saved actions.
///
/// Instead of polling, it looks at the saved schedules, arms one one-shot tick for the next
/// moment an action is due, and re-arms after it fires. `AsyncTimerLoop` runs on the continuous
/// clock, so the tick still lands after a wake from sleep; the schedule's own catch-up window
/// then decides whether that late tick is the same occurrence or a skipped one.
///
/// The command goes through `AutomationCommandDispatcher`, so a schedule shares the queue and the
/// per-command cooldown with every other unattended path. Nothing here holds a provider session
/// or reaches macOS for a permission: it only decides *when*.
@MainActor
final class ScheduledCommandController {
    private let logger = AppLog.logger("automation")
    private let preferences: PreferencesStore
    private let send: @MainActor (RemoteCommand, String?) async -> AutomationSendResult
    /// Runs a saved routine for a schedule that names one.
    private let runRoutine: @MainActor (UUID, String?) async -> AutomationSendResult
    /// Whether a rule for this car, due at the first date, is skipped at the second.
    private let isPaused: @MainActor (String?, Date, Date) -> Bool
    private let now: @Sendable () -> Date
    private let calendar: Calendar
    private let perform: @MainActor (RuleEffect, UUID, String) async -> Void
    private let scheduler: AsyncTimerLoop
    private var evaluationInProgress = false
    /// Failed sends of the occurrence in flight, per schedule. Dropped on success, when the limit
    /// ends the retries, and as soon as the schedule is no longer due.
    private struct FailedSends {
        var occurrence: String
        var count: Int
    }
    private var failedSends: [UUID: FailedSends] = [:]
    /// The schedules as they were at the last reload, to tell an edit from a wake; nil before the first.
    private var known: [UUID: ScheduledCommand]?

    /// How long to wait before trying a deferred or failed occurrence again.
    static let retryInterval: TimeInterval = 60

    /// How many failed sends of one occurrence end its retries.
    static let maxFailedSends = 3

    /// Never sleep longer than this, so a missed wake notification still gets caught up within
    /// a few hours.
    static let maxIdleInterval: TimeInterval = 6 * 3_600

    init(preferences: PreferencesStore,
         send: @escaping @MainActor (RemoteCommand, String?) async -> AutomationSendResult,
         runRoutine: @escaping @MainActor (UUID, String?) async -> AutomationSendResult = { _, _ in
             .failed(reason: L10n.text("The routine no longer exists."))
         },
         isPaused: @escaping @MainActor (String?, Date, Date) -> Bool = { _, _, _ in false },
         now: @escaping @Sendable () -> Date = { Date() },
         calendar: Calendar = .current,
         perform: @escaping @MainActor (RuleEffect, UUID, String) async -> Void = { _, _, _ in },
         wait: @escaping AsyncTimerLoop.Wait = AsyncTimerLoop.realWait) {
        self.preferences = preferences
        self.send = send
        self.runRoutine = runRoutine
        self.isPaused = isPaused
        self.perform = perform
        self.now = now
        self.calendar = calendar
        self.scheduler = AsyncTimerLoop(wait: wait)
    }

    convenience init(preferences: PreferencesStore,
                     send: @escaping @MainActor (RemoteCommand) async -> AutomationSendResult,
                     now: @escaping @Sendable () -> Date = { Date() },
                     calendar: Calendar = .current,
         perform: @escaping @MainActor (RuleEffect, UUID, String) async -> Void = { _, _, _ in },
                     wait: @escaping AsyncTimerLoop.Wait = AsyncTimerLoop.realWait) {
        self.init(
            preferences: preferences,
            send: { command, _ in await send(command) },
            now: now,
            calendar: calendar,
            wait: wait
        )
    }

    var isArmed: Bool { scheduler.isArmed }

    func start() {
        reload()
    }

    /// Takes the saved schedules as they are, so the first edit counts as one even when nothing was
    /// started at launch, as in demo mode.
    func rememberSchedules() {
        known = Dictionary(preferences.scheduledCommands.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
    }

    func stop() {
        scheduler.cancel()
    }

    /// Re-reads the schedules. Called at launch and whenever the reader edits one.
    func reload() {
        scheduler.cancel()
        skipMomentsBeforeEdits()
        guard !preferences.scheduledCommands.isEmpty else { return }
        Task { @MainActor [weak self] in
            await self?.evaluate()
        }
    }

    /// The catch-up window is for a Mac that woke late. A schedule that was just added, switched on
    /// or moved starts with its next moment, so that setting it never acts on the car there and then.
    private func skipMomentsBeforeEdits() {
        let schedules = preferences.scheduledCommands
        defer { rememberSchedules() }
        guard let known else { return }
        let moment = now()
        for schedule in schedules {
            if let before = known[schedule.id], before.isEnabled == schedule.isEnabled, before.hour == schedule.hour,
               before.minute == schedule.minute, before.weekdays == schedule.weekdays { continue }
            guard let past = schedule.mostRecentFireDate(atOrBefore: moment, calendar: calendar) else { continue }
            preferences.setScheduledCommandFiredOccurrence(
                ScheduledCommand.occurrenceKey(id: schedule.id, fireDate: past, calendar: calendar), for: schedule.id)
        }
    }

    /// Lets an occurrence be tried again, unless the schedule was edited while it was being sent.
    private func reopen(_ key: String, for id: UUID) {
        guard preferences.scheduledCommandFiredOccurrence(for: id) == key else { return }
        preferences.setScheduledCommandFiredOccurrence(nil, for: id)
    }

    /// The next moment an action is due, for the settings card's "next" line.
    func nextFire(now: Date? = nil) -> (schedule: ScheduledCommand, date: Date)? {
        let reference = now ?? self.now()
        return preferences.scheduledCommands
            .filter { $0.isEnabled && ($0.routineID != nil || AutomationCommandPolicy.allows($0.command)) }
            .compactMap { schedule in
                schedule.nextFireDate(after: reference, calendar: calendar)
                    .map { (schedule: schedule, date: $0) }
            }
            .min { $0.date < $1.date }
    }

    func evaluate(now reference: Date? = nil) async {
        guard !evaluationInProgress else { return }
        evaluationInProgress = true

        let moment = reference ?? now()
        let schedules = preferences.scheduledCommands
        preferences.pruneScheduledCommandFiredOccurrences(keeping: Set(schedules.map(\.id)))
        failedSends = failedSends.filter { id, _ in schedules.contains { $0.id == id } }

        var retryNeeded = false
        var routines: [(schedule: ScheduledCommand, routineID: UUID, occurrence: String)] = []
        for schedule in schedules {
            guard let fireDate = schedule.isDue(now: moment, calendar: calendar) else {
                failedSends[schedule.id] = nil
                continue
            }
            let key = ScheduledCommand.occurrenceKey(id: schedule.id, fireDate: fireDate, calendar: calendar)
            guard preferences.scheduledCommandFiredOccurrence(for: schedule.id) != key else { continue }
            // The ledger is written before the send: a provider that answers slowly must not let
            // the next tick send the same occurrence again.
            preferences.setScheduledCommandFiredOccurrence(key, for: schedule.id)
            if isPaused(schedule.targetVIN, fireDate, moment) {
                failedSends[schedule.id] = nil
                logger.info("Scheduled command skipped by a pause")
                continue
            }
            logger.info("Scheduled command \(schedule.command.identifier, privacy: .public) firing")
            if let effect = preferences.ruleEffect(for: schedule.id) {
                await perform(effect, schedule.id, schedule.timeText())
                continue
            }
            if let routineID = schedule.routineID {
                routines.append((schedule, routineID, key))
                continue
            }
            switch await send(schedule.command, schedule.targetVIN) {
            case .deferred:
                // Nothing reached the car, so the occurrence goes back in the ledger and a short
                // timer tries it again for as long as the catch-up window lasts.
                reopen(key, for: schedule.id)
                retryNeeded = true
            case .failed, .uncertain:
                // A failure includes a request lost to the network, which the car may still have
                // acted on. Only a command that is safe to repeat is retried, a few times, before
                // the occurrence is given up.
                let earlier = failedSends[schedule.id]?.occurrence == key ? (failedSends[schedule.id]?.count ?? 0) : 0
                let failures = earlier + 1
                if failures < Self.maxFailedSends, AutomationCommandPolicy.isSafeToRepeat(schedule.command) {
                    failedSends[schedule.id] = FailedSends(occurrence: key, count: failures)
                    reopen(key, for: schedule.id)
                    retryNeeded = true
                } else {
                    failedSends[schedule.id] = nil
                }
            case .sent:
                failedSends[schedule.id] = nil
            case .alreadyQueued, .coolingDown:
                break
            }
        }
        scheduleNext(after: max(moment, now()), retrying: retryNeeded)
        // A routine can wait minutes for the car to confirm a step, so single commands go first
        // and later schedules may be evaluated while it runs. The ledger already holds these
        // occurrences.
        evaluationInProgress = false
        for (schedule, routineID, occurrence) in routines {
            guard case .deferred = await runRoutine(routineID, schedule.targetVIN),
                  preferences.scheduledCommandFiredOccurrence(for: schedule.id) == occurrence else { continue }
            preferences.setScheduledCommandFiredOccurrence(nil, for: schedule.id)
            scheduleNext(after: max(moment, now()), retrying: true)
        }
    }

    /// Arms a single tick for the next due moment (or the idle ceiling when nothing is scheduled).
    /// After a deferral or a failure the tick comes sooner, so the catch-up window is used.
    private func scheduleNext(after moment: Date, retrying: Bool) {
        scheduler.cancel()
        let fallback = moment.addingTimeInterval(Self.maxIdleInterval)
        let next = nextFire(now: moment)?.date
        var target = min(max(next ?? fallback, moment.addingTimeInterval(1)), fallback)
        if retrying {
            target = min(target, moment.addingTimeInterval(Self.retryInterval))
        }
        scheduler.scheduleOnce(after: max(1, target.timeIntervalSince(moment))) { [weak self] in
            await self?.evaluate()
        }
    }
}
