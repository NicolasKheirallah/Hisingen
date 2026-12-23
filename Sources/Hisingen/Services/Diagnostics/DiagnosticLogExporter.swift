import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Scrubbing rules shared by everything that leaves the process for support purposes.
/// Applied defensively even to unified-log text, which is already privacy-annotated at
/// the call site – belt and braces beats trusting every future log statement.
enum DiagnosticRedaction {
    /// Replaces VIN-shaped tokens, UUID-shaped identifiers, and credential-bearing
    /// substrings (`token=…`, `Bearer …`) with placeholders.
    ///
    /// The VIN heuristic additionally requires ≥ 2 digits in the 17-character run:
    /// a plain 17-letter run ("batteryPercentage") is an ordinary identifier-shaped
    /// word, not a VIN, and over-redacting it corrupts the evidence we export for.
    static func redact(_ value: String) -> String {
        var result = redactVINShapedTokens(value)
        result = redactSecrets(result)
        return result
    }

    // The scrubber runs per unified-log entry (up to 4,000 per export) and per recorded
    // API request, so the patterns are compiled once here instead of on every call. The
    // `try?` fallback stays only at these static initializers.
    private static let vinExpression = try? NSRegularExpression(pattern: "(?i)[A-HJ-NPR-Z0-9]{17}")
    private static let uuidExpression = try? NSRegularExpression(
        pattern: "(?i)[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}")
    /// `token=x`, `"refresh_token": "abc"`, `password: hunter2`. Quotes and spaces may sit
    /// around the separator; a quoted value is replaced inside its quotes so the JSON shape
    /// survives. `(?!…)` leaves an already-redacted value and the `Bearer` word of an
    /// `Authorization` header to the rules above.
    private static let delimiterSecretExpression = try? NSRegularExpression(
        pattern: "(?i)([\"']?(?:bearer|token|authorization|client[_]?secret|code_verifier|code|password|api[_-]?key)[\"']?\\s*[=:]\\s*)(?!<redacted>|(?:bearer|basic|digest|negotiate|ntlm)\\s)(?:(\")[^\"]*(\")|(')[^']*(')|[^,;\\s\"'}\\]]+)")
    /// `Authorization: Bearer eyJ…` / `Authorization: Basic …` – the canonical header form has a
    /// space after the colon and a scheme token before the credential, which the no-space rule
    /// above never matches in full.
    private static let authorizationBearerExpression = try? NSRegularExpression(
        pattern: "(?i)(authorization\\s*:\\s*)(bearer|basic|digest|negotiate|ntlm)\\s+\\S+")
    /// A bare `Bearer <token>` run long enough to be a credential rather than a word.
    private static let bearerTokenExpression = try? NSRegularExpression(
        pattern: "(?i)\\b(bearer)\\s+[A-Za-z0-9._~-]{16,}")
    /// A JSON Web Token with no label in front of it: two or three base64url parts, the first of
    /// which always starts `eyJ` because it encodes `{"`.
    private static let jwtExpression = try? NSRegularExpression(
        pattern: "\\beyJ[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}(?:\\.[A-Za-z0-9_-]*)?")
    /// Bare email addresses in log text (sign-in errors are known to echo them).
    private static let emailExpression = try? NSRegularExpression(
        pattern: "(?i)[A-Z0-9._%+-]+@[A-Z0-9.-]+\\.[A-Z]{2,}")
    /// A JSON coordinate array in free text (`"coordinates": [lon, lat, alt]`): the key
    /// survives so the shape stays readable, the numbers do not.
    private static let coordinatesExpression = try? NSRegularExpression(
        pattern: "(?i)\"coordinates\"\\s*:\\s*\\[[^\\]]*\\]")

    private static func redactVINShapedTokens(_ value: String) -> String {
        guard let expression = vinExpression else { return value }
        let nsValue = value as NSString
        let fullRange = NSRange(value.startIndex..<value.endIndex, in: value)
        let matches = expression.matches(in: value, range: fullRange)
        guard !matches.isEmpty else { return value }

        var result = ""
        var cursor = fullRange.location
        for match in matches where match.range.location >= cursor {
            result += nsValue.substring(with: NSRange(location: cursor, length: match.range.location - cursor))
            let token = nsValue.substring(with: match.range)
            result += token.filter(\.isNumber).count >= 2 ? "<vehicle>" : token
            cursor = match.range.location + match.range.length
        }
        result += nsValue.substring(from: cursor)
        return result
    }

