import Foundation
import Network

/// Host classification shared across layers.
///
/// The Network-framework address parsers live here, in Support, so the Domain
/// layer stays Foundation-only and its "depends on Support only" rule stays
/// literal: Domain asks this type whether a host is local instead of importing
/// Network itself.
enum HostAddress {

    /// Whether a URL host names this machine or its LAN: localhost, `.local`
    /// names, and private or link-local IP ranges (v4 and v6).
    static func isLocalHost(_ host: String) -> Bool {
        let name = host.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "[]."))
        if name == "localhost" || name.hasSuffix(".local") { return true }
        if let ipv4 = IPv4Address(name) {
            let bytes = Array(ipv4.rawValue)
            return bytes[0] == 10 || bytes[0] == 127
                || (bytes[0] == 172 && (16...31).contains(bytes[1]))
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254)
        }
        if let ipv6 = IPv6Address(name) {
            let bytes = Array(ipv6.rawValue)
            return name == "::1" || bytes[0] & 0xFE == 0xFC
                || (bytes[0] == 0xFE && bytes[1] & 0xC0 == 0x80)
        }
        return false
    }

    /// Whether a host is this machine only (loopback), as opposed to merely LAN-local.
    static func isLoopbackHost(_ host: String) -> Bool {
        let name = host.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "[]."))
        if name == "localhost" || name == "::1" { return true }
        if let ipv4 = IPv4Address(name) {
            return Array(ipv4.rawValue)[0] == 127
        }
        return false
    }
}
