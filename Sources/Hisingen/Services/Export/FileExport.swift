import AppKit
import Foundation
import UniformTypeIdentifiers
@testable import HisingenSupport

/// The save-panel half every export shares: ask where, write the bytes atomically, report the
/// outcome. What a success or a failure looks like to the reader stays with the caller.
@MainActor
enum FileExport {
    /// Nothing is reported when the reader cancels the panel. `modal` blocks on the panel
    /// (`runModal`) for callers that need it; otherwise it is presented without blocking.
    static func save(_ data: Data, type: UTType, filename: String, modal: Bool = false,
                     completion: @escaping @MainActor (_ url: URL, _ error: (any Error)?) -> Void) {
        save(makeData: { data }, type: type, filename: filename, modal: modal, completion: completion)
    }

    static func save(makeData: @escaping @MainActor () -> Data, type: UTType, filename: String, modal: Bool = false,
                     completion: @escaping @MainActor (_ url: URL, _ error: (any Error)?) -> Void) {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [type]
        panel.nameFieldStringValue = filename
        let finish: @MainActor (NSApplication.ModalResponse) -> Void = { response in
            complete(response, destination: panel.url, makeData: makeData, completion: completion)
        }
        if modal {
            finish(panel.runModal())
        } else {
            panel.begin { response in MainActor.assumeIsolated { finish(response) } }
        }
    }

    static func complete(_ response: NSApplication.ModalResponse, destination: @autoclosure () -> URL?,
                         makeData: @MainActor () -> Data,
                         completion: @MainActor (_ url: URL, _ error: (any Error)?) -> Void) {
        guard response == .OK, let url = destination() else { return }
        do {
            try ExportFileWriter.write(makeData(), to: url)
            completion(url, nil)
        } catch {
            completion(url, error)
        }
    }

    static func save(_ text: String, type: UTType, filename: String, modal: Bool = false,
                     completion: @escaping @MainActor (_ url: URL, _ error: (any Error)?) -> Void) {
        save(Data(text.utf8), type: type, filename: filename, modal: modal, completion: completion)
    }
}