    /// Secret and identifier scrubbing without the VIN shape-heuristic. Used for
    /// recorded API payloads, which are already structurally sanitized at record
    /// time – running the 17-character VIN regex over them again would corrupt
    /// legitimate 17-letter words ("batteryPercentage") inside the JSON.
    static func redactSecrets(_ value: String) -> String {
        var result = value
        // Specific rules first so the generic ones never rewrite their capture groups.
        result = replacingMatches(in: result, expression: authorizationBearerExpression, replacement: "$1$2 <redacted>")
        result = replacingMatches(in: result, expression: bearerTokenExpression, replacement: "$1 <redacted>")
        result = replacingMatches(in: result, expression: jwtExpression, replacement: "<redacted>")
        result = replacingMatches(in: result, expression: uuidExpression, replacement: "<identifier>")
        result = replacingMatches(in: result, expression: emailExpression, replacement: "<redacted>")
        result = replacingMatches(in: result, expression: coordinatesExpression, replacement: "\"coordinates\": [<redacted>]")
        // Groups: 1 key and separator, 2/3 double quotes, 4/5 single quotes. Unmatched groups
        // expand to nothing, so an unquoted value yields just the placeholder.
        result = replacingMatches(in: result, expression: delimiterSecretExpression, replacement: "$1$2$4<redacted>$3$5")
        return result
    }

    /// An error in a form that may be logged as public. A `URLError` carries the failing URL and a
    /// decoding or server error can quote the answer, either of which may hold a secret.
    static func describe(_ error: Error) -> String { redact(String(describing: error)) }

    static func replacingMatches(in value: String, expression: NSRegularExpression?, replacement: String) -> String {
        guard let expression else { return value }
        let range = NSRange(value.startIndex..<value.endIndex, in: value)
        return expression.stringByReplacingMatches(in: value, range: range, withTemplate: replacement)
    }
}

/// Builds the single-file diagnostic bundle users attach to bug reports: app/system
/// metadata, recent unified-log entries from this process only, and the redacted API
/// request history. Everything passes through `DiagnosticRedaction` before leaving.
///
/// Runs off the main thread at the call site; `OSLogStore` and JSON assembly are not
/// main-thread work.
enum DiagnosticLogExporter {
    static let subsystem = AppLog.subsystem

    /// How far back the unified log reaches, and the hard ceiling on rows either way.
    static let logLookback: TimeInterval = 24 * 3_600
    static let maximumLogEntries = 4_000

    /// Worst-case payload ceiling for one export bundle (the store enforces its own
    /// cumulative budget at retention time; this is the second line of defense). Rows
    /// past the budget keep their metadata and lose only their payload body, newest first.
    static let apiPayloadBudgetBytes = 8 * 1024 * 1024

    struct UnifiedLogEntry: Sendable {
        let date: Date
        let level: String
        let category: String
        let message: String
    }

    /// Reads this process's own unified-log entries for `subsystem`, oldest first,
    /// trimmed to the newest `maxEntries`. Never sweeps other processes' logs.
    static func collectUnifiedLogEntries(subsystem: String = DiagnosticLogExporter.subsystem,
                                         lookback: TimeInterval = logLookback,
                                         maxEntries: Int = maximumLogEntries) -> [UnifiedLogEntry] {
        guard let store = try? OSLogStore(scope: .currentProcessIdentifier) else { return [] }
        let cutoff = Date().addingTimeInterval(-lookback)
        guard let enumerator = try? store.getEntries(
            at: store.position(date: cutoff),
            matching: NSPredicate(format: "subsystem == %@", subsystem)) else { return [] }

        var collected: [UnifiedLogEntry] = []
        for object in enumerator {
            guard let entry = object as? OSLogEntryLog else { continue }
            collected.append(UnifiedLogEntry(
                date: entry.date,
                level: levelName(entry.level),
                category: entry.category.isEmpty ? "-" : entry.category,
                message: DiagnosticRedaction.redact(entry.composedMessage)))
        }
        if collected.count > maxEntries {
            collected.removeFirst(collected.count - maxEntries)
        }
        return collected
    }

