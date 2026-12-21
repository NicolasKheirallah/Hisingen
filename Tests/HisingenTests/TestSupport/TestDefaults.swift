import Foundation

/// Names for throwaway `UserDefaults` suites.
///
/// `removePersistentDomain` empties a suite but leaves its plist behind, so suites with plain
/// names piled up in `~/Library/Preferences`: 172,000 files on one Mac. A suite named by an
/// absolute path is stored at that path instead, in a folder this process deletes on exit.
enum TestDefaults {
    private static let directory: URL = {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent("hisingen-test-defaults-\(ProcessInfo.processInfo.processIdentifier)", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        atexit { TestDefaults.removeDirectory() }
        return url
    }()

    static func suite(_ name: String) -> String {
        directory.appendingPathComponent(name.replacingOccurrences(of: "/", with: "-")).path
    }

    private static func removeDirectory() {
        try? FileManager.default.removeItem(at: directory)
    }
}
