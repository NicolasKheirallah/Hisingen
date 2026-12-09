using System.Text;

namespace Hisingen.Domain;

/// <summary>
/// One command the command line can name. <c>Name</c> is the CLI identifier, <c>Summary</c> is
/// its usage fragment and <c>ArgumentNames</c> are the named <c>--key value</c> options it reads;
/// positional values are described in the summary. <c>MinimumPositionals</c> is -1 when every
/// declared positional is required, or the smallest count a command accepts.
/// </summary>
public sealed record CliCommandSpec(
    string Name,
    string Summary,
    IReadOnlyList<string> ArgumentNames,
    bool RequiresExplicitAuthorization,
    bool IsWrite,
    IReadOnlyList<string>? PositionalNames = null,
    int MinimumPositionals = -1);

/// <summary>A parsed invocation. Building this value never runs, sends or authorizes a command.</summary>
public sealed record CliRequest(
    CliCommandSpec Command,
    IReadOnlyDictionary<string, string> Arguments,
    IReadOnlySet<string> Switches,
    IReadOnlyList<string> Positionals)
{
    public string? Vehicle => Arguments.TryGetValue("vin", out var vin) ? vin : null;

    public bool Confirmed => Switches.Contains("confirm");

    public bool Json => Switches.Contains("json");

    public bool Refresh => Switches.Contains("refresh");

    /// <summary>The raw <c>--format</c> value, if the command reads one.</summary>
    public string? Format => Arguments.TryGetValue("format", out var format) ? format : null;

    /// <summary>
    /// A write is executable only when its spec demands explicit authorization and the caller
    /// supplied the confirmation flag. Read-only commands need no confirmation.
    /// </summary>
    public bool CanExecute => !Command.RequiresExplicitAuthorization || Confirmed;
}

/// <summary>Either a request to hand to an executor, or the reason no request was produced.</summary>
public abstract record CliParseResult
{
    public sealed record Accepted(CliRequest Request) : CliParseResult;

    public sealed record Rejected(string Message) : CliParseResult;
}

/// <summary>
/// The command specification table and a pure parser, ported from
/// <c>Sources/Hisingen/CLI/CommandLineCommandTable.swift</c>. Parsing is deliberately separate
/// from dispatch: it produces a <see cref="CliRequest"/> and nothing else.
/// </summary>
public static class CliCommandTable
{
    // Identifiers, usage fragments and option names follow the Swift table. Every one of these
    // 33 entries is a vehicle write, so each requires the explicit-authorization flag.
    private static readonly CliCommandSpec[] WriteSpecs =
    [
        new("start-climate", "[--temperature <°C>]", ["temperature"], true, true),
        new("stop-climate", "", [], true, true),
        new("start-precleaning", "", [], true, true),
        new("stop-precleaning", "", [], true, true),
        new("lock", "", [], true, true),
        new("lock-reduced-guard", "", [], true, true),
        new("unlock", "", [], true, true),
        new("unlock-trunk", "", [], true, true),
        new("open-tailgate", "", [], true, true),
        new("close-tailgate", "", [], true, true),
        new("open-windows", "", [], true, true),
        new("close-windows", "", [], true, true),
        new("flash-lights", "", [], true, true),
        new("honk-flash", "", [], true, true),
        new("honk-horn", "", [], true, true),
        new("set-charge-target", "<percent>", [], true, true, ["percent"]),
        new("set-amp-limit", "<amps>", [], true, true, ["amps"]),
        new("start-charge-override", "", [], true, true),
        new("stop-charge-override", "", [], true, true),
        new("set-charge-timer", "--start <HH:MM> --stop <HH:MM> [--weekdays mon,tue] [--inactive]",
            ["start", "stop", "weekdays", "inactive"], true, true),
        new("set-climate-timer", "--start <HH:MM> --stop <HH:MM> [--weekdays mon,tue] [--inactive]",
            ["start", "stop", "weekdays", "inactive"], true, true),
        new("delete-climate-timer", "<id>", [], true, true, ["id"]),
        new("schedule-ota", "<minutes>", [], true, true, ["minutes"]),
        new("install-ota", "", [], true, true),
        new("cancel-ota", "", [], true, true),
        new("create-charge-location", "<name> [--amps <amps>] [--soc <percent>] [--no-optimised]",
            ["amps", "soc", "no-optimised"], true, true, ["alias"]),
        new("rename-charge-location", "<id> <name>", [], true, true, ["id", "alias"]),
        new("set-location-amp-limit", "<id> <amps>", [], true, true, ["id", "amps"]),
        new("set-location-min-soc", "<id> <percent>", [], true, true, ["id", "percent"]),
        new("set-location-optimised-charging", "<id> [--off]", ["off"], true, true, ["id"]),
        new("delete-charge-location", "<id>", [], true, true, ["id"]),
        new("start-engine", "<minutes>", [], true, true, ["minutes"]),
        new("stop-engine", "", [], true, true),
    ];