    static func collectMeta(now: Date = Date()) -> [String: Any] {
        let info = Bundle.main.infoDictionary
        let os = ProcessInfo.processInfo.operatingSystemVersion
        return [
            "exportedAt": Format.iso8601.string(from: now),
            "appVersion": info?["CFBundleShortVersionString"] ?? "development",
            "appBuild": info?["CFBundleVersion"] ?? "-",
            "credentialStorage": KeychainStore.usedLoginKeychainFallback ? "login keychain" : "default",
            "platform": "macOS \(os.majorVersion).\(os.minorVersion).\(os.patchVersion)",
            "hardwareModel": hardwareModel(),
            "locale": Locale.current.identifier,
            "timezone": TimeZone.current.identifier,
            "sectionRetention": [
                "unifiedLogHours": Int(logLookback / 3_600),
                "apiRequestsHours": 24,
                "commandAuditMaximumEntries": 25,
            ],
            "redactionNote": "Vehicle identification numbers, UUID-shaped identifiers, and credential-bearing substrings are replaced with placeholders before export.",
            "apiRequestsNote": "apiRequests is keyed by log partition: account-level traffic, rows recorded before per-vehicle logs existed (legacy), and one entry per vehicle whose id is a truncated SHA-256 digest of its VIN. The digest is stable across exports; anyone holding a candidate VIN can confirm a match against it, so treat vehicle partitions as identifying their vehicle.",
        ]
    }

