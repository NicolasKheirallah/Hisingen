import Foundation
@testable import HisingenSupport

/// Which fields each service sent, without any value. It answers "does the provider send this for
/// my car" and holds nothing about where the car is or how it is used.
enum FieldReport {
    /// Names longer than this, or with characters no field name uses, may themselves be data.
    private static var fieldName: Regex<Substring> { /[A-Za-z_$][A-Za-z0-9_\-]{0,63}/ }

    static func make(meta: [String: Any], partitions: [APILogPartition]) throws -> Data {
        var services: [String: Set<String>] = [:]
        for entry in partitions.flatMap(\.entries) {
            guard let payload = entry.responsePayloadJSON,
                  let object = try? JSONSerialization.jsonObject(with: Data(payload.utf8), options: .fragmentsAllowed) else { continue }
            let service = "\(entry.provider.rawValue) \(DiagnosticRedaction.redact(entry.operation))"
            services[service, default: []].formUnion(fields(in: object))
        }
        let kept = ["exportedAt", "appVersion", "appBuild", "platform"]
        return try JSONSerialization.data(withJSONObject: [
            "schemaVersion": 1,
            "kind": "fields-only",
            "meta": meta.filter { kept.contains($0.key) },
            "services": services.mapValues { $0.sorted() },
        ] as [String: Any], options: [.prettyPrinted, .sortedKeys])
    }

    /// Paths such as `data.odometer.value: number`. Every element of a list shares one path.
    static func fields(in value: Any, path: String = "") -> Set<String> {
        switch value {
        case let object as [String: Any]:
            return object.reduce(into: []) { found, pair in
                let name = safeName(pair.key)
                found.formUnion(fields(in: pair.value, path: path.isEmpty ? name : "\(path).\(name)"))
            }
        case let list as [Any]:
            return list.isEmpty ? ["\(path)[]: empty"] : list.reduce(into: []) { $0.formUnion(fields(in: $1, path: path + "[]")) }
        case is NSNull: return ["\(path): null"]
        case let number as NSNumber:
            return ["\(path): \(CFGetTypeID(number) == CFBooleanGetTypeID() ? "boolean" : "number")"]
        default: return ["\(path): text"]
        }
    }

    private static func safeName(_ key: String) -> String {
        guard key.wholeMatch(of: fieldName) != nil, key.filter(\.isNumber).count < 4,
              DiagnosticRedaction.redactSecrets(key) == key else { return "<name>" }
        return key
    }
}
