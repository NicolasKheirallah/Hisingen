using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.CLI;

/// <summary>
/// Stable outcome codes for a command-line invocation. CLI-specific codes cover decisions made
/// before the authority is involved; the rest mirror the authority's verdict one-for-one.
/// </summary>
public enum CliDispatchStatus
{
    Rejected,
    ReadOnly,
    Duplicate,
    DeniedOptIn,
    DeniedCapability,
    DeniedScope,
    DeniedParameters,
    DeniedCooldown,
    DeniedConfirmation,
    Cancelled,
    TimedOut,
    TransportFailed,
    Delivered,
    Observed,
    /// <summary>Sent but not confirmed: the vehicle may have the command. Never reported as not sent.</summary>
    UnknownOutcome
}

/// <summary>One vehicle as the CLI's host knows it. This is read-only listing data, not a command target.</summary>
public sealed record CliVehicleReport(
    [property: JsonPropertyName("vin")] string Vin,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("brand")] string Brand = "",
    [property: JsonPropertyName("selected")] bool Selected = false,
    [property: JsonPropertyName("state")] string State = "cached",
    [property: JsonPropertyName("fetchedAt")] DateTimeOffset? FetchedAt = null,
    [property: JsonPropertyName("commands")] IReadOnlyDictionary<string, string>? Commands = null,
    [property: JsonPropertyName("reasons")] IReadOnlyDictionary<string, string>? Reasons = null,
    [property: JsonPropertyName("note")] string? Note = null);

/// <summary>The host's answer to a read-only <c>--refresh</c>.</summary>
public sealed record CliHostRefresh(
    IReadOnlyList<CliVehicleReport> Vehicles,
    string? Note = null);

/// <summary>
/// One saved command routine as the CLI lists it. It deliberately carries no target, account or
/// VIN: the source surface's routine payload is only the id, the name and the step count.
/// </summary>
public sealed record CliRoutineReport(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonIgnore] int StepCount)
{
    // The source surface encodes the step count as a string, so a script sees the same value.
    [JsonPropertyName("steps")]
    public string Steps => StepCount.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// One paired home charger. <c>Vin</c> is the vehicle the pairing belongs to; no credential,
/// token or endpoint is part of the listing.
/// </summary>
public sealed record CliChargerReport(
    [property: JsonPropertyName("chargerId")] string ChargerId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("vin")] string Vin);

/// <summary>The format an explicit charging-session export produces.</summary>
public enum CliExportFormat
{
    Csv,
    Json
}

/// <summary>What the host should export. A null VIN means the selected vehicle.</summary>
public sealed record CliSessionExportRequest(string? Vin, CliExportFormat Format);

/// <summary>
/// One charging session in the export shape. Location names, account ids and credentials are not
/// part of it; the export asks for a VIN explicitly instead of widening the listing.
/// </summary>
public sealed record CliChargingSession(
    string Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double EnergyKwh,
    double? WallboxEnergyKwh = null,
    double? Cost = null,
    string? Currency = null,
    double? TariffPricePerKwh = null,
    bool EnergyKnown = true,
    double? SpotCost = null,
    string? ChargerId = null);

/// <summary>
/// The read-only data the host injects beyond the vehicle list. Each member is a query the
/// dispatcher may run; none of them can reach the command authority or a transport.
/// </summary>
public sealed record CliReadSources(
    Func<IReadOnlyList<CliRoutineReport>>? Routines = null,
    Func<IReadOnlyList<CliChargerReport>>? Chargers = null,
    Func<CliSessionExportRequest, string>? ExportSessions = null);

/// <summary>
/// The read-only state the host injects. Read verbs never touch the command authority, the owner
/// verifier or a transport; a host with no selected car can still answer list/status/help.
/// </summary>
public sealed record CliHostState(
    IReadOnlyList<CliVehicleReport>? Vehicles = null,
    TripHistoryScope? Selected = null,
    Func<CancellationToken, Task<CliHostRefresh>>? Refresh = null,
    CliReadSources? ReadSources = null)
{
    public static CliHostState Empty { get; } = new(Array.Empty<CliVehicleReport>());
}