    /// Pure assembly, separated from collection so tests can pin the output format and
    /// redaction guarantees without touching `OSLogStore`.
    ///
    /// `schemaVersion` lets support tooling evolve the format; bump it whenever a
    /// section's shape changes.
    static func makeReport(meta: [String: Any],
                           unifiedLog: [UnifiedLogEntry],
                           apiPartitions: [APILogPartition],
                           apiPayloadBudgetBytes: Int = DiagnosticLogExporter.apiPayloadBudgetBytes,
                           refreshDiagnostics: DiagnosticsSnapshot? = nil,
                           garageScan: GarageScanDiagnostics? = nil,
                           vdmsDiscovery: VDMSDiscoveryDiagnostics? = nil,
                           commandAudits: [[String: Any]] = [],
                           databaseStats: [String: Any]? = nil) throws -> Data {
        let formatter = Format.iso8601

        // Partitions are keyed in the bundle exactly as the app stores them: `account`, a
        // vehicle digest, or `legacy`. Sorted by key so two exports of the same log are
        // byte-comparable.
        let orderedPartitions = apiPartitions.sorted { $0.key.rawValue < $1.key.rawValue }
        var apiRowsByPartition: [String: [[String: Any]]] = [:]
        var payloadBudget = apiPayloadBudgetBytes
        var payloadsTruncated = false
        // Budgeting is newest-first across every partition, so one chatty vehicle cannot
        // spend the whole export budget before another vehicle's newest evidence is written.
        var staged: [(timestamp: Date, partition: String, entry: APILogEntry)] = []
        for partition in orderedPartitions {
            for entry in partition.entries {
                staged.append((entry.timestamp, partition.key.rawValue, entry))
            }
        }
        staged.sort { lhs, rhs in
            lhs.timestamp == rhs.timestamp ? lhs.partition > rhs.partition : lhs.timestamp > rhs.timestamp
        }
        // Entries are redacted at record time, but scrubbing again here makes the
        // guarantee hold regardless of how an entry was constructed.
        for item in staged {
            let entry = item.entry
            var row: [String: Any] = [
                "timestamp": formatter.string(from: entry.timestamp),
                "provider": entry.provider.rawValue,
                "method": entry.method,
                "endpoint": DiagnosticRedaction.redact(entry.endpoint),
                "operation": DiagnosticRedaction.redact(entry.operation),
                "durationMilliseconds": entry.durationMilliseconds,
            ]
            if let statusCode = entry.statusCode { row["statusCode"] = statusCode }
            if let responseBytes = entry.responseBytes { row["responseBytes"] = responseBytes }
            if let errorType = entry.errorType { row["errorType"] = DiagnosticRedaction.redact(errorType) }
            if let semanticError = entry.semanticErrorType {
                row["semanticErrorType"] = DiagnosticRedaction.redact(semanticError)
            }
            if let grpcStatus = entry.grpcStatus { row["grpcStatus"] = grpcStatus }
            if let grpcMessage = entry.grpcMessage {
                row["grpcMessage"] = DiagnosticRedaction.redact(grpcMessage)
            }
            if entry.transportError == true { row["transportError"] = true }
            // Which log partition the exchange belonged to: `account` or a `vehicle-` digest.
            // The digest is already opaque, so the row never carries a VIN, and the field is
            // absent for rows recorded before partitioning existed.
            if let partition = entry.scopePartition { row["scopePartition"] = partition }
            // Rows survive in the 24 h ring across an upgrade, so an older row can predate
            // the provenance fields. Say "unknown" rather than leaving a blank that reads
            // as "not applicable" when triaging a mixed-version bundle.
            row["appVersion"] = entry.appVersion ?? "unknown"
            row["appBuild"] = entry.appBuild ?? "unknown"
            if let value = entry.processIdentifier { row["processIdentifier"] = value }
            if let value = entry.launchIdentifier { row["launchIdentifier"] = value }
            if let payload = entry.responsePayloadJSON {
                let cost = payload.utf8.count
                if cost <= payloadBudget {
                    row["payload"] = DiagnosticRedaction.redactSecrets(payload)
                    payloadBudget -= cost
                } else {
                    payloadsTruncated = true
                    row["payloadOmitted"] = true
                    row["payloadOmissionReason"] = "exportBudget"
                }
            } else if entry.responseBytes != nil {
                // The store dropped the body (budget enforcement at retention time, or a
                // non-JSON response such as a protobuf frame).
                row["payloadOmitted"] = true
                row["payloadOmissionReason"] = entry.payloadOmissionReason ?? "unknown"
            }
            // Staged newest-first for the budget; each partition is written oldest-first.
            apiRowsByPartition[item.partition, default: []].append(row)
        }

        var apiRowsByPartitionOldestFirst: [String: [[String: Any]]] = [:]
        for (partition, rows) in apiRowsByPartition {
            apiRowsByPartitionOldestFirst[partition] = rows.reversed()
        }

        // A small index for support tooling: which partitions this bundle carries, how much,
        // and over what window. The rows themselves live in `apiRequests`.
        let partitionSummaries: [[String: Any]] = orderedPartitions.compactMap { partition in
            guard let newest = partition.entries.last?.timestamp,
                  let oldest = partition.entries.first?.timestamp else { return nil }
            return [
                "id": partition.key.rawValue,
                "requests": partition.entries.count,
                "firstRequestAt": formatter.string(from: oldest),
                "lastRequestAt": formatter.string(from: newest),
            ] as [String: Any]
        }

        var report: [String: Any] = [
            "schemaVersion": 5,
            "meta": meta,
            "unifiedLog": unifiedLog.map { entry in
                [
                    "timestamp": formatter.string(from: entry.date),
                    "level": entry.level,
                    "category": entry.category,
                    "message": DiagnosticRedaction.redact(entry.message),
                ] as [String: Any]
            },
            "apiRequests": apiRowsByPartitionOldestFirst,
            "apiRequestPartitions": partitionSummaries,
        ]
        if payloadsTruncated {
            report["apiPayloadsTruncated"] = true
        }
        if let refreshDiagnostics {
            report["refreshDiagnostics"] = Self.diagnosticsSection(refreshDiagnostics, formatter: formatter)
        }
        if let garageScan {
            let brandRows = Dictionary(uniqueKeysWithValues: garageScan.brands.map { brand, health in
                (brand.rawValue, [
                    "attempts": health.attempts,
                    "successes": health.successes,
                    "failures": health.failures,
                    "lastSuccess": health.lastSuccess.map(formatter.string(from:)) as Any? ?? NSNull(),
                    "lastError": health.lastError.map { DiagnosticRedaction.redact($0) } as Any? ?? NSNull(),
                ] as [String: Any])
            })
            report["garageScan"] = [
                "passesStarted": garageScan.passesStarted,
                "passesCompleted": garageScan.passesCompleted,
                "lastPassCompletedAt": garageScan.lastPassCompletedAt.map(formatter.string(from:)) as Any? ?? NSNull(),
                "lastPassDurationSeconds": garageScan.lastPassDurationSeconds as Any? ?? NSNull(),
                "lastPassVehiclesScanned": garageScan.lastPassVehiclesScanned,
                "vehiclesScannedTotal": garageScan.vehiclesScannedTotal,
                "partial": garageScan.lastPassWasPartial,
                "brands": brandRows,
            ]
        }
        if let vdmsDiscovery {
            report["polestarVDMS"] = [
                "blockedUntil": formatter.string(from: vdmsDiscovery.blockedUntil),
                "reason": DiagnosticRedaction.redact(vdmsDiscovery.reason),
            ]
        }
        if !commandAudits.isEmpty {
            report["commandAudit"] = commandAudits
        }
        if let databaseStats {
            report["databaseStats"] = databaseStats
        }
        return try JSONSerialization.data(withJSONObject: report, options: [.prettyPrinted, .sortedKeys])
    }

