import Foundation

/// The pure scope rules the capability gate shares with the Volvo session: which restricted
/// scope a command needs, and whether a recorded grant set answers it.
enum VolvoScopeGrants {
    /// Whether `scope` is in the recorded grant set. Nil when the set is empty — a session
    /// from before grants were recorded — so callers fall back to the whole opt-in flag
    /// instead of reading absence as refusal. Pure; the actor wraps it below.
    static func hasGranted(_ scope: String, in granted: Set<String>) -> Bool? {
        guard !granted.isEmpty else { return nil }
        return granted.contains(scope)
    }

    /// The restricted scope a remote command's dispatch needs on the token; nil for commands
    /// outside the restricted tier (cabin climate rides on `conve:climatization_start_stop`,
    /// which no application approval gates). One mapping, so every gate answers identically.
    static func requiredScope(for command: RemoteCommand) -> String? {
        switch command {
        case .lock, .lockReducedGuard: "conve:lock"
        case .unlock: "conve:unlock"
        case .honkAndFlash, .flashLights, .honkHorn: "conve:honk_flash"
        case .startEngine, .stopEngine: "conve:engine_start_stop"
        default: nil
        }
    }
}
