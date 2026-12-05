import Foundation

/// Polls `condition` on the main actor until it holds or `timeout` passes, so a test waits exactly
/// as long as the work takes instead of sleeping for a fixed guess. A timeout returns false
/// without failing; the assertion after the call is what reports it.
@MainActor
@discardableResult
func eventually(timeout: TimeInterval = 4, _ condition: @MainActor () -> Bool) async -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while !condition(), Date() < deadline { try? await Task.sleep(for: .milliseconds(10)) }
    return condition()
}