    private static func diagnosticsSection(_ snapshot: DiagnosticsSnapshot,
                                           formatter: ISO8601DateFormatter) -> [String: Any] {
        let metrics = snapshot.liveStreamMetrics
        var section: [String: Any] = [
            "lastSuccess": snapshot.lastSuccess.map(formatter.string(from:)) as Any? ?? NSNull(),
            "lastError": (snapshot.lastError.map { DiagnosticRedaction.redact($0) }) as Any? ?? NSNull(),
            "latencySeconds": snapshot.latency as Any? ?? NSNull(),
            "nextRefresh": snapshot.nextRefresh.map(formatter.string(from:)) as Any? ?? NSNull(),
            "sessionValid": snapshot.sessionValid,
            "networkAvailable": snapshot.networkAvailable,
            "refreshInProgress": snapshot.refreshInProgress,
            "liveStreamConnected": snapshot.liveStreamConnected,
            "liveStreamRetryAt": snapshot.liveStreamRetryAt.map(formatter.string(from:)) as Any? ?? NSNull(),
            "liveStreamNeedsAuthorization": snapshot.liveStreamNeedsAuthorization,
            "lastLiveFrameAt": snapshot.lastLiveFrameAt.map(formatter.string(from:)) as Any? ?? NSNull(),
            "liveStream": [
                "connectionAttempts": metrics.connectionAttempts,
                "successfulConnections": metrics.successfulConnections,
                "disconnects": metrics.disconnects,
                "messagesReceived": metrics.messagesReceived,
                "authorizationRefreshes": metrics.authorizationRefreshes,
                "authorizationFailures": metrics.authorizationFailures,
                "fallbackPolls": metrics.fallbackPolls,
                "activeTransportStreams": metrics.activeTransportStreams,
                "connectedAt": metrics.connectedAt.map(formatter.string(from:)) as Any? ?? NSNull(),
                "lastFrameAt": metrics.lastFrameAt.map(formatter.string(from:)) as Any? ?? NSNull(),
                "lastDisconnectedAt": metrics.lastDisconnectedAt.map(formatter.string(from:)) as Any? ?? NSNull(),
                "lastConnectionDurationSeconds": metrics.lastConnectionDuration as Any? ?? NSNull(),
                "lastDisconnectReason": (metrics.lastDisconnectReason.map { DiagnosticRedaction.redact($0) }) as Any? ?? NSNull(),
                "circuitOpenUntil": metrics.circuitOpenUntil.map(formatter.string(from:)) as Any? ?? NSNull(),
            ] as [String: Any],
            "refreshAttempts": snapshot.refreshAttempts,
            "refreshSuccesses": snapshot.refreshSuccesses,
            "refreshFailures": snapshot.refreshFailures,
            "vehicleSwitchPending": snapshot.vehicleSwitchPending,
        ]
        if let identifier = snapshot.commandConfirmationIdentifier,
           let status = snapshot.commandConfirmationStatus {
            let statusValue: String
            let terminalAt: Date?
            switch status {
            case .awaiting:
                statusValue = "awaiting"
                terminalAt = nil
            case .confirmed(let date):
                statusValue = "confirmed"
                terminalAt = date
            case .acknowledged(let date):
                statusValue = "acknowledged"
                terminalAt = date
            case .timedOut(let date):
                statusValue = "timedOut"
                terminalAt = date
            }
            section["commandConfirmation"] = [
                "identifier": identifier,
                "status": statusValue,
                "terminalAt": terminalAt.map(formatter.string(from:)) as Any? ?? NSNull(),
                "deadline": snapshot.commandConfirmationDeadline.map(formatter.string(from:)) as Any? ?? NSNull(),
                "features": snapshot.commandConfirmationFeatures.map(\.rawValue),
                "suspended": snapshot.commandConfirmationSuspended,
                "receiptVisible": snapshot.commandReceiptVisible,
                "receiptCount": snapshot.commandReceiptCount,
                "awaitingReceiptCount": snapshot.awaitingCommandReceiptCount,
            ] as [String: Any]
        }
        return section
    }