/// <summary>
/// The stable result of one invocation: a code, an optional receipt, a diagnostic sentence and
/// structured vehicle data for read-only listings. Write results carry no vehicle data. A
/// read-only result that is already a complete document (routines, chargers, an export) also
/// supplies <c>Output</c>, which the process-facing entry point prints verbatim.
/// </summary>
public readonly record struct CliDispatchResult(
    CliDispatchStatus Status,
    string ReceiptId,
    string Message,
    IReadOnlyList<CliVehicleReport>? Vehicles = null,
    string? Outcome = null,
    string? Output = null);

/// <summary>
/// Connects the parse-only CLI table to the single command authority and to host-supplied read
/// state. Parsing, confirmation and delivery all happen in-process through injected fakes or
/// adapters: the dispatcher never starts a process and never opens a network connection of its own.
/// Every write carries the explicit <c>--confirm</c> flag and is submitted to the authority with
/// confirmation required, pinned to the account and VIN selected for this invocation.
/// </summary>
public sealed class CliDispatcher
{
    private const string RemoteCommandsFeature = "remoteCommands";

    private static readonly IReadOnlyDictionary<string, CommandCase> WriteCases = BuildWriteCases();

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object gate = new();
    private readonly HashSet<string> inFlight = new(StringComparer.Ordinal);
    private readonly CommandAuthority authority;
    private readonly IOwnerVerifier verifier;
    private readonly ICommandTransport transport;
    private readonly TripHistoryScope? scope;
    private readonly Action<CommandRequest, CommandResult>? commandCompleted;
    private CliHostState hostState;

