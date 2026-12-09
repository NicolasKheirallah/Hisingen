using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Automation;

/// <summary>
/// The command path behind <see cref="CommandRouter.DispatchAsync"/>. Passing the method group
/// keeps the host on exactly the same authority, grant and receipt gates as every other entry point.
/// </summary>
public delegate Task<CommandResult> CommandDispatchDelegate(
    CommandRequest request,
    IOwnerVerifier verifier,
    IProviderCommandSink sink,
    Func<CommandRequest, bool>? variantSupported = null,
    CancellationToken cancellationToken = default);

/// <summary>A shorter seam for callers that already own the verifier, sink and provider binding.</summary>
public delegate Task<CommandResult> SimpleCommandDispatchDelegate(
    CommandCase command, TripHistoryScope scope);

/// <summary>
/// Remembers which occurrences already went out. A claim is written before the send, so a crash
/// in the middle of dispatch cannot let the same occurrence fire again on relaunch.
/// </summary>
public interface IAutomationOccurrenceLedger
{
    bool TryClaim(string key, DateTimeOffset at, bool safeToRepeat);

    bool Contains(string key);

    bool Release(string key);
}

/// <summary>A ledger for one process. Callers that need relaunch safety use the SQLite ledger.</summary>
public sealed class InMemoryAutomationOccurrenceLedger : IAutomationOccurrenceLedger
{
    private readonly Dictionary<string, (DateTimeOffset At, bool SafeToRepeat)> keys = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public bool TryClaim(string key, DateTimeOffset at, bool safeToRepeat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (gate)
        {
            Prune(at);
            if (keys.ContainsKey(key))
            {
                return false;
            }

            keys.Add(key, (at, safeToRepeat));
            return true;
        }
    }

    public bool Contains(string key)
    {
        lock (gate)
        {
            return keys.ContainsKey(key);
        }
    }

    /// <summary>Only an idempotent occurrence may be released for a retry.</summary>
    public bool Release(string key)
    {
        lock (gate)
        {
            if (!keys.TryGetValue(key, out var claim) || !claim.SafeToRepeat)
            {
                return false;
            }

            return keys.Remove(key);
        }
    }

    private void Prune(DateTimeOffset at)
    {
        var stale = keys
            .Where(pair => at - pair.Value.At > AutomationHost.OccurrenceRetention)
            .Select(pair => pair.Key).ToArray();
        foreach (var key in stale)
        {
            keys.Remove(key);
        }

        if (keys.Count > AutomationHost.MaxTrackedOccurrences)
        {
            var oldest = keys.OrderBy(pair => pair.Value.At)
                .Take(keys.Count - AutomationHost.MaxTrackedOccurrences)
                .Select(pair => pair.Key).ToArray();
            foreach (var key in oldest)
            {
                keys.Remove(key);
            }
        }
    }
}

/// <summary>Durable occurrence ledger. Keys survive a crash or a relaunch.</summary>
public sealed class SqliteAutomationOccurrenceLedger : IAutomationOccurrenceLedger
{
    private const int ApplicationId = 0x414F4343;
    private const int SchemaVersion = 1;
    private readonly string connectionString;

    public SqliteAutomationOccurrenceLedger(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(filePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 5,
            Pooling = false
        };

        using var connection = OpenConnection(options.ToString());
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            var applicationId = ReadPragma(command, "application_id");
            var version = ReadPragma(command, "user_version");
            if (applicationId == 0 && version == 0)
            {
                command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
                if (command.ExecuteScalar() is not 0L)
                {
                    throw new InvalidDataException("The file already contains a different database.");
                }

                command.CommandText = FormattableString.Invariant($"""
                    CREATE TABLE automation_occurrences (
                        occurrence_key TEXT PRIMARY KEY,
                        fired_ticks INTEGER NOT NULL,
                        safe_repeat INTEGER NOT NULL CHECK (safe_repeat IN (0, 1))
                    ) STRICT;
                    PRAGMA application_id = {ApplicationId};
                    PRAGMA user_version = {SchemaVersion};
                    """);
                command.ExecuteNonQuery();
            }
            else if (applicationId != ApplicationId || version != SchemaVersion)
            {
                throw new InvalidDataException("This automation occurrence database has an unsupported format or version.");
            }

            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The automation occurrence database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The automation occurrence database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
    }

