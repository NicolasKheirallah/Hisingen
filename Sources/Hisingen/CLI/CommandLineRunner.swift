import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// What the surface asks the app for. Two narrow protocols, so the runner — argument parsing,
/// output, exit codes — is exercised by tests with no provider, keychain or database in sight.
@MainActor
protocol CommandLineVehicleDirectory {
    func vehicles(refresh: Bool) async -> CommandLineVehicleListReport
}

@MainActor
protocol CommandLineCommandSending {
    func send(_ request: CommandLineSendRequest) async throws -> CommandLineSendReport
}

/// Executes one parsed invocation and answers the exit code the process will exit with.
///
/// The runner holds no policy: a refusal's sentence arrives in the report, which the app's own
/// coordinator produced. Its one decision is which stream to print on and which code to exit with.
@MainActor
struct CommandLineRunner {
    let directory: any CommandLineVehicleDirectory
    let sender: any CommandLineCommandSending
    let output: CommandLineOutput

    func run(_ invocation: CommandLineInvocation) async -> Int32 {
        switch invocation {
        case .help:
            output.write(CommandLineHelp.text)
            return CommandLineExit.success.rawValue

        case .vehicles(let json, let refresh):
            let report = await directory.vehicles(refresh: refresh)
            output.write(report, json: json)
            return CommandLineExit.success.rawValue

        case .send(let request, let json):
            do {
                let report = try await sender.send(request)
                output.write(report, json: json)
                return CommandLineExit.exitCode(for: report.status)
            } catch let error as CommandLineUsageError {
                output.writeError(error.message)
                output.writeError(CommandLineHelp.usage)
                return CommandLineExit.usage.rawValue
            } catch {
                output.writeError(error.localizedDescription)
                return CommandLineExit.failure.rawValue
            }

        case .routines(let json):
            let routines = PreferencesStore.shared.commandRoutines
            if json {
                let payload = routines.map {
                    ["id": $0.id.uuidString, "name": $0.name, "steps": "\($0.steps.count)"]
                }
                if let data = try? JSONSerialization.data(withJSONObject: payload, options: [.prettyPrinted, .sortedKeys]),
                   let text = String(data: data, encoding: .utf8) {
                    output.write(text)
                }
            } else if routines.isEmpty {
                output.write(L10n.text("No saved routines."))
            } else {
                let lines = routines.map { "\($0.name) (\($0.steps.count) steps)" }
                output.write(lines.joined(separator: "\n"))
            }
            return CommandLineExit.success.rawValue

        case .chargers(let json):
            let store = HomeChargingStore(defaults: PreferencesStore.shared.d, keychain: PreferencesStore.shared.keychain)
            let pairings = store.pairings
            if json {
                let payload = pairings.map {
                    ["chargerId": $0.chargerID, "name": $0.chargerName, "source": $0.source.rawValue, "vin": $0.vin]
                }
                if let data = try? JSONSerialization.data(withJSONObject: payload, options: [.prettyPrinted, .sortedKeys]),
                   let text = String(data: data, encoding: .utf8) {
                    output.write(text)
                }
            } else if pairings.isEmpty {
                output.write(L10n.text("No paired home chargers."))
            } else {
                let lines = pairings.map { "\($0.chargerName) [\($0.source.rawValue)] -> \($0.vin)" }
                output.write(lines.joined(separator: "\n"))
            }
            return CommandLineExit.success.rawValue

        case .exportSessions(let vinArg, let format):
            let preferences = PreferencesStore.shared
            let vin = vinArg ?? preferences.vin
            guard !vin.isEmpty else {
                output.writeError(L10n.text("No vehicle selected. Pass --vin <vin>."))
                return CommandLineExit.usage.rawValue
            }
            let capacity = AutomationHandoff.sharedStateStore.snapshot(for: vin)?
                .configuredCapacityReference(specification: preferences.vehicleSpecificationOverride(for: vin)).kwh
            let ledger = VehicleDatabase.shared.charging
            let sessions = ledger.recentChargingSessions(for: vin, limit: 100_000)
                .map { ledger.domainSession(from: $0, usableCapacityKwh: capacity) }
            switch format {
            case .csv:
                output.write(ChargingHistoryExport.csv(
                    sessions: sessions,
                    tariffPricePerKwh: preferences.electricityPricePerKwh,
                    currencySymbol: preferences.currencySymbol,
                    ratePolicy: preferences.electricityRatePolicy
                ))
            case .json:
                let encoder = JSONEncoder()
                encoder.dateEncodingStrategy = .iso8601
                encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
                if let data = try? encoder.encode(sessions),
                   let text = String(data: data, encoding: .utf8) {
                    output.write(text)
                }
            }
            return CommandLineExit.success.rawValue

        case .aiTools:
            let tools = CommandLineAITools()
            while let line = readLine() {
                if line.isEmpty { continue }
                if let answer = await tools.respond(to: line) { output.write(answer) }
            }
            return CommandLineExit.success.rawValue

        case .snapshot(let vin, let days, let identify):
            do {
                let snapshot = try await CommandLineSnapshotBuilder().build(vehicle: vin, days: days, identify: identify)
                output.write(snapshot.json())
                return CommandLineExit.success.rawValue
            } catch let error as CommandLineUsageError {
                output.writeError(error.message)
                return CommandLineExit.usage.rawValue
            } catch {
                output.writeError(error.localizedDescription)
                return CommandLineExit.failure.rawValue
            }
        }
    }
}

