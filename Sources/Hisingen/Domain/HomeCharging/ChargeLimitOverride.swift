import Foundation

/// A charge limit the planner changes for a while: for one trip, or while the price is below zero.
/// The limit the car had is put back afterwards unless the reader has changed it since.
struct ChargeLimitOverride: Codable, Equatable, Sendable {
    enum Kind: String, Codable, Sendable { case trip, negativePrice, storage }

    enum Phase: String, Codable, Sendable {
        /// Waiting for its start, or not sent yet.
        case requested
        case sent
        /// The car reported the new limit.
        case applied
        case restoring
        /// The limit is the reader's again; kept until `until` so it is not set a second time.
        case released
    }

    var kind: Kind
    /// The trip's departure, or the end of the negative price hours.
    var until: Date
    /// The limit to set, or `nil` for a trip that only moves the departure.
    var target: Int?
    /// The car's limit when the new one was sent.
    var usual: Int?
    var phase: Phase = .requested
    var sentAt: Date?
    var restoreFailures: Int?
    var retryAfter: Date?

    /// Waits longer after each refusal. Returns whether this was the first.
    mutating func noteRestoreFailure(now: Date) -> Bool {
        let count = (restoreFailures ?? 0) + 1
        restoreFailures = count
        retryAfter = now.addingTimeInterval(min(Double(count) * 600, 6 * 3_600))
        return count == 1
    }

    static let readbackTimeout: TimeInterval = 15 * 60
    /// A trip changes nothing before the day it belongs to.
    static let tripLead: TimeInterval = 24 * 3_600

    var startsAt: Date? { kind == .trip ? until.addingTimeInterval(-Self.tripLead) : nil }

    /// The trip's departure as the Ready By time, once it is within a day.
    func readyBy(now: Date) -> Date? {
        kind == .trip && until > now && until.timeIntervalSince(now) <= Self.tripLead ? until : nil
    }

    enum Step: Equatable, Sendable {
        /// Set this limit; `usual` is what to record when it is the first write.
        case send(Int, usual: Int?)
        case markApplied
        case wait
        case finished
        /// The reader set another limit, so theirs stays.
        case keptOwnersChange
        case notApplied
        case restoreUnconfirmed
    }

    /// The end of the run of negative total prices that `now` falls in, or `nil` outside one.
    static func negativeRunEnd(starts: [Date], ends: [Date], prices: [Double], now: Date) -> Date? {
        var end: Date?
        for index in prices.indices.sorted(by: { starts[$0] < starts[$1] }) where ends[index] > now {
            guard prices[index] < 0, starts[index] <= end ?? now else { break }
            end = ends[index]
        }
        return end
    }

    /// `current` is the car's limit now; `isNewer` says it was read after `sentAt`.
    func step(current: Int?, isNewer: Bool, readAt: Date? = nil, now: Date) -> Step {
        let read = isNewer ? current : nil
        let timedOut = sentAt.map { (readAt ?? now).timeIntervalSince($0) >= Self.readbackTimeout } ?? false
        switch phase {
        case .requested:
            guard now < until else { return .finished }
            guard let target, now >= startsAt ?? now, let current else { return .wait }
            // A trip or a negative price only raises the limit; storage sets it, also downwards.
            if kind == .storage ? current == target : current >= target { return kind == .negativePrice ? .finished : .wait }
            return .send(target, usual: current)
        case .sent:
            guard let read else { return .wait }
            if read == target { return .markApplied }
            return timedOut ? .notApplied : .wait
        case .applied:
            guard let read else { return .wait }
            guard read == target else { return .keptOwnersChange }
            guard now >= until, now >= retryAfter ?? now, let usual else { return .wait }
            return .send(usual, usual: nil)
        case .released:
            return now >= until ? .finished : .wait
        case .restoring:
            guard let read else { return .wait }
            if read == usual { return .finished }
            if read != target { return .keptOwnersChange }
            return timedOut ? .restoreUnconfirmed : .wait
        }
    }
}