    public bool TryClaim(string key, DateTimeOffset at, bool safeToRepeat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO automation_occurrences
                (occurrence_key, fired_ticks, safe_repeat)
            VALUES ($key, $at, $safe)
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$at", at.UtcTicks);
        command.Parameters.AddWithValue("$safe", safeToRepeat ? 1 : 0);
        var claimed = command.ExecuteNonQuery() == 1;

        // Bounded retention: a crashed shell does not leave years of keys behind.
        using (var cleanup = connection.CreateCommand())
        {
            cleanup.CommandText = "DELETE FROM automation_occurrences WHERE fired_ticks < $cutoff";
            cleanup.Parameters.AddWithValue("$cutoff", at.UtcTicks - AutomationHost.OccurrenceRetention.Ticks);
            cleanup.ExecuteNonQuery();
        }

        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM automation_occurrences";
            var total = count.ExecuteScalar() is long value ? value : 0;
            if (total > AutomationHost.MaxTrackedOccurrences)
            {
                using var trim = connection.CreateCommand();
                trim.CommandText = """
                    DELETE FROM automation_occurrences WHERE occurrence_key IN (
                        SELECT occurrence_key FROM automation_occurrences
                        ORDER BY fired_ticks LIMIT $excess)
                    """;
                trim.Parameters.AddWithValue("$excess", total - AutomationHost.MaxTrackedOccurrences);
                trim.ExecuteNonQuery();
            }
        }