    /// Convenience path used by the Settings export button.
    ///
    /// `lookback` limits every timed row: log entries, requests and commands. The counters and the
    /// latest refresh state describe the moment of export and are not limited.
    static func buildReport(now: Date = Date(), database: VehicleDatabase? = nil,
                            lookback: TimeInterval = logLookback, fieldsOnly: Bool = false) async throws -> Data {
        async let apiPartitionsTask = APIDiagnosticLogStore.shared.partitions()
        async let diagnosticsTask = LatestDiagnosticsStore.shared.current()
        async let garageScanTask = GarageScanDiagnosticsStore.shared.current()
        let cutoff = now.addingTimeInterval(-lookback)
        let apiPartitions = limited(await apiPartitionsTask, since: cutoff)
        if fieldsOnly { return try FieldReport.make(meta: collectMeta(now: now), partitions: apiPartitions) }
        let refreshDiagnostics = await diagnosticsTask
        let garageScan = await garageScanTask
        let vdmsDiscovery = PolestarAPI.vdmsDiscoveryDiagnostics(now: now)

        var commandAudits: [[String: Any]] = []
        var databaseStats: [String: Any]?
        if let database {
            let formatter = Format.iso8601
            // Newest first; VINs and free-text errors pass the redactor on the way out.
            commandAudits = database.history.recentCommandAudits(for: nil, limit: 25).filter { $0.executedAt >= cutoff }.map { audit in
                [
                    "timestamp": formatter.string(from: audit.executedAt),
                    "command": audit.command,
                    "status": audit.status,
                    "durationMilliseconds": audit.durationMs as Any? ?? NSNull(),
                    "error": audit.errorMessage.map { DiagnosticRedaction.redact($0) } as Any? ?? NSNull(),
                ] as [String: Any]
            }
            let counts = database.recordCounts()
            databaseStats = [
                "sizeBytes": database.databaseSizeBytes,
                "vehicleSnapshots": counts.snapshots,
                "chargingSessions": counts.chargingSessions,
                "chargingSamples": counts.chargingSamples,
                "batteryHealth": counts.batteryHealth,
                "telemetry": counts.telemetry,
                "remoteCommands": counts.commands,
            ]
        }

        return try makeReport(meta: collectMeta(now: now),
                              unifiedLog: collectUnifiedLogEntries(lookback: lookback),
                              apiPartitions: apiPartitions,
                              refreshDiagnostics: refreshDiagnostics,
                              garageScan: garageScan,
                              vdmsDiscovery: vdmsDiscovery,
                              commandAudits: commandAudits,
                              databaseStats: databaseStats)
    }

    static func limited(_ partitions: [APILogPartition], since cutoff: Date) -> [APILogPartition] {
        partitions.map { APILogPartition(key: $0.key, entries: $0.entries.filter { $0.timestamp >= cutoff }) }
    }

    private static func levelName(_ level: OSLogEntryLog.Level) -> String {
        switch level {
        case .debug: "debug"
        case .info: "info"
        case .notice: "notice"
        case .error: "error"
        case .fault: "fault"
        case .undefined: "undefined"
        @unknown default: "other"
        }
    }

    private static func hardwareModel() -> String {
        var size = 0
        sysctlbyname("hw.model", nil, &size, nil, 0)
        guard size > 0 else { return "unknown" }
        var model = [UInt8](repeating: 0, count: size)
        sysctlbyname("hw.model", &model, &size, nil, 0)
        let bytes = model[..<(model.firstIndex(of: 0) ?? model.endIndex)]
        return String(decoding: bytes, as: UTF8.self)
    }
}