/// The text `hisingen cli help` prints, and the block every usage error repeats. Kept beside the
/// parser so a new subcommand cannot ship without the help naming it.
enum CommandLineHelp {
    static let usage = L10n.text("Usage: hisingen cli vehicles [--json] [--refresh]\n       hisingen cli send <command> [value] [--vin <vin or name>] [--confirm] [--json]\n       hisingen cli routines [--json]\n       hisingen cli chargers [--json]\n       hisingen cli export sessions [--vin <vin>] [--format csv|json]\n       hisingen cli help")

    static var text: String {
        let commands = CommandLineCommandTable.specs
            .map { spec in
                spec.arguments.isEmpty
                    ? "  \(spec.identifier)"
                    : "  \(spec.identifier) \(spec.arguments)"
            }
            .joined(separator: "\n")
        return [
            L10n.text("Hisingen command line"),
            "",
            usage,
            // Command syntax only, so it is the same in every language.
            "       hisingen cli snapshot [--vin <vin, name or reference>] [--days <1-366>] [--identify]",
            "       hisingen cli mcp",
            "",
            L10n.text("Commands:"),
            commands,
            "",
            L10n.text("Exit codes: 0 sent, 2 unusable arguments, 3 refused, 4 not authorized, 5 not sent and safe to retry."),
        ].joined(separator: "\n")
    }
}

/// The process entry point for `Hisingen cli …`.
///
/// It returns nil unless the process really was launched as the command-line surface, so the
/// menu-bar app's own launch path is untouched. The command line is a mode of the same binary on
/// purpose: SwiftPM will not let one executable link another, and — more importantly — the app's
/// gate, confirmation, provider and audit code must be the code that runs, not a copy of it.
enum CommandLineEntryPoint {
    /// Called from `main.swift` before AppKit starts. Top-level code runs on the main thread but
    /// is not main-actor isolated, so the hop is asserted rather than awaited.
    nonisolated static func runIfRequested(_ arguments: [String]) -> Int32? {
        guard arguments.count > 1, arguments[1] == "cli" else { return nil }
        let rest = Array(arguments.dropFirst(2))
        return MainActor.assumeIsolated { run(rest) }
    }

    /// Where the one-shot run leaves its exit code. A reference box because the answer is written
    /// by the main-actor task and read by the thread pumping the run loop.
    private final class ExitCodeBox: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: Int32?

        func finish(_ code: Int32) {
            lock.withLock { stored = code }
            CFRunLoopStop(CFRunLoopGetMain())
        }