    // The source surface reads vehicles, help, routines, chargers and an export without sending
    // anything. `list` remains the native spelling of `vehicles`; status and refresh stay as
    // read-only names for the native surface as well. Export's target is optional and defaults to
    // `sessions`, matching the source parser.
    private static readonly CliCommandSpec[] ReadSpecs =
    [
        new("status", "", [], false, false),
        new("refresh", "", [], false, false),
        new("list", "[--json] [--refresh]", [], false, false),
        new("vehicles", "[--json] [--refresh]", [], false, false),
        new("routines", "[--json]", [], false, false),
        new("chargers", "[--json]", [], false, false),
        new("export", "sessions [--format csv|json] [--vin <vin>]", ["format"], false, false,
            ["target"], 0),
        new("help", "", [], false, false),
    ];

    public static IReadOnlyList<CliCommandSpec> Specs { get; } = WriteSpecs.Concat(ReadSpecs).ToArray();

    // Read by every invocation, as in the Swift parser's invocationOptions.
    private static readonly IReadOnlySet<string> GlobalOptions = new HashSet<string>(StringComparer.Ordinal)
    {
        "vin", "json", "confirm", "refresh",
    };

    // Options that are switches rather than --key value pairs.
    private static readonly IReadOnlySet<string> SwitchNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "json", "confirm", "refresh", "inactive", "off", "no-optimised",
    };

    // Source RemoteCommand case names whose camel case does not reduce to the CLI identifier
    // by simple case/hyphen folding (for example honkAndFlash -> honk-flash).
    private static readonly Dictionary<string, string> CaseAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["honkAndFlash"] = "honk-flash",
        ["startPreCleaning"] = "start-precleaning",
        ["stopPreCleaning"] = "stop-precleaning",
        ["unlockTrunk"] = "unlock-trunk",
        ["setChargeTarget"] = "set-charge-target",
        ["setAmpLimit"] = "set-amp-limit",
        ["startChargingOverride"] = "start-charge-override",
        ["stopChargingOverride"] = "stop-charge-override",
        ["setGlobalChargeTimer"] = "set-charge-timer",
        ["scheduleOTA"] = "schedule-ota",
        ["installOTANow"] = "install-ota",
        ["cancelOTA"] = "cancel-ota",
        ["createChargeLocationAtCar"] = "create-charge-location",
        ["updateChargeLocationAlias"] = "rename-charge-location",
        ["updateChargeLocationAmpLimit"] = "set-location-amp-limit",
        ["updateChargeLocationMinimumSoc"] = "set-location-min-soc",
        ["setChargeLocationOptimisedCharging"] = "set-location-optimised-charging",
        // The source surface also names the read alias this way.
        ["vehicles/list"] = "list"
    };

    /// <summary>
    /// Finds a spec by its CLI name. Case, hyphens and underscores are ignored so both
    /// <c>start-climate</c> and the <c>startClimate</c> case name resolve to the same command.
    /// </summary>
    public static CliCommandSpec? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var wanted = Normalize(CaseAliases.GetValueOrDefault(name, name));
        return string.IsNullOrEmpty(wanted)
            ? null
            : Specs.FirstOrDefault(spec => Normalize(spec.Name) == wanted);
    }

    /// <summary>Splits a command line and parses it. No command is dispatched here.</summary>
    public static CliParseResult Parse(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        if (commandLine.Length > 8_192)
        {
            return new CliParseResult.Rejected("The command line is too long.");
        }

        var tokens = Tokenize(commandLine, out var complete);
        return complete
            ? Parse(tokens)
            : new CliParseResult.Rejected("The command line has an unmatched quote.");
    }

    /// <summary>Parses an already tokenized command line. No command is dispatched here.</summary>
    public static CliParseResult Parse(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0 || string.IsNullOrWhiteSpace(tokens[0]))
        {
            return new CliParseResult.Rejected("Name the command to run.");
        }

        var spec = Find(tokens[0]);
        if (spec is null)
        {
            return new CliParseResult.Rejected($"Unknown command \"{tokens[0]}\".");
        }

        var allowed = new HashSet<string>(spec.ArgumentNames, StringComparer.Ordinal);
        allowed.UnionWith(GlobalOptions);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var switches = new HashSet<string>(StringComparer.Ordinal);
        var positionals = new List<string>();

        for (var index = 1; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length <= 2)
            {
                positionals.Add(token);
                continue;
            }

            var body = token[2..];
            var separator = body.IndexOf('=');
            var name = separator < 0 ? body : body[..separator];
            if (name.Length == 0 || !allowed.Contains(name))
            {
                return new CliParseResult.Rejected($"Unknown argument \"--{name}\" for \"{spec.Name}\".");
            }

            if (values.ContainsKey(name) || switches.Contains(name))
            {
                return new CliParseResult.Rejected($"Duplicate argument \"--{name}\".");
            }

            if (SwitchNames.Contains(name))
            {
                if (separator >= 0)
                {
                    return new CliParseResult.Rejected($"\"--{name}\" is a switch and takes no value.");
                }

                switches.Add(name);
                continue;
            }

            string value;
            if (separator >= 0)
            {
                value = body[(separator + 1)..];
            }
            else
            {
                if (index + 1 >= tokens.Count || tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return new CliParseResult.Rejected($"\"--{name}\" needs a value.");
                }

                value = tokens[++index];
            }

            values.Add(name, value);
        }

        var expectedPositionals = spec.PositionalNames?.Count ?? 0;
        var minimumPositionals = spec.MinimumPositionals >= 0
            ? Math.Min(spec.MinimumPositionals, expectedPositionals)
            : expectedPositionals;
        if (positionals.Count < minimumPositionals || positionals.Count > expectedPositionals)
        {
            return new CliParseResult.Rejected(positionals.Count < minimumPositionals
                ? $"\"{spec.Name}\" needs {minimumPositionals} positional value(s)."
                : $"\"{spec.Name}\" accepts {expectedPositionals} positional value(s).");
        }

        if (spec.Name == "export")
        {
            var target = positionals.Count > 0 ? positionals[0] : "sessions";
            if (!target.Equals("sessions", StringComparison.OrdinalIgnoreCase))
            {
                return new CliParseResult.Rejected(
                    $"Unsupported export target \"{target}\". Use \"sessions\".");
            }

            var format = values.TryGetValue("format", out var requestedFormat) ? requestedFormat : "csv";
            if (!format.Equals("csv", StringComparison.OrdinalIgnoreCase)
                && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
            {
                return new CliParseResult.Rejected(
                    $"Unsupported export format \"{format}\". Use \"csv\" or \"json\".");
            }
        }

        return new CliParseResult.Accepted(new CliRequest(spec, values, switches, positionals));
    }

    private static string Normalize(string name) =>
        new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static IReadOnlyList<string> Tokenize(string commandLine, out bool complete)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var started = false;

        foreach (var character in commandLine)
        {
            if (character == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (char.IsWhiteSpace(character) && !quoted)
            {
                if (started)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    started = false;
                }
            }
            else
            {
                current.Append(character);
                started = true;
            }
        }

        if (started)
        {
            tokens.Add(current.ToString());
        }

        complete = !quoted;
        return tokens;
    }
}