        return claimed;
    }

    public bool Contains(string key)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM automation_occurrences WHERE occurrence_key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Only an idempotent occurrence may be released for a retry.</summary>
    public bool Release(string key)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM automation_occurrences
            WHERE occurrence_key = $key AND safe_repeat = 1
            """;
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteNonQuery() == 1;
    }

    private static long ReadPragma(SqliteCommand command, string name)
    {
        command.CommandText = $"PRAGMA {name}";
        return command.ExecuteScalar() is long value
            ? value
            : throw new InvalidDataException($"The automation occurrence database has an unreadable {name}.");
    }

    private static SqliteConnection OpenConnection(string options)
    {
        var connection = new SqliteConnection(options);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

/// <summary>What one dispatch through the host ended as.</summary>
public readonly record struct AutomationDispatchOutcome(
    AutomationDispatch Dispatch,
    CommandStatus Status,
    string ReceiptId,
    string OccurrenceKey,
    bool Sent,
    bool Suppressed,
    bool SafeToRepeat,
    string Reason = "");

/// <summary>
/// The result of a manual run-now. A gate that refuses before sending keeps the readiness reason,
/// so the editor can name a missing capability, grant, selection or consent instead of claiming
/// the trigger was not due.
/// </summary>
public readonly record struct AutomationRunNowResult(
    bool Sent,
    AutomationRuleReadiness Readiness,
    AutomationDispatchOutcome? Outcome,
    string Reason)
{
    public static AutomationRunNowResult Refused(AutomationRuleReadiness readiness, string reason) =>
        new(false, readiness, null, reason);
}

/// <summary>The dispatches an evaluation produced and the outcomes the host recorded for them.</summary>
public sealed record AutomationHostReport(
    IReadOnlyList<AutomationDispatch> Due,
    IReadOnlyList<AutomationDispatchOutcome> Outcomes,
    bool Stopped,
    int StoppedAtIndex)
{
    public bool DeliveredAll => Outcomes.Count > 0 && Outcomes.All(outcome => outcome.Sent);
}

/// <summary>A single evaluation, bundled so <see cref="AutomationHost.Evaluate(AutomationHostEvaluation)"/>
/// reads as one call with the context injected by the caller.</summary>
public sealed record AutomationHostEvaluation(
    IReadOnlyList<AutomationRule> Rules,
    AutomationContext Context,
    DateTimeOffset Now);

/// <summary>A routine run and the host receipts for each step, for the Plan/Controls report surface.</summary>
public sealed record RoutineRunReport(
    string RoutineId,
    RoutineReport Report,
    IReadOnlyList<AutomationDispatchOutcome> Outcomes)
{
    public bool Completed => Report.Outcome == RoutineOutcome.Completed && Outcomes.All(outcome => outcome.Sent);
}

/// <summary>A vehicle skipped by a broadcast, with the reason the UI can show.</summary>
public readonly record struct BroadcastSkip(AutomationTarget Target, string Reason);

/// <summary>Per-vehicle outcomes of a broadcast, plus the vehicles that were deliberately skipped.</summary>
public sealed record BroadcastReport(
    IReadOnlyList<AutomationDispatchOutcome> Outcomes,
    IReadOnlyList<BroadcastSkip> Skipped)
{
    public int SentCount => Outcomes.Count(outcome => outcome.Sent);

    public bool DeliveredAll => Skipped.Count == 0 && Outcomes.Count > 0 && Outcomes.All(outcome => outcome.Sent);
}

/// <summary>
/// Turns engine dispatches into real command sends. The occurrence key is claimed before the
/// dispatcher runs, and a refusal stops the rest of the current evaluation or routine.
/// </summary>
public sealed class AutomationHost : IAutomationSink
{
    /// <summary>
    /// Source <c>AutomationCommandPolicy.isSafeToRepeat</c>: repeating these leaves the car in the
    /// same state, so a released claim may be retried after an unclear failure.
    /// </summary>
    public static readonly IReadOnlySet<CommandCase> SafeRepeatCommands = new HashSet<CommandCase>
    {
        CommandCase.Lock,
        CommandCase.CloseWindows,
        CommandCase.StartClimate,
        CommandCase.StopClimate,
        CommandCase.StartPreCleaning,
        CommandCase.StopPreCleaning,
        CommandCase.StartChargingOverride,
        CommandCase.StopChargingOverride
    };

    private readonly CommandDispatchDelegate? fullDispatch;
    private readonly SimpleCommandDispatchDelegate? simpleDispatch;
    private readonly TripHistoryScope scope;
    private readonly IOwnerVerifier? verifier;
    private readonly IProviderCommandSink? sink;
    private readonly Func<CommandRequest, bool>? variantSupported;
    private readonly Func<DateTimeOffset> now;
    private readonly IAutomationOccurrenceLedger occurrences;
    private readonly Func<AutomationDispatch, string>? occurrenceKeySelector;
    private readonly object stateGate = new();
    private readonly List<AutomationDispatchOutcome> outcomes = [];
    private bool stopped;
    private int stoppedAtIndex = -1;

    /// <summary>Older occurrence claims are pruned on the next claim in either ledger.</summary>
    public static readonly TimeSpan OccurrenceRetention = TimeSpan.FromDays(7);

    /// <summary>Cap on tracked occurrence keys in both the in-process and durable ledgers.</summary>
    public const int MaxTrackedOccurrences = 4096;

    public AutomationHost(
        CommandDispatchDelegate dispatch,
        TripHistoryScope scope,
        IOwnerVerifier verifier,
        IProviderCommandSink sink,
        IAutomationOccurrenceLedger? occurrences = null,
        Func<CommandRequest, bool>? variantSupported = null,
        Func<DateTimeOffset>? now = null,
        Func<AutomationDispatch, string>? occurrenceKeySelector = null)
    {
        fullDispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        this.scope = scope ?? throw new ArgumentNullException(nameof(scope));
        this.verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
        this.variantSupported = variantSupported;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.occurrences = occurrences ?? new InMemoryAutomationOccurrenceLedger();
        this.occurrenceKeySelector = occurrenceKeySelector;
    }

    public AutomationHost(
        SimpleCommandDispatchDelegate dispatch,
        TripHistoryScope scope,
        IAutomationOccurrenceLedger? occurrences = null,
        Func<DateTimeOffset>? now = null,
        Func<AutomationDispatch, string>? occurrenceKeySelector = null)
    {
        simpleDispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        this.scope = scope ?? throw new ArgumentNullException(nameof(scope));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.occurrences = occurrences ?? new InMemoryAutomationOccurrenceLedger();
        this.occurrenceKeySelector = occurrenceKeySelector;
    }

    public IReadOnlyList<AutomationDispatchOutcome> Outcomes
    {
        get
        {
            lock (stateGate)
            {
                return outcomes.ToArray();
            }
        }
    }

    public bool IsStopped
    {
        get
        {
            lock (stateGate)
            {
                return stopped;
            }
        }
    }

    /// <summary>Starts a fresh evaluation or routine, clearing the refusal and outcome history.</summary>
    public void Reset()
    {
        lock (stateGate)
        {
            stopped = false;
            stoppedAtIndex = -1;
            outcomes.Clear();
        }
    }

    private (IReadOnlyList<AutomationDispatchOutcome> Outcomes, bool Stopped, int StoppedAtIndex) Snapshot()
    {
        lock (stateGate)
        {
            return (outcomes.ToArray(), stopped, stoppedAtIndex);
        }
    }

    /// <summary>
    /// Occurrence identity. An engine dispatch carries a stable key for its day, so a relaunch that
    /// re-evaluates the occurrence claims the same key. Otherwise the default identity is one
    /// dispatch of one command of one rule at one instant.
    /// </summary>
    public static string OccurrenceKey(AutomationDispatch dispatch) =>
        dispatch.OccurrenceKey is { Length: > 0 } stable
            ? stable
            : $"{dispatch.RuleId}|{dispatch.Reason}|{(int)dispatch.Command}|{dispatch.At.UtcTicks}";

    public static bool IsSafeToRepeat(CommandCase command) => SafeRepeatCommands.Contains(command);

    /// <summary>
    /// Runs the pure engine with this host as its only side effect. The engine's sink is synchronous,
    /// so each dispatch is completed before the next rule is considered.
    /// </summary>
    public AutomationHostReport Evaluate(AutomationHostEvaluation context) =>
        Evaluate(context.Rules, context.Context, context.Now);

    public AutomationHostReport Evaluate(IReadOnlyList<AutomationRule> rules, AutomationContext context) =>
        Evaluate(rules, context, now());

    /// <summary>Evaluates with the shell's capability/grant snapshot injected directly.</summary>
    public AutomationHostReport Evaluate(
        IReadOnlyList<AutomationRule> rules, AutomationCapabilitySnapshot session, DateTimeOffset now) =>
        Evaluate(rules, AutomationContext.ForSession(session), now);

    public AutomationHostReport Evaluate(
        IReadOnlyList<AutomationRule> rules, AutomationContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);
        Reset();
        var priorDays = rules.Select(rule => rule.LastFiredDay).ToArray();
        var forwarding = Forward(context);
        var due = AutomationEngine.Evaluate(rules, forwarding, now);
        var snapshot = Snapshot();
        for (var index = 0; index < due.Count && index < snapshot.Outcomes.Count; index++)
        {
            var outcome = snapshot.Outcomes[index];
            if (!outcome.Sent && !outcome.Suppressed && outcome.SafeToRepeat)
            {
                var ruleIndex = rules.Select((rule, position) => (rule, position))
                    .FirstOrDefault(item => item.rule.Id == due[index].RuleId).position;
                if (ruleIndex >= 0 && ruleIndex < priorDays.Length)
                {
                    rules[ruleIndex].LastFiredDay = priorDays[ruleIndex];
                }
            }
        }

        return new AutomationHostReport(due, snapshot.Outcomes, snapshot.Stopped, snapshot.StoppedAtIndex);
    }

    /// <summary>
    /// Dispatches one rule now on the reader's request, ignoring only its trigger. Authorization,
    /// capability, grant, confirmation and command-risk gates still decide; a refusal carries that
    /// real readiness reason. The occurrence key is unique to this run, so a scheduled occurrence
    /// is neither claimed nor closed.
    /// </summary>
    public async Task<AutomationRunNowResult> RunNowAsync(
        AutomationRule rule, AutomationContext context, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(context);
        Reset();
        var readiness = AutomationEngine.Readiness(rule, context);
        if (!readiness.CanRun)
        {
            return AutomationRunNowResult.Refused(readiness, ReadinessReason(readiness));
        }

        var dispatch = AutomationEngine.ForcedDispatch(rule, context, at);
        if (dispatch is not { } due)
        {
            return AutomationRunNowResult.Refused(
                new AutomationRuleReadiness(false, AutomationRuleBlock.InvalidRule, "not a runnable rule"),
                "This rule type is not sent by run now.");
        }

        var outcome = await DispatchAsync(due, cancellationToken).ConfigureAwait(false);
        var reason = string.IsNullOrWhiteSpace(outcome.Reason)
            ? outcome.Status.ToString()
            : outcome.Reason;
        return new AutomationRunNowResult(outcome.Sent, readiness, outcome, reason);
    }

    /// <summary>A stable human reason for a refused run, matching the editor's disabled copy.</summary>
    public static string ReadinessReason(AutomationRuleReadiness readiness) => readiness.Block switch
    {
        AutomationRuleBlock.RuleDisabled => "the rule is switched off",
        AutomationRuleBlock.InvalidRule => "the rule is not valid: " + readiness.Detail,
        AutomationRuleBlock.NotAuthorized => "allow automations, remote consent and a live sign-in are required",
        AutomationRuleBlock.NoSelectedVehicle => "select a vehicle first",
        AutomationRuleBlock.TargetNotSelected => "select this rule's vehicle first",
        AutomationRuleBlock.MissingCapability => "the vehicle does not report this command",
        AutomationRuleBlock.MissingGrant => "the account has no write grant for this command",
        AutomationRuleBlock.InteractiveCommand => "this command needs a confirmation an unattended rule cannot answer",
        AutomationRuleBlock.OwnerConfirmationRequired => "the rule needs its one-time confirmation",
        AutomationRuleBlock.FleetOptInMissing => "turn on the fleet opt-in and select at least one vehicle",
        AutomationRuleBlock.NoOptedInVehicle => "no opted-in vehicle is connected",
        _ => "the rule cannot run right now"
    };

    /// <summary>Runs an ordered routine with the host as its sink, starting from a clean outcome set.</summary>
    public RoutineReport RunRoutine(
        Routine routine, DateTimeOffset at, Func<CommandCase, bool>? capabilityCheck = null)
    {
        ArgumentNullException.ThrowIfNull(routine);
        Reset();
        return routine.Run(this, at, capabilityCheck);
    }

    /// <summary>Runs an ordered routine under the same opt-in, capability and owner gates as a rule.</summary>
    public RoutineReport RunRoutine(Routine routine, DateTimeOffset at, AutomationContext context)
    {
        ArgumentNullException.ThrowIfNull(routine);
        ArgumentNullException.ThrowIfNull(context);
        Reset();
        return routine.Run(this, at, context);
    }

    /// <summary>
    /// Public run API for the Plan/Controls routine editor. Carries the saved id into the report so
    /// the UI can pair a run with the row the owner clicked.
    /// </summary>
    public RoutineRunReport RunRoutine(
        RoutineDefinition definition, AutomationContext context, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);
        Reset();
        if (!definition.IsValid(out var reason))
        {
            return new RoutineRunReport(
                definition.Id,
                new RoutineReport(definition.Name, RoutineOutcome.Declined, definition.Steps.Count, [], -1, reason),
                []);
        }

        var report = definition.ToRoutine().Run(this, at, context);
        return new RoutineRunReport(definition.Id, report, Outcomes);
    }

    /// <summary>
    /// Sends one command to every vehicle named by an authored broadcast rule. Both the rule's
    /// fleet opt-in and each vehicle's own opt-in are required; a vehicle without a live capability
    /// and write grant is skipped rather than sent through the selected-car path.
    /// </summary>
    public async Task<BroadcastReport> BroadcastAsync(
        AutomationRule rule,
        IReadOnlyList<AutomationTarget> targets,
        AutomationContext context,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(context);
        Reset();

        var skipped = new List<BroadcastSkip>();
        if (!AutomationRuleValidator.TryValidate(rule, out var invalidReason)
            || CommandRisk.RequiresConfirmation(rule.Command)
            || rule.Kind != AutomationRuleKind.Broadcast || !rule.Enabled || !rule.FleetOptIn
            || !rule.ConfirmedByOwner || !context.Authorized)
        {
            var reason = CommandRisk.RequiresConfirmation(rule.Command)
                ? "interactive command refused"
                : string.IsNullOrWhiteSpace(invalidReason)
                    ? "broadcast not opted in"
                    : invalidReason;
            return new BroadcastReport([], targets.Select(target =>
                new BroadcastSkip(target, $"broadcast refused: {reason}")).ToArray());
        }

        foreach (var target in targets)
        {
            if (!target.IsValid || target.IsEmpty)
            {
                skipped.Add(new BroadcastSkip(target, "invalid target"));
            }
            else if (!rule.AllowsVehicle(target.Vin))
            {
                skipped.Add(new BroadcastSkip(target, "vehicle not opted in"));
            }
            else if (context.Session is { } session)
            {
                var denial = session.DenialFor(target, rule.Command);
                if (denial != AutomationAccessDenial.None)
                {
                    skipped.Add(new BroadcastSkip(target, AccessReason(denial, target, rule.Command)));
                }
                else
                {
                    var key = FormattableString.Invariant(
                        $"broadcast|{rule.Id}|{target.Vin}|{(int)rule.Command}|{at.UtcTicks}");
                    await DispatchAsync(new AutomationDispatch(
                        rule.Id, rule.Command, at, "broadcast", key, target, rule.Parameters),
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else if (!context.Capabilities.Contains(rule.Command.ToString()))
            {
                skipped.Add(new BroadcastSkip(target, "capability missing"));
            }
            else if (context.GrantedCommands?.Contains(rule.Command) != true)
            {
                skipped.Add(new BroadcastSkip(target, GrantName(target, rule.Command) + " grant missing"));
            }
            else
            {
                var key = FormattableString.Invariant(
                    $"broadcast|{rule.Id}|{target.Vin}|{(int)rule.Command}|{at.UtcTicks}");
                await DispatchAsync(new AutomationDispatch(
                    rule.Id, rule.Command, at, "broadcast", key, target, rule.Parameters),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return new BroadcastReport(Outcomes, skipped);
    }

    /// <summary>The skip line for a status surface. A redacted build never appends the VIN tail.</summary>
    public static string DescribeSkip(BroadcastSkip skip, bool redactVin)
    {
        if (redactVin || string.IsNullOrWhiteSpace(skip.Target.Vin))
        {
            return skip.Reason;
        }

        var vin = skip.Target.Vin.ToUpperInvariant();
        var suffix = vin.Length <= 4 ? vin : vin[^4..];
        return suffix + " — " + skip.Reason;
    }

    private static string AccessReason(
        AutomationAccessDenial denial, AutomationTarget target, CommandCase command) => denial switch
        {
            AutomationAccessDenial.NoSnapshot => "no live capability snapshot",
            AutomationAccessDenial.NotAuthorized => "automation is not authorized",
            AutomationAccessDenial.InvalidTarget => "invalid target",
            AutomationAccessDenial.MissingCapabilities => "capability not proven for this vehicle",
            AutomationAccessDenial.MissingCommandCapability => "capability missing",
            AutomationAccessDenial.MissingGrant => GrantName(target, command) + " grant missing",
            AutomationAccessDenial.MissingCommandGrant => GrantName(target, command) + " grant missing",
            _ => "capability or grant missing"
        };

    private static string GrantName(AutomationTarget target, CommandCase command) =>
        ProviderCommandCatalog.Binding(target.Provider, command)?.Grant == CredentialGrant.Write
            ? "write"
            : "read";

    /// <summary>
    /// The synchronous seam used by <see cref="AutomationEngine.Evaluate"/> and <see cref="Routine.Run"/>.
    /// The injected dispatcher is awaited with <c>ConfigureAwait(false)</c>, so blocking here does not
    /// depend on a UI synchronization context.
    /// </summary>
    public void Dispatch(AutomationDispatch dispatch) =>
        DispatchAsync(dispatch).GetAwaiter().GetResult();

    /// <summary>
    /// Claims the occurrence, dispatches through the injected command path, and records the result.
    /// A refusal stops later dispatches; a safe-to-repeat command releases its claim for a retry.
    /// </summary>
    public async Task<AutomationDispatchOutcome> DispatchAsync(
        AutomationDispatch dispatch, CancellationToken cancellationToken = default)
    {
        var key = occurrenceKeySelector?.Invoke(dispatch) ?? OccurrenceKey(dispatch);
        lock (stateGate)
        {
            if (stopped)
            {
                var skipped = new AutomationDispatchOutcome(
                    dispatch, CommandStatus.Cancelled, string.Empty, key, false, true, false);
                outcomes.Add(skipped);
                return skipped;
            }
        }

        // Resolve the payload before claiming: a case whose required text input the reader never
        // supplied is denied locally with the authority's schema reason, not sent with a made-up id.
        var resolution = ResolveParameters(dispatch.Command, dispatch.Parameters);
        if (!resolution.IsValid)
        {
            var invalid = new AutomationDispatchOutcome(
                dispatch, CommandStatus.DeniedParameters, string.Empty, key, false, false, false, resolution.Reason);
            lock (stateGate)
            {
                outcomes.Add(invalid);
                stopped = true;
                stoppedAtIndex = outcomes.Count - 1;
            }

            return invalid;
        }

        var safe = IsSafeToRepeat(dispatch.Command);
        bool claimed;
        lock (stateGate)
        {
            if (stopped)
            {
                var skipped = new AutomationDispatchOutcome(
                    dispatch, CommandStatus.Cancelled, string.Empty, key, false, true, false);
                outcomes.Add(skipped);
                return skipped;
            }

            claimed = occurrences.TryClaim(key, dispatch.At, safe);
        }

        if (!claimed)
        {
            var duplicate = new AutomationDispatchOutcome(
                dispatch, CommandStatus.DeniedCooldown, string.Empty, key, false, true, safe);
            lock (stateGate)
            {
                outcomes.Add(duplicate);
            }

            return duplicate;
        }

        CommandResult result;
        string? failureReason = null;
        try
        {
            // The claim is already durable here: a crash during this send cannot re-fire it.
            result = await SendAsync(dispatch, resolution.Values, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            failureReason = DiagnosticRedaction.SingleLine(exception.Message);
            result = new CommandResult(CommandStatus.Cancelled, string.Empty, dispatch.At);
        }
        catch (Exception exception)
        {
            failureReason = DiagnosticRedaction.SingleLine(exception.Message);
            result = new CommandResult(CommandStatus.TransportFailed, string.Empty, dispatch.At);
        }

        var sent = result.Status is CommandStatus.Delivered or CommandStatus.Observed;
        var reason = resolution.Reason.Length > 0 ? resolution.Reason : failureReason ?? string.Empty;
        var outcome = new AutomationDispatchOutcome(
            dispatch, result.Status, result.ReceiptId, key, sent, false, safe, reason);
        lock (stateGate)
        {
            outcomes.Add(outcome);
            if (!sent)
            {
                stopped = true;
                stoppedAtIndex = outcomes.Count - 1;
                if (safe)
                {
                    occurrences.Release(key);
                }
            }
        }

        return outcome;
    }

    /// <summary>
    /// Exposes the schema-driven payload merge to the shell and the rule editor: canonical defaults
    /// for safe inputs, authored values on top, and a human-readable reason for anything missing.
    /// </summary>
    public static AutomationParameterResolution ResolveParameters(
        CommandCase command, IReadOnlyDictionary<string, string>? authored) =>
        AutomationParameters.Resolve(command, authored);

    private Task<CommandResult> SendAsync(
        AutomationDispatch dispatch,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        var targetScope = ScopeFor(dispatch);
        if (simpleDispatch is not null)
        {
            return simpleDispatch(dispatch.Command, targetScope);
        }

        var binding = ProviderCommandCatalog.Binding(dispatch.Command);
        var request = new CommandRequest(
            dispatch.Command,
            targetScope,
            parameters,
            "remoteCommands",
            binding?.Capability ?? dispatch.Command.ToString(),
            CommandRisk.RequiresConfirmation(dispatch.Command));
        return fullDispatch!(request, verifier!, sink!, variantSupported, cancellationToken);
    }

    /// <summary>A targeted dispatch uses its own provider/account/VIN; the rest keep the selected car.</summary>
    private TripHistoryScope ScopeFor(AutomationDispatch dispatch) =>
        dispatch.Target.IsValid && !dispatch.Target.IsEmpty
            ? new TripHistoryScope(dispatch.Target.Provider, dispatch.Target.AccountId, dispatch.Target.Vin)
            : scope;

    /// <summary>
    /// Rebuilds the engine context with this host as the sink. The record copy shares the caller's
    /// mutable sets and dictionaries so their state and deduplication still flow back to the caller.
    /// </summary>
    private AutomationContext Forward(AutomationContext context) => context with { Sink = this };
}
