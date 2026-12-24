import Foundation

/// How long commands took, keeping the provider's answer apart from the car showing the effect.
struct CommandTiming: Equatable, Sendable {
    struct Latency: Equatable, Sendable {
        let samples: Int
        let median: Double
        /// 95th percentile.
        let tail: Double

        init?(_ values: [Double]) {
            guard let median = Statistics.median(values),
                  let tail = Statistics.percentile(values, 95) else { return nil }
            self.samples = values.count
            self.median = median
            self.tail = tail
        }
    }

    /// Seconds until the vehicle service answered.
    let response: Latency?
    /// Seconds until a vehicle reading showed the effect.
    let observed: Latency?
    let confirmed: Int
    let unconfirmed: Int
    /// Commands the car can never prove. They stay out of the confirmation rate.
    let unobservable: Int

    var confirmationRatePct: Double? {
        let settled = confirmed + unconfirmed
        return settled == 0 ? nil : Double(confirmed) / Double(settled) * 100
    }

    /// `confirmationSeconds` is keyed by the audit row's id.
    static func summarize(_ audits: [RemoteCommandAuditRecord],
                          confirmationSeconds: [String: Double]) -> CommandTiming {
        CommandTiming(
            response: Latency(audits.compactMap { $0.durationMs.map { Double($0) / 1_000 } }),
            observed: Latency(audits.compactMap {
                $0.status == "confirmed" ? confirmationSeconds[$0.id] : nil
            }),
            confirmed: audits.filter { $0.status == "confirmed" }.count,
            unconfirmed: audits.filter { $0.status == "confirmation_timed_out" }.count,
            unobservable: audits.filter { $0.status == "acknowledged" }.count)
    }
}