        var value: Int32? { lock.withLock { stored } }
    }

    @MainActor
    static func run(_ arguments: [String], output: CommandLineOutput = .live) -> Int32 {
        let box = ExitCodeBox()
        Task { @MainActor in
            box.finish(await execute(arguments, output: output, dispatchToApp: true))
        }
        // A one-shot command line has no NSApplication run loop. Pumping the main run loop is
        // what lets the main-actor work above — provider fetches, the coordinator, the keychain —
        // resume; without it the task would sit queued until the process exits.
        while box.value == nil {
            RunLoop.main.run(mode: .default, before: Date(timeIntervalSinceNow: 0.05))
        }
        return box.value ?? CommandLineExit.failure.rawValue
    }

    @MainActor
    static func execute(
        _ arguments: [String], output: CommandLineOutput,
        dispatchToApp: Bool = false, liveSession: CommandLineSession? = nil
    ) async -> Int32 {
        let invocation: CommandLineInvocation
        do {
            invocation = try CommandLineInvocation.parse(
                arguments,
                defaults: CommandLineDefaults(
                    climateTemperatureCelsius: PreferencesStore.shared.remoteClimateTemperature))
        } catch let error as CommandLineUsageError {
            output.writeError(error.message)
            output.writeError(CommandLineHelp.usage)
            return CommandLineExit.usage.rawValue
        } catch {
            output.writeError(error.localizedDescription)
            return CommandLineExit.failure.rawValue
        }

        // Help needs no database, no keychain and no provider.
        if case .help = invocation {
            output.write(CommandLineHelp.text)
            return CommandLineExit.success.rawValue
        }

        if dispatchToApp, let directory = CommandLineLocalSocket.directory {
            switch invocation {
            case .send, .vehicles(json: _, refresh: true):
                let sendsCommand: Bool
                if case .send = invocation { sendsCommand = true } else { sendsCommand = false }
                let errorOutput = output.standardError
                let onPending: (@Sendable () -> Void)?
                if sendsCommand {
                    onPending = {
                        errorOutput(L10n.text("Waiting for the Hisingen app to finish the request.") + "\n")
                    }
                } else {
                    onPending = nil
                }
                let attempt = await Task.detached(priority: .userInitiated) {
                    CommandLineLocalSocket.request(
                        arguments, directory: directory,
                        window: sendsCommand
                            ? CommandLineLocalSocket.authorizationWindow
                            : CommandLineLocalSocket.frameWindow,
                        onPending: onPending)
                }.value
                switch attempt {
                case .replied(let reply):
                    output.standardOutput(reply.standardOutput)
                    output.standardError(reply.standardError)
                    return reply.exitCode
                case .busy(let message):
                    return unsentAnswer(message, invocation: invocation, output: output)
                case .notSent(let message):
                    // Nothing reached the app. A refresh can still run from the saved session;
                    // a command must not, because that would send it from the terminal instead.
                    if case .vehicles(json: _, refresh: true) = invocation { break }
                    return unsentAnswer(message, invocation: invocation, output: output)
                case .interrupted:
                    if case .send(let request, let json) = invocation {
                        output.write(unknownReport(command: request.command.identifier), json: json)
                        return CommandLineExit.unknownOutcome.rawValue
                    }
                    // The app took the request and stopped answering. Running the standalone
                    // refresh now would duplicate the provider calls it is still making.
                    output.writeError(L10n.text(
                        "The running Hisingen app did not answer the refresh. Quit Hisingen to refresh from the saved session."))
                    return CommandLineExit.failure.rawValue
                case .standalone:
                    break
                }
            case .help, .vehicles, .routines, .chargers, .exportSessions, .snapshot, .aiTools:
                break
            }
        }

        let session = liveSession ?? CommandLineSession()
        return await CommandLineRunner(directory: session, sender: session, output: output).run(invocation)
    }

    /// The answer for a request the app refused or never received. Nothing was dispatched, so
    /// the terminal reports `not-sent` and exits 5 — the documented "safe to retry" code, never
    /// an unknown result.
    @MainActor
    static func unsentAnswer(
        _ message: String, invocation: CommandLineInvocation, output: CommandLineOutput
    ) -> Int32 {
        switch invocation {
        case .send(let request, let json):
            output.write(
                CommandLineSendReport(status: .notSent, command: request.command.identifier, vin: nil,
                                      vehicle: nil, outcome: nil, message: message),
                json: json)
            return CommandLineExit.notSent.rawValue
        case .vehicles(json: _, refresh: true):
            output.writeError(message)
            return CommandLineExit.notSent.rawValue
        case .help, .vehicles, .routines, .chargers, .exportSessions, .snapshot, .aiTools:
            return CommandLineExit.failure.rawValue
        }
    }

    /// The answer when the app accepted a command and its result never came back.
    @MainActor
    static func unknownReport(command: String) -> CommandLineSendReport {
        CommandLineSendReport(
            status: .unknown, command: command, vin: nil, vehicle: nil, outcome: nil,
            message: L10n.text("The command outcome is unknown. Check the vehicle before retrying."))
    }
}