    /// <summary>
    /// A null scope is allowed for read-only invocations; every write is then refused before the
    /// verifier or transport is reached. When host state is omitted for a selected car, the same
    /// selected-scope semantics as the former convenience overload are retained.
    /// </summary>
    public CliDispatcher(
        CommandAuthority authority,
        IOwnerVerifier verifier,
        ICommandTransport? transport,
        TripHistoryScope? scope,
        CliHostState? hostState = null,
        Action<CommandRequest, CommandResult>? commandCompleted = null)
    {
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport),
            "A command transport is required for writes; read-only hosts can supply an inert one.");
        this.scope = scope;
        this.hostState = hostState ?? (scope is null
            ? CliHostState.Empty
            : new CliHostState(Array.Empty<CliVehicleReport>(), scope, null));
        this.commandCompleted = commandCompleted;
    }

    public TripHistoryScope? Scope => scope;

    public CliHostState HostState => hostState;

    /// <summary>
    /// Accepts the source's <c>vehicles</c> and <c>vehicles/list</c> spellings as the local
    /// <c>list</c> verb, leaving arguments untouched.
    /// </summary>
    public static string NormalizeCommandLine(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return commandLine;
        }

        var trimmed = commandLine.TrimStart();
        var split = trimmed.IndexOfAny([' ', '\t']);
        var head = split < 0 ? trimmed : trimmed[..split];
        var tail = split < 0 ? string.Empty : trimmed[split..];
        return head.Equals("vehicles", StringComparison.OrdinalIgnoreCase)
            || head.Equals("vehicles/list", StringComparison.OrdinalIgnoreCase)
            ? "list" + tail
            : commandLine;
    }

    /// <summary>Parses and dispatches a raw command line. A rejected parse never reaches a verifier.</summary>
    public Task<CliDispatchResult> DispatchAsync(string commandLine, CancellationToken cancellationToken = default)
    {
        var parsed = CliCommandTable.Parse(NormalizeCommandLine(commandLine));
        return parsed is CliParseResult.Accepted accepted
            ? DispatchAsync(accepted.Request, cancellationToken)
            : Task.FromResult(Outcome(CliDispatchStatus.Rejected, ((CliParseResult.Rejected)parsed).Message));
    }

    /// <summary>Dispatches an already parsed request. Reads use host state; writes are authorized.</summary>
    public async Task<CliDispatchResult> DispatchAsync(
        CliRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!request.Command.IsWrite)
        {
            return await ReadAsync(request, cancellationToken).ConfigureAwait(false);
        }

        // A terminal with no selected car can list vehicles but cannot address one with a write.
        if (scope is null)
        {
            return Outcome(CliDispatchStatus.DeniedScope, "No vehicle is selected.");
        }

        // Every write needs the explicit flag, checked before the authority so an unconfirmed
        // command cannot reach either the verifier or the transport.
        if (!request.CanExecute)
        {
            return Outcome(CliDispatchStatus.DeniedConfirmation, "Confirm the command with --confirm.");
        }

        if (!TryMatchVehicle(request.Vehicle, out var vehicleProblem))
        {
            return Outcome(CliDispatchStatus.DeniedScope, vehicleProblem);
        }

        if (!WriteCases.TryGetValue(request.Command.Name, out var command))
        {
            return Outcome(CliDispatchStatus.Rejected, $"Command \"{request.Command.Name}\" has no authority case.");
        }

        var key = $"{scope.Provider}|{scope.AccountId}|{scope.Vin}|{command}";
        lock (gate)
        {
            if (!inFlight.Add(key))
            {
                return Outcome(CliDispatchStatus.Duplicate, "The same command is already in progress.");
            }
        }

        try
        {
            var authorityRequest = new CommandRequest(
                command,
                scope,
                MapParameters(command, request),
                RemoteCommandsFeature,
                ProviderCommandCatalog.Binding(command)?.Capability ?? command.ToString(),
                RequiresConfirmation: true);
            var verdict = await authority.ExecuteAsync(
                authorityRequest, verifier, transport, cancellationToken).ConfigureAwait(false);
            commandCompleted?.Invoke(authorityRequest, verdict);
            var status = Translate(verdict.Status);
            return new CliDispatchResult(
                status, verdict.ReceiptId, FailureReason(status),
                Outcome: OutcomeFor(verdict));
        }
        finally
        {
            lock (gate)
            {
                inFlight.Remove(key);
            }
        }
    }

    /// <summary>Help built from the same table the parser and the write dispatcher use.</summary>
    public static string HelpText()
    {
        var lines = new List<string>
        {
            "Usage: hisingen cli vehicles [--json] [--refresh]",
            "       hisingen cli list [--json] [--refresh]",
            "       hisingen cli status",
            "       hisingen cli routines [--json]",
            "       hisingen cli chargers [--json]",
            "       hisingen cli export sessions [--vin <vin>] [--format csv|json]",
            "       hisingen cli send <command> [value] [--vin <vehicle>] [--confirm] [--json]",
            "       hisingen cli help"
        };
        lines.AddRange(CliCommandTable.Specs
            .Where(spec => spec.IsWrite)
            .Select(spec => "  " + spec.Name + " " + spec.Summary).Select(static line => line.TrimEnd()));
        return string.Join("\n", lines);
    }

    private async Task<CliDispatchResult> ReadAsync(
        CliRequest request, CancellationToken cancellationToken)
    {
        try
        {
            switch (request.Command.Name)
            {
                case "help":
                    return Outcome(CliDispatchStatus.ReadOnly, HelpText());
                case "status":
                    return Outcome(CliDispatchStatus.ReadOnly, StatusText());
                case "refresh":
                    return Outcome(CliDispatchStatus.ReadOnly, await RefreshAsync(cancellationToken).ConfigureAwait(false));
                case "routines":
                    return Routines(request);
                case "chargers":
                    return Chargers(request);
                case "export":
                    return ExportSessions(request);
                default:
                    var vehicles = request.Refresh
                        ? await RefreshedVehiclesAsync(cancellationToken).ConfigureAwait(false)
                        : VehicleList();
                    return new CliDispatchResult(
                        CliDispatchStatus.ReadOnly, string.Empty, ListText(vehicles), vehicles);
            }
        }
        catch (OperationCanceledException)
        {
            return Outcome(CliDispatchStatus.ReadOnly, "The read was cancelled.");
        }
        catch
        {
            // Exception text can hold a token, a path or a VIN: only a fixed sentence is printed.
            return Outcome(CliDispatchStatus.ReadOnly, "Read-only information is unavailable.");
        }
    }

    private CliDispatchResult Routines(CliRequest request)
    {
        var routines = hostState.ReadSources?.Routines?.Invoke()
            ?? Array.Empty<CliRoutineReport>();
        if (request.Json)
        {
            var json = JsonSerializer.Serialize(routines, ReadJsonOptions);
            return new CliDispatchResult(
                CliDispatchStatus.ReadOnly, string.Empty, json, Output: json);
        }

        var text = routines.Count == 0
            ? "No saved routines."
            : string.Join("\n", routines.Select(routine =>
                $"{routine.Name} ({routine.StepCount} steps)"));
        return Outcome(CliDispatchStatus.ReadOnly, text);
    }

    private CliDispatchResult Chargers(CliRequest request)
    {
        var chargers = hostState.ReadSources?.Chargers?.Invoke()
            ?? Array.Empty<CliChargerReport>();
        if (request.Json)
        {
            var json = JsonSerializer.Serialize(chargers, ReadJsonOptions);
            return new CliDispatchResult(
                CliDispatchStatus.ReadOnly, string.Empty, json, Output: json);
        }

        var text = chargers.Count == 0
            ? "No paired home chargers."
            : string.Join("\n", chargers.Select(charger =>
                $"{charger.Name} [{charger.Source}] -> {charger.Vin}"));
        return Outcome(CliDispatchStatus.ReadOnly, text);
    }

    private CliDispatchResult ExportSessions(CliRequest request)
    {
        var vin = string.IsNullOrWhiteSpace(request.Vehicle) ? scope?.Vin : request.Vehicle.Trim();
        if (string.IsNullOrWhiteSpace(vin))
        {
            return Outcome(CliDispatchStatus.Rejected, "No vehicle selected. Pass --vin <vin>.");
        }

        var format = string.Equals(request.Format, "json", StringComparison.OrdinalIgnoreCase)
            ? CliExportFormat.Json
            : CliExportFormat.Csv;
        var export = hostState.ReadSources?.ExportSessions;
        if (export is null)
        {
            return Outcome(CliDispatchStatus.ReadOnly, "Session export is unavailable in this session.");
        }

        var content = export(new CliSessionExportRequest(vin, format));
        return new CliDispatchResult(
            CliDispatchStatus.ReadOnly, string.Empty, content, Output: content);
    }

    private string StatusText()
    {
        var vehicles = VehicleList();
        if (vehicles.Count == 0)
        {
            return "No vehicle is set up in Hisingen. Sign in first.";
        }

        var selected = hostState.Selected is { } current
            ? vehicles.FirstOrDefault(vehicle =>
                string.Equals(vehicle.Vin, current.Vin, StringComparison.OrdinalIgnoreCase))?.Name
            : null;
        return $"{vehicles.Count} vehicle(s) set up. Selected: {Safe(selected ?? "none", vehicles)}.";
    }

    private async Task<string> RefreshAsync(CancellationToken cancellationToken)
    {
        var refresh = hostState.Refresh;
        if (refresh is null)
        {
            return "Refresh is unavailable in this session.";
        }

        var answer = await refresh(cancellationToken).ConfigureAwait(false);
        hostState = hostState with { Vehicles = answer.Vehicles };
        var vehicles = VehicleList();
        var note = Safe(answer.Note, vehicles);
        return vehicles.Count == 0
            ? "No vehicle is set up in Hisingen. Sign in first."
            : $"{vehicles.Count} vehicle(s) refreshed. {note}";
    }

    private async Task<IReadOnlyList<CliVehicleReport>> RefreshedVehiclesAsync(
        CancellationToken cancellationToken)
    {
        if (hostState.Refresh is { } refresh)
        {
            var answer = await refresh(cancellationToken).ConfigureAwait(false);
            hostState = hostState with { Vehicles = answer.Vehicles };
        }

        return VehicleList();
    }

    private IReadOnlyList<CliVehicleReport> VehicleList() =>
        hostState.Vehicles ?? Array.Empty<CliVehicleReport>();

    private static string ListText(IReadOnlyList<CliVehicleReport> vehicles)
    {
        if (vehicles.Count == 0)
        {
            return "No vehicle is set up in Hisingen. Sign in first.";
        }

        return string.Join("\n", vehicles.Select(TextForVehicle));
    }

    /// <summary>
    /// The human rendering of one vehicle: who it is, how old the answer is, what can be sent
    /// now, and the gate's own sentence for everything that cannot.
    /// </summary>
    private static string TextForVehicle(CliVehicleReport vehicle)
    {
        var lines = new List<string>();
        var heading = string.IsNullOrWhiteSpace(vehicle.Brand)
            ? $"{vehicle.Name} ({vehicle.Vin})"
            : $"{vehicle.Brand} — {vehicle.Name} ({vehicle.Vin})";
        if (vehicle.Selected)
        {
            heading += ", selected";
        }

        lines.Add(heading);
        lines.Add(vehicle.FetchedAt is { } fetchedAt
            ? "  " + vehicle.State + " (" + fetchedAt.ToLocalTime().ToString(
                "g", System.Globalization.CultureInfo.CurrentCulture) + ")"
            : "  " + vehicle.State);
        if (!string.IsNullOrWhiteSpace(vehicle.Note))
        {
            lines.Add("  " + vehicle.Note);
        }

        if (vehicle.Commands is { Count: > 0 } commands)
        {
            var ready = commands
                .Where(pair => string.Equals(pair.Value, "available", StringComparison.Ordinal))
                .Select(pair => pair.Key)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            if (ready.Length > 0)
            {
                lines.Add("  Ready: " + string.Join(", ", ready));
            }

            var byReason = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (identifier, state) in commands)
            {
                if (string.Equals(state, "available", StringComparison.Ordinal))
                {
                    continue;
                }

                var reason = vehicle.Reasons?.GetValueOrDefault(identifier) is { Length: > 0 } text
                    ? text
                    : state;
                if (!byReason.TryGetValue(reason, out var names))
                {
                    names = [];
                    byReason[reason] = names;
                }

                names.Add(identifier);
            }

            if (byReason.Count > 0)
            {
                lines.Add("  Blocked:");
                foreach (var (reason, names) in byReason)
                {
                    lines.Add("    " + reason);
                    lines.Add("      " + string.Join(
                        ", ", names.OrderBy(name => name, StringComparer.Ordinal)));
                }
            }
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Removes free-text ways to leak a secret or another car's VIN from a diagnostic line. Vehicle
    /// identities remain available in the structured listing the caller asked for.
    /// </summary>
    private static string Safe(string? text, IReadOnlyList<CliVehicleReport> vehicles)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "No additional detail.";
        }

        var value = text.Trim();
        if (value.Contains("eyJ", StringComparison.Ordinal)
            || value.Contains("Bearer ", StringComparison.OrdinalIgnoreCase)
            || value.Contains("token=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            return "No additional detail.";
        }

        foreach (var vehicle in vehicles)
        {
            if (!string.IsNullOrWhiteSpace(vehicle.Vin))
            {
                value = value.Replace(vehicle.Vin, "[vehicle]", StringComparison.OrdinalIgnoreCase);
            }
        }

        return value.Length <= 240 ? value : value[..240] + "…";
    }

    /// <summary>
    /// Accepts a full VIN, a VIN suffix or a vehicle name. A selection that resolves to a car
    /// other than the selected scope is refused before the verifier. An ambiguous name is a
    /// parameter problem, not a silent choice between cars.
    /// </summary>
    private bool TryMatchVehicle(string? requested, out string problem)
    {
        problem = "The command targets a different vehicle.";
        if (string.IsNullOrWhiteSpace(requested))
        {
            return true;
        }

        var wanted = requested.Trim();
        var vehicles = VehicleList();
        if (vehicles.Count == 0)
        {
            return MatchesText(scope!.Vin, wanted);
        }

        var matches = vehicles
            .Where(vehicle => MatchesText(vehicle.Vin, wanted)
                || MatchesText(vehicle.Name, wanted)
                || MatchesText(vehicle.Brand, wanted))
            .ToArray();
        if (matches.Length > 1)
        {
            problem = "The vehicle name matches more than one car. Use a VIN suffix.";
            return false;
        }

        if (matches.Length == 0)
        {
            problem = "No vehicle matches \"" + wanted + "\".";
            return false;
        }

        return string.Equals(matches[0].Vin, scope!.Vin, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesText(string candidate, string wanted, bool allowContains = true)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        if (string.Equals(candidate, wanted, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A short suffix such as "001" is not a vehicle selector; require a meaningful fragment.
        return allowContains
            && wanted.Length >= 3
            && candidate.Contains(wanted, StringComparison.OrdinalIgnoreCase);
    }

    private static string? OutcomeFor(CommandResult verdict) =>
        verdict.Status is CommandStatus.Delivered or CommandStatus.Observed
            ? verdict.Stage switch
            {
                ProviderCommandStage.Accepted => "accepted",
                ProviderCommandStage.Completed => "completed",
                _ => "delivered"
            }
            : null;

    private static CliDispatchResult Outcome(CliDispatchStatus status, string message) =>
        new(status, string.Empty, message);

    private static CliDispatchStatus Translate(CommandStatus status) => status switch
    {
        CommandStatus.Delivered => CliDispatchStatus.Delivered,
        CommandStatus.Observed => CliDispatchStatus.Observed,
        CommandStatus.DeniedOptIn => CliDispatchStatus.DeniedOptIn,
        CommandStatus.DeniedCapability => CliDispatchStatus.DeniedCapability,
        CommandStatus.DeniedScope => CliDispatchStatus.DeniedScope,
        CommandStatus.DeniedParameters => CliDispatchStatus.DeniedParameters,
        CommandStatus.DeniedCooldown => CliDispatchStatus.DeniedCooldown,
        CommandStatus.DeniedConfirmation => CliDispatchStatus.DeniedConfirmation,
        CommandStatus.Cancelled => CliDispatchStatus.Cancelled,
        CommandStatus.TimedOut => CliDispatchStatus.TimedOut,
        CommandStatus.TransportFailed => CliDispatchStatus.TransportFailed,
        CommandStatus.UnknownOutcome => CliDispatchStatus.UnknownOutcome,
        _ => CliDispatchStatus.Rejected
    };

    private static string FailureReason(CliDispatchStatus status) => status switch
    {
        CliDispatchStatus.Delivered => "The command was sent.",
        CliDispatchStatus.Observed => "The command was observed.",
        CliDispatchStatus.DeniedOptIn => "Remote commands are turned off.",
        CliDispatchStatus.DeniedCapability => "This vehicle does not allow that command.",
        CliDispatchStatus.DeniedScope => "The selected vehicle or account changed.",
        CliDispatchStatus.DeniedParameters => "The command has invalid values.",
        CliDispatchStatus.DeniedCooldown => "That command is cooling down. Try again later.",
        CliDispatchStatus.DeniedConfirmation => "The command needs explicit confirmation.",
        CliDispatchStatus.Cancelled => "The command was cancelled.",
        CliDispatchStatus.TimedOut => "The command timed out before delivery.",
        CliDispatchStatus.TransportFailed => "The command was not delivered.",
        CliDispatchStatus.UnknownOutcome => "The command may have reached the vehicle. It was not confirmed.",
        _ => string.Empty
    };

    private static Dictionary<string, CommandCase> BuildWriteCases()
    {
        // Find resolves source case names through the table's aliases, so all 33 cases map back
        // to their CLI identifier without a second hand-maintained list.
        var cases = new Dictionary<string, CommandCase>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var spec = CliCommandTable.Find(command.ToString());
            if (spec is { IsWrite: true })
            {
                cases[spec.Name] = command;
            }
        }

        return cases;
    }

    private static IReadOnlyDictionary<string, string> MapParameters(CommandCase command, CliRequest request)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in request.Arguments)
        {
            // VIN is scope, not a command parameter. Switches never appear in Arguments.
            if (!string.Equals(name, "vin", StringComparison.Ordinal))
            {
                // Charge-target cases validate against "percent". A caller spelling the
                // percentage as "soc" is normalized so the authority accepts it; location
                // creation keeps "soc" because its schema names that input "soc".
                var chargeTarget = command is CommandCase.SetChargeTarget
                    or CommandCase.UpdateChargeLocationMinimumSoc;
                var key = string.Equals(name, "soc", StringComparison.Ordinal) && chargeTarget
                    ? "percent"
                    : name;
                values[key] = value;
            }
        }

        var positionals = request.Positionals;
        void Put(string name, int index)
        {
            if (index < positionals.Count)
            {
                values[name] = positionals[index];
            }
        }

        // Switches never appear in Arguments, so each one is carried explicitly as a true/false value.
        var switches = request.Switches;
        switch (command)
        {
            case CommandCase.SetChargeTarget:
                Put("percent", 0);
                break;
            case CommandCase.SetAmpLimit:
                Put("amps", 0);
                break;
            case CommandCase.UpdateChargeLocationAmpLimit:
                Put("id", 0);
                Put("amps", 1);
                break;
            case CommandCase.UpdateChargeLocationMinimumSoc:
                Put("id", 0);
                Put("percent", 1);
                break;
            case CommandCase.StartEngine:
            case CommandCase.ScheduleOta:
                Put("minutes", 0);
                break;
            case CommandCase.CreateChargeLocationAtCar:
                Put("alias", 0);
                if (switches.Contains("no-optimised"))
                {
                    values["optimisedCharging"] = "false";
                }

                break;
            case CommandCase.UpdateChargeLocationAlias:
                Put("id", 0);
                Put("alias", 1);
                break;
            case CommandCase.SetChargeLocationOptimisedCharging:
                Put("id", 0);
                values["enabled"] = switches.Contains("off") ? "false" : "true";
                break;
            case CommandCase.DeleteChargeLocation:
            case CommandCase.DeleteClimateTimer:
                Put("id", 0);
                break;
            case CommandCase.SetGlobalChargeTimer:
            case CommandCase.SetClimateTimer:
                if (switches.Contains("inactive"))
                {
                    values["active"] = "false";
                }

                if (values.TryGetValue("start", out var start))
                {
                    var parts = start.Split(':');
                    if (parts.Length == 2
                        && int.TryParse(parts[0], out var hour)
                        && int.TryParse(parts[1], out var minute))
                    {
                        values["hour"] = hour.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        values["minute"] = minute.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                }

                break;
        }

        return values;
    }
}

