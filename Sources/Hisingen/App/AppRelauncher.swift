import AppKit

/// Quits and opens the app again, for the few settings that are read at launch.
@MainActor
enum AppRelauncher {
    /// Only a bundled app can be opened again by its path; a bare `swift run` binary cannot.
    static var isAvailable: Bool { Bundle.main.bundleURL.pathExtension == "app" }

    static func relaunch() {
        guard isAvailable else { return NSSound.beep() }
        // A second copy hands over to the running one and quits, so the new copy has to wait until
        // this one is gone. The path travels as an argument and is never read as shell text.
        let helper = Process()
        helper.executableURL = URL(fileURLWithPath: "/bin/sh")
        helper.arguments = ["-c", "while kill -0 \"$0\" 2>/dev/null; do sleep 0.2; done; open \"$1\"",
                            String(ProcessInfo.processInfo.processIdentifier), Bundle.main.bundlePath]
        guard (try? helper.run()) != nil else { return NSSound.beep() }
        NSApp.terminate(nil)
    }
}
