import AppKit
import UniformTypeIdentifiers
@testable import HisingenSupport

/// The open panel every import shares: one file, size-checked, read once.
@MainActor
enum SettingsFilePicker {
    enum Failure: LocalizedError {
        case tooLarge
        var errorDescription: String? { L10n.text("The selected settings archive is larger than 1 MB.") }
    }

    /// `completion` is not called when the reader cancels.
    static func choose(_ type: UTType, completion: @escaping @MainActor (Result<Data, any Error>) -> Void) {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [type]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.begin { response in
            MainActor.assumeIsolated {
                guard response == .OK, let url = panel.url else { return }
                completion(Result {
                    let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
                    guard size <= 1_000_000 else { throw Failure.tooLarge }
                    return try Data(contentsOf: url)
                })
            }
        }
    }
}