/// <summary>
/// Renders and reads the explicit charging-session export. CSV and JSON carry the same fields;
/// neither includes a location name, an account id or a credential. The store's order is kept.
/// </summary>
public static class CliSessionExport
{
    public const string CsvHeader =
        "Date,Ended At,Duration (min),kWh Delivered,Charger Energy (kWh),Estimated Cost,Currency,"
        + "Energy Known,Spot Cost,Tariff Price (per kWh),Charger ID";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Render(IEnumerable<CliChargingSession> sessions, CliExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        return format == CliExportFormat.Json
            ? JsonSerializer.Serialize(sessions.Select(Document).ToArray(), JsonOptions)
            : Csv(sessions);
    }

    public static IReadOnlyList<CliChargingSession> Parse(IEnumerable<HistoryRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var sessions = new List<CliChargingSession>();
        foreach (var record in records)
        {
            if (TryParse(record) is { } session)
            {
                sessions.Add(session);
            }
        }

        return sessions;
    }

    private static string Csv(IEnumerable<CliChargingSession> sessions)
    {
        var builder = new StringBuilder(CsvHeader).Append('\n');
        foreach (var session in sessions)
        {
            var endedAt = session.EndedAt;
            var duration = endedAt is { } ended && ended > session.StartedAt
                ? (ended - session.StartedAt).TotalMinutes.ToString(
                    "0.0", CultureInfo.InvariantCulture)
                : string.Empty;
            var fields = new[]
            {
                Instant(session.StartedAt),
                endedAt is { } value ? Instant(value) : string.Empty,
                duration,
                Number(session.EnergyKwh, "0.###"),
                Number(session.WallboxEnergyKwh, "0.###"),
                Number(session.Cost, "0.00"),
                session.Currency ?? string.Empty,
                session.EnergyKnown ? "true" : "false",
                Number(session.SpotCost, "0.00"),
                Number(session.TariffPricePerKwh, "0.###"),
                session.ChargerId ?? string.Empty
            };
            builder.Append(string.Join(",", fields.Select(Field))).Append('\n');
        }

        return builder.ToString();
    }

