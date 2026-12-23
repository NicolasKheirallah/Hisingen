import AppKit

/// Starts Hisingen again once this process has gone. The wait is needed because a second copy
/// started while the first is alive hands over to it and quits.
@MainActor
enum AppRelaunch {
    static func arguments(bundleURL: URL, executableURL: URL?, pid: Int32) -> [String] {
        let wait = "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; "
        if bundleURL.pathExtension == "app" {
            return ["-c", wait + "open \"$0\"", bundleURL.path, String(pid)]
        }
        return ["-c", wait + "exec \"$0\"", executableURL?.path ?? "", String(pid)]
    }

    static func relaunch() {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = arguments(bundleURL: Bundle.main.bundleURL, executableURL: Bundle.main.executableURL,
                                      pid: ProcessInfo.processInfo.processIdentifier)
        guard (try? process.run()) != nil else { return }
        NSApp.terminate(nil)
    }
}
