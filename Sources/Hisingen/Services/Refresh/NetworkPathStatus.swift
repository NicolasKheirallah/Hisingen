import Foundation
import Network

/// Whether the Mac currently has a usable network path, kept current by one `NWPathMonitor`.
///
/// Background work that exists only to talk to a provider (the garage scan) asks this before it
/// starts, so a pass on a dropped Wi-Fi link does not burn its interlocks and log a failure for
/// every car. It answers `true` until the first path update arrives: an unknown state must not
/// stop the work, since the request itself fails cleanly when the network is really gone.
final class NetworkPathStatus: @unchecked Sendable {
    private let monitor = NWPathMonitor()
    private let queue = DispatchQueue(label: "io.kheirallah.hisingen.garage-network")
    private let lock = NSLock()
    private var reachable = true

    init() {
        monitor.pathUpdateHandler = { [weak self] path in
            guard let self else { return }
            self.lock.lock()
            self.reachable = path.status == .satisfied
            self.lock.unlock()
        }
        monitor.start(queue: queue)
    }

    deinit { monitor.cancel() }

    var isReachable: Bool {
        lock.lock()
        defer { lock.unlock() }
        return reachable
    }
}