    private static SessionDocument Document(CliChargingSession session) => new(
        session.Id,
        session.StartedAt,
        session.EndedAt,
        session.EnergyKwh,
        session.EnergyKnown,
        session.WallboxEnergyKwh,
        session.Cost,
        session.SpotCost,
        session.Currency,
        session.TariffPricePerKwh,
        session.ChargerId);

    private static CliChargingSession? TryParse(HistoryRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || InstantAt(root, "startedAt", "startDate") is not { } startedAt)
            {
                return null;
            }

            var energy = NumberAt(root, "energyKwh", "energyKWh", "kwhDelivered", "energy");
            if (energy is null
                && !string.Equals(Text(root, "source"), "vehicleTelemetry", StringComparison.Ordinal))
            {
                return null;
            }

            return new CliChargingSession(
                Text(root, "id") ?? record.Id.ToString(CultureInfo.InvariantCulture),
                startedAt,
                InstantAt(root, "endedAt", "endDate"),
                energy ?? 0,
                WallboxEnergyKwh: NumberAt(
                    root, "wallboxEnergyKwh", "chargerEnergyKwh", "measuredEnergyKwh"),
                Cost: NumberAt(root, "wallboxCost", "chargerCost")
                    ?? NumberAt(root, "storedCost", "cost"),
                Currency: Text(root, "currencySymbol", "currency"),
                TariffPricePerKwh: NumberAt(root, "tariffPricePerKwh"),
                EnergyKnown: BoolAt(root, "energyKwhKnown") ?? energy is not null,
                SpotCost: NumberAt(root, "spotCost"),
                ChargerId: Text(
                    root, "wallboxChargerID", "wallboxChargerId", "chargerId", "chargerID"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Instant(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(
            "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Number(double value, string format) =>
        value.ToString(format, CultureInfo.InvariantCulture);

    private static string Number(double? value, string format) =>
        value is { } number ? Number(number, format) : string.Empty;

    private static string Field(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    private static string? Text(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private static double? NumberAt(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number)
                && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static bool? BoolAt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static DateTimeOffset? InstantAt(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var at))
            {
                return at;
            }
        }

        return null;
    }

    private sealed record SessionDocument(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("startDate")] DateTimeOffset StartDate,
        [property: JsonPropertyName("endDate")] DateTimeOffset? EndDate,
        [property: JsonPropertyName("energyKwh")] double EnergyKwh,
        [property: JsonPropertyName("energyKnown")] bool EnergyKnown,
        [property: JsonPropertyName("wallboxEnergyKwh")] double? WallboxEnergyKwh,
        [property: JsonPropertyName("cost")] double? Cost,
        [property: JsonPropertyName("spotCost")] double? SpotCost,
        [property: JsonPropertyName("currencySymbol")] string? CurrencySymbol,
        [property: JsonPropertyName("tariffPricePerKwh")] double? TariffPricePerKwh,
        [property: JsonPropertyName("chargerId")] string? ChargerId);
}
