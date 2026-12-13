using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Commands;

/// <summary>The lifecycle of a delivered command as stored on disk.</summary>
public enum CommandReceiptStatus
{
    /// <summary>Delivered and still inside its confirmation window.</summary>
    Pending,
    /// <summary>Proved by a supplied telemetry observation. Never inferred from delivery.</summary>
    Confirmed,
    /// <summary>The confirmation window closed without an observation.</summary>
    Expired
}

/// <summary>One persisted command receipt. Times are UTC ticks in the database.</summary>
public sealed record CommandReceiptRecord(
    string ReceiptId,
    CommandCase Command,
    DateTimeOffset IssuedAt,
    CommandReceiptStatus State = CommandReceiptStatus.Pending,
    DateTimeOffset? ObservedAt = null,
    DateTimeOffset? ExpiredAt = null,
    bool OutcomeUncertain = false,
    int? RequestedValue = null,
    ProviderCommandStage ProviderStage = ProviderCommandStage.Delivered)
{
    /// <summary>Source <c>CommandReceipt.maximumConfirmationDuration</c>: five minutes.</summary>
    public DateTimeOffset ConfirmationDeadline => IssuedAt + CommandReceiptStore.ReceiptWindow;

    /// <summary>Source <c>ControlsBanners</c>: an undo stays useful for thirty seconds.</summary>
    public DateTimeOffset UndoExpiresAt => IssuedAt + CommandReceiptStore.UndoWindow;

    public bool IsPending => State == CommandReceiptStatus.Pending;

    public static CommandReceiptRecord Create(string receiptId, CommandCase command, DateTimeOffset issuedAt) =>
        new(receiptId, command, issuedAt);
}

/// <summary>
/// Durable, per-vehicle ledger for command receipts. A receipt is only ever moved to
/// <see cref="CommandReceiptStatus.Confirmed"/> by <see cref="ConfirmObserved(string, DateTimeOffset)"/>,
/// which requires a caller-supplied observation time. Delivery, reopening the store and expiry
/// never imply that the car actually carried out the command.
/// </summary>
public sealed class CommandReceiptStore
{
    private const int ApplicationId = 0x52434354;
    private const int SchemaVersion = 4;
    private const string ScopeFilter = "provider = $provider AND account_id = $account AND vin = $vin";
    private const string Columns =
        "receipt_id, command_case, issued_ticks, state, observed_ticks, expired_ticks, outcome_uncertain, "
        + "requested_value, provider_stage";

    /// <summary>Source <c>CommandReceipt.maximumConfirmationDuration</c> (5 * 60 seconds).</summary>
    public static readonly TimeSpan ReceiptWindow = TimeSpan.FromMinutes(5);

    /// <summary>The source undo banner's window for a successful command.</summary>
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(30);

    private readonly string connectionString;
    private readonly Func<DateTimeOffset> now;

    public CommandReceiptStore(string filePath, Func<DateTimeOffset>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.now = now ?? (() => DateTimeOffset.UtcNow);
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
            command.CommandText = "PRAGMA application_id";
            var applicationId = (long)command.ExecuteScalar()!;
            command.CommandText = "PRAGMA user_version";
            var version = (long)command.ExecuteScalar()!;

            void AddColumnIfMissing(string name, string definition)
            {
                command.CommandText =
                    "SELECT COUNT(*) FROM pragma_table_info('command_receipts') WHERE name = $name";
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$name", name);
                if ((long)command.ExecuteScalar()! != 0)
                {
                    return;
                }

                command.CommandText = $"ALTER TABLE command_receipts ADD COLUMN {definition}";
                command.Parameters.Clear();
                command.ExecuteNonQuery();
            }

            if (applicationId == 0 && version == 0)
            {
                command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
                if ((long)command.ExecuteScalar()! != 0)
                {
                    throw new InvalidDataException("The file already contains a different database.");
                }

                command.CommandText = FormattableString.Invariant($"""
                    CREATE TABLE command_receipts (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        provider TEXT NOT NULL,
                        account_id TEXT NOT NULL,
                        vin TEXT NOT NULL,
                        receipt_id TEXT NOT NULL UNIQUE,
                        command_case TEXT NOT NULL,
                        issued_ticks INTEGER NOT NULL,
                        state INTEGER NOT NULL CHECK (state IN (0, 1, 2)),
                        observed_ticks INTEGER,
                        expired_ticks INTEGER,
                        outcome_uncertain INTEGER NOT NULL DEFAULT 0 CHECK (outcome_uncertain IN (0, 1)),
                        dismissed INTEGER NOT NULL DEFAULT 0 CHECK (dismissed IN (0, 1)),
                        requested_value INTEGER,
                        provider_stage TEXT NOT NULL DEFAULT 'delivered'
                    ) STRICT;
                    CREATE INDEX command_receipts_by_scope
                        ON command_receipts (provider, account_id, vin, state, issued_ticks DESC);
                    PRAGMA application_id = {ApplicationId};
                    PRAGMA user_version = {SchemaVersion};
                    """);
                command.ExecuteNonQuery();
            }
            else if (applicationId == ApplicationId && version == 1)
            {
                command.CommandText = FormattableString.Invariant($"""
                    ALTER TABLE command_receipts ADD COLUMN outcome_uncertain INTEGER NOT NULL DEFAULT 0
                        CHECK (outcome_uncertain IN (0, 1));
                    ALTER TABLE command_receipts ADD COLUMN dismissed INTEGER NOT NULL DEFAULT 0
                        CHECK (dismissed IN (0, 1));
                    PRAGMA user_version = {SchemaVersion};
                    """);
                command.ExecuteNonQuery();
                AddColumnIfMissing("requested_value", "requested_value INTEGER");
                AddColumnIfMissing("provider_stage", "provider_stage TEXT NOT NULL DEFAULT 'delivered'");
            }
            else if (applicationId == ApplicationId && version == 2)
            {
                AddColumnIfMissing("requested_value", "requested_value INTEGER");
                AddColumnIfMissing("provider_stage", "provider_stage TEXT NOT NULL DEFAULT 'delivered'");
                command.CommandText = FormattableString.Invariant($"PRAGMA user_version = {SchemaVersion};");
                command.ExecuteNonQuery();
            }
            else if (applicationId == ApplicationId && version == 3)
            {
                AddColumnIfMissing("provider_stage", "provider_stage TEXT NOT NULL DEFAULT 'delivered'");
                command.CommandText = FormattableString.Invariant($"PRAGMA user_version = {SchemaVersion};");
                command.ExecuteNonQuery();
            }
            else if (applicationId != ApplicationId || version != SchemaVersion)
            {
                throw new InvalidDataException("This command receipt database has an unsupported format or version.");
            }

            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The command receipt database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The command receipt database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
    }

    /// <summary>
    /// Files a newly delivered receipt. Re-saving an existing receipt is a no-op: a delayed
    /// writer cannot turn a confirmed or expired receipt back into a pending one.
    /// </summary>
    public bool Save(TripHistoryScope scope, CommandReceiptRecord receipt)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt.ReceiptId);
        if (receipt.State == CommandReceiptStatus.Confirmed && receipt.ObservedAt is null)
        {
            throw new ArgumentException("A confirmed receipt needs the observation that proved it.", nameof(receipt));
        }
        if (receipt.State == CommandReceiptStatus.Expired && receipt.ExpiredAt is null)
        {
            throw new ArgumentException("An expired receipt needs the time its window closed.", nameof(receipt));
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO command_receipts
                (provider, account_id, vin, receipt_id, command_case, issued_ticks,
                 state, observed_ticks, expired_ticks, outcome_uncertain, requested_value, provider_stage)
            VALUES ($provider, $account, $vin, $id, $command, $issued, $state, $observed, $expired, $uncertain,
                $requested, $stage)
            ON CONFLICT(receipt_id) DO NOTHING
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$id", receipt.ReceiptId);
        command.Parameters.AddWithValue("$command", receipt.Command.ToString());
        command.Parameters.AddWithValue("$issued", receipt.IssuedAt.UtcTicks);
        command.Parameters.AddWithValue("$state", (int)receipt.State);
        BindTicks(command, "$observed", receipt.ObservedAt);
        BindTicks(command, "$expired", receipt.ExpiredAt);
        command.Parameters.AddWithValue("$uncertain", receipt.OutcomeUncertain ? 1 : 0);
        command.Parameters.Add("$requested", SqliteType.Integer).Value =
            (object?)receipt.RequestedValue ?? DBNull.Value;
        command.Parameters.AddWithValue("$stage", receipt.ProviderStage switch
        {
            ProviderCommandStage.Accepted => "accepted",
            ProviderCommandStage.Completed => "completed",
            _ => "delivered"
        });

        var written = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return written;
    }

    /// <summary>Files the receipt returned by a delivered command through the command router.</summary>
    public bool Save(TripHistoryScope scope, CommandResult result, CommandCase command) =>
        Save(scope, CommandReceiptRecord.Create(result.ReceiptId, command, result.At));

    /// <summary>Files a receipt by its raw identifier, command and issue time.</summary>
    public bool Save(TripHistoryScope scope, string receiptId, CommandCase command, DateTimeOffset issuedAt) =>
        Save(scope, CommandReceiptRecord.Create(receiptId, command, issuedAt));

    /// <summary>
    /// Pending receipts for one vehicle whose five-minute window is still open at the current
    /// time. The rows are left untouched; <see cref="ExpireStale"/> owns that transition.
    /// </summary>
    public IReadOnlyList<CommandReceiptRecord> ReadPending(TripHistoryScope scope) => ReadOpen(scope, false);

    public IReadOnlyList<CommandReceiptRecord> ReadForNow(TripHistoryScope scope) => ReadOpen(scope, true);

    private IReadOnlyList<CommandReceiptRecord> ReadOpen(TripHistoryScope scope, bool visible)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns} FROM command_receipts
            WHERE {ScopeFilter}
                AND (state = $pending OR ($visible = 1 AND state = $confirmed))
                AND ($visible = 0 OR dismissed = 0)
                AND issued_ticks + $windowTicks > $now
            ORDER BY issued_ticks DESC, id DESC
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$pending", (int)CommandReceiptStatus.Pending);
        command.Parameters.AddWithValue("$confirmed", (int)CommandReceiptStatus.Confirmed);
        command.Parameters.AddWithValue("$visible", visible ? 1 : 0);
        command.Parameters.AddWithValue("$windowTicks", ReceiptWindow.Ticks);
        command.Parameters.AddWithValue("$now", now().UtcTicks);

        var records = new List<CommandReceiptRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (ReadRecord(reader) is { } record)
            {
                records.Add(record);
            }
        }

        return records;
    }

    /// <summary>
    /// The complete receipt ledger for one car, newest first. This is the read-only audit path:
    /// it includes confirmed, expired and uncertain receipts and never changes their state.
    /// </summary>
    public IReadOnlyList<CommandReceiptRecord> ReadAll(
        TripHistoryScope scope,
        DateTimeOffset? since = null,
        DateTimeOffset? until = null,
        int limit = 10_000)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var timeFilter = (since is null ? "" : " AND issued_ticks >= $since")
            + (until is null ? "" : " AND issued_ticks < $until");
        command.CommandText = $"""
            SELECT {Columns} FROM command_receipts
            WHERE {ScopeFilter}{timeFilter}
            ORDER BY issued_ticks DESC, id DESC
            LIMIT $limit
            """;
        BindScope(command, scope);
        if (since is { } lower)
        {
            command.Parameters.AddWithValue("$since", lower.UtcTicks);
        }

        if (until is { } upper)
        {
            command.Parameters.AddWithValue("$until", upper.UtcTicks);
        }

        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 10_000));
        var records = new List<CommandReceiptRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (ReadRecord(reader) is { } record)
            {
                records.Add(record);
            }
        }

        return records;
    }

    public bool Dismiss(TripHistoryScope scope, string receiptId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptId);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE command_receipts SET dismissed = 1 WHERE {ScopeFilter} AND receipt_id = $id AND dismissed = 0";
        BindScope(command, scope);
        command.Parameters.AddWithValue("$id", receiptId);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// The only awaiting-to-confirmed transition. An observation must be supplied, must not
    /// predate issue, and must land inside the receipt window; an already expired receipt stays
    /// expired. Returns whether exactly one receipt changed.
    /// </summary>
    public bool ConfirmObserved(string receiptId, DateTimeOffset observedAt) =>
        ConfirmObserved(null, receiptId, observedAt, scoped: false);

    /// <summary>Scope-checked form of <see cref="ConfirmObserved(string, DateTimeOffset)"/>.</summary>
    public bool ConfirmObserved(TripHistoryScope scope, string receiptId, DateTimeOffset observedAt) =>
        ConfirmObserved(scope ?? throw new ArgumentNullException(nameof(scope)), receiptId, observedAt, scoped: true);

    /// <summary>
    /// Removes every receipt and compacts the file, so a full local-data erase leaves no
    /// receipt rows in the table, the free list or the write-ahead journal.
    /// </summary>
    public int EraseAllLocalData() => EraseWhere(null, null, null);

    /// <summary>Removes one vehicle's receipts and compacts the file.</summary>
    public int Erase(TripHistoryScope scope) =>
        EraseWhere(null, null, scope ?? throw new ArgumentNullException(nameof(scope)));

    /// <summary>Removes one account's receipts across every vehicle and compacts the file.</summary>
    public int EraseAccount(string provider, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return EraseWhere(provider, accountId, null);
    }

    private int EraseWhere(string? provider, string? accountId, TripHistoryScope? scope)
    {
        using var connection = OpenConnection(connectionString);
        using (var secure = connection.CreateCommand())
        {
            secure.CommandText = "PRAGMA secure_delete = ON";
            secure.ExecuteNonQuery();
        }

        int changed;
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            if (scope is { } target)
            {
                command.CommandText = $"DELETE FROM command_receipts WHERE {ScopeFilter}";
                BindScope(command, target);
            }
            else if (provider is not null && accountId is not null)
            {
                command.CommandText = """
                    DELETE FROM command_receipts WHERE provider = $provider AND account_id = $account
                    """;
                command.Parameters.AddWithValue("$provider", provider);
                command.Parameters.AddWithValue("$account", accountId);
            }
            else
            {
                command.CommandText = "DELETE FROM command_receipts";
            }

            changed = command.ExecuteNonQuery();
            transaction.Commit();
        }

        using var cleanup = connection.CreateCommand();
        cleanup.CommandText = "VACUUM";
        cleanup.ExecuteNonQuery();
        cleanup.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)cleanup.ExecuteScalar()! != 0)
        {
            throw new IOException("Receipts were erased, but the SQLite journal could not be truncated.");
        }

        return changed;
    }

    /// <summary>Moves every pending receipt whose window closed at <paramref name="now"/> to expired.</summary>
    public int ExpireStale(DateTimeOffset now)
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE command_receipts
            SET state = $expired, expired_ticks = $stamp
            WHERE state = $pending AND issued_ticks + $windowTicks <= $stamp
            """;
        command.Parameters.AddWithValue("$expired", (int)CommandReceiptStatus.Expired);
        command.Parameters.AddWithValue("$pending", (int)CommandReceiptStatus.Pending);
        command.Parameters.AddWithValue("$stamp", now.UtcTicks);
        command.Parameters.AddWithValue("$windowTicks", ReceiptWindow.Ticks);
        var changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }

    /// <summary>
    /// Whether the receipt's undo is still offered at <paramref name="now"/>. The window is
    /// half-open: available at issue, closed at exactly thirty seconds. Expired receipts and
    /// commands with no reversal are never undoable.
    /// </summary>
    public bool CanUndo(string receiptId, DateTimeOffset now) =>
        CanUndo(null, receiptId, now, scoped: false);

    /// <summary>Scope-checked form of <see cref="CanUndo(string, DateTimeOffset)"/>.</summary>
    public bool CanUndo(TripHistoryScope scope, string receiptId, DateTimeOffset now) =>
        CanUndo(scope ?? throw new ArgumentNullException(nameof(scope)), receiptId, now, scoped: true);

    /// <summary>Whether the provider catalog defines a reversal for this command.</summary>
    public static bool IsUndoable(CommandCase command) =>
        ProviderCommandCatalog.Binding(command)?.HasReversal == true;

    /// <summary>Reads a stored receipt regardless of its state, or null when it is unknown.</summary>
    public CommandReceiptRecord? Read(string receiptId) => Read(null, receiptId, scoped: false);

    /// <summary>Scope-checked form of <see cref="Read(string)"/>.</summary>
    public CommandReceiptRecord? Read(TripHistoryScope scope, string receiptId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Read(scope, receiptId, scoped: true);
    }

    private bool ConfirmObserved(
        TripHistoryScope? scope, string receiptId, DateTimeOffset observedAt, bool scoped)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptId);
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var scopeClause = scoped ? $" AND {ScopeFilter}" : string.Empty;
        command.CommandText = $"""
            UPDATE command_receipts
            SET state = $confirmed, observed_ticks = $observed
            WHERE receipt_id = $id{scopeClause}
                AND state = $pending
                AND observed_ticks IS NULL
                AND issued_ticks <= $observed
                AND issued_ticks + $windowTicks > $observed
            """;
        command.Parameters.AddWithValue("$confirmed", (int)CommandReceiptStatus.Confirmed);
        command.Parameters.AddWithValue("$pending", (int)CommandReceiptStatus.Pending);
        command.Parameters.AddWithValue("$observed", observedAt.UtcTicks);
        command.Parameters.AddWithValue("$id", receiptId);
        command.Parameters.AddWithValue("$windowTicks", ReceiptWindow.Ticks);
        if (scoped)
        {
            BindScope(command, scope!);
        }

        var changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed == 1;
    }

    private bool CanUndo(TripHistoryScope? scope, string receiptId, DateTimeOffset now, bool scoped)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptId);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var scopeClause = scoped ? $" AND {ScopeFilter}" : string.Empty;
        command.CommandText = $"""
            SELECT state, issued_ticks, command_case, outcome_uncertain FROM command_receipts
            WHERE receipt_id = $id{scopeClause}
            """;
        command.Parameters.AddWithValue("$id", receiptId);
        if (scoped)
        {
            BindScope(command, scope!);
        }

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return false;
        }

        var stateValue = reader.GetInt64(0);
        var state = (CommandReceiptStatus)(int)stateValue;
        if (stateValue < int.MinValue || stateValue > int.MaxValue || !Enum.IsDefined(state)
            || state == CommandReceiptStatus.Expired || (state == CommandReceiptStatus.Pending && reader.GetInt64(3) != 0)
            || !TryParseCommandCase(reader.GetString(2), out var commandCase)
            || !IsUndoable(commandCase))
        {
            // An unknown case (e.g. written by a newer build) is never undoable;
            // it must not throw and poison this receipt's undo check.
            return false;
        }

        var issued = new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero);
        var age = now.ToUniversalTime() - issued;
        return age >= TimeSpan.Zero && age < UndoWindow;
    }

    private CommandReceiptRecord? Read(TripHistoryScope? scope, string receiptId, bool scoped)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptId);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var scopeClause = scoped ? $" AND {ScopeFilter}" : string.Empty;
        command.CommandText = $"SELECT {Columns} FROM command_receipts WHERE receipt_id = $id{scopeClause}";
        command.Parameters.AddWithValue("$id", receiptId);
        if (scoped)
        {
            BindScope(command, scope!);
        }

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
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

    private static void BindScope(SqliteCommand command, TripHistoryScope scope)
    {
        command.Parameters.AddWithValue("$provider", scope.Provider);
        command.Parameters.AddWithValue("$account", scope.AccountId);
        command.Parameters.AddWithValue("$vin", scope.Vin);
    }

    private static void BindTicks(SqliteCommand command, string parameter, DateTimeOffset? value) =>
        command.Parameters.Add(parameter, SqliteType.Integer).Value = (object?)value?.UtcTicks ?? DBNull.Value;

    private static readonly string[] CommandCaseNames = Enum.GetNames<CommandCase>();

    /// <summary>Exact ordinal name match only: the store writes enum names, so a numeric
    /// string such as "18" is an unknown case even though <see cref="Enum.TryParse{T}"/> would
    /// accept it as the underlying value.</summary>
    private static bool TryParseCommandCase(string? value, out CommandCase commandCase)
    {
        foreach (var name in CommandCaseNames)
        {
            if (string.Equals(name, value, StringComparison.Ordinal))
            {
                commandCase = Enum.Parse<CommandCase>(name);
                return true;
            }
        }

        commandCase = default;
        return false;
    }

    private static CommandReceiptRecord? ReadRecord(SqliteDataReader reader)
    {
        if (!TryParseCommandCase(reader.GetString(1), out var commandCase))
        {
            // A row written by a newer build can name a case this build does not
            // know. Skip that row instead of poisoning the whole read; never
            // invent a receipt for it.
            return null;
        }

        var stateValue = reader.GetInt64(3);
        if (stateValue < int.MinValue || stateValue > int.MaxValue
            || !Enum.IsDefined((CommandReceiptStatus)(int)stateValue))
        {
            // A state this build does not define is not a receipt this build may
            // surface; skip the row instead of inventing an undefined lifecycle.
            return null;
        }

        var state = (CommandReceiptStatus)(int)stateValue;
        DateTimeOffset? observed = reader.IsDBNull(4)
            ? null
            : new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero);
        DateTimeOffset? expired = reader.IsDBNull(5)
            ? null
            : new DateTimeOffset(reader.GetInt64(5), TimeSpan.Zero);
        return new CommandReceiptRecord(
            reader.GetString(0),
            commandCase,
            new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero),
            state,
            observed,
            expired,
            reader.GetInt64(6) != 0,
            reader.IsDBNull(7) ? null : (int)reader.GetInt64(7),
            reader.IsDBNull(8) ? ProviderCommandStage.Delivered : reader.GetString(8) switch
            {
                "accepted" => ProviderCommandStage.Accepted,
                "completed" => ProviderCommandStage.Completed,
                _ => ProviderCommandStage.Delivered
            });
    }
}

/// <summary>
/// Why a provider command was refused before a vendor endpoint saw it. The codes are stable and
/// carry no VIN, account, credential or exception text, so they are safe to print or log.
/// </summary>
public enum ProviderCommandRefusal
{
    None,
    UnknownCase,
    InvalidParameters,
    MissingAccount,
    MissingWriteGrant,
    MissingCapability,
    MissingTransport,
    WrongProvider,
    TransportFailed,
    NoRemoteReceipt,
    Cancelled
}

/// <summary>One mapped command attempt, ready for a transport that the host supplies.</summary>
public readonly record struct ProviderCommandPlan(
    CommandCase Case,
    TripHistoryScope Scope,
    IReadOnlyDictionary<string, string> Parameters,
    CredentialGrant Grant,
    string Operation)
{
    public bool Known => !string.IsNullOrWhiteSpace(Operation);
}

/// <summary>
/// Pure decision layer shared by the App's provider sink and its tests. It maps every one of the
/// 33 cases to an operation, validates the parameters the authority would check, and fails closed
/// whenever an account, write grant, capability or transport is unavailable. It never calls a
/// vendor: the host owns the only delegate that can reach a provider.
/// </summary>
public static class ProviderCommandPolicy
{
    private static readonly IReadOnlyDictionary<string, string> NoParameters =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The operations the Windows sink can name for each case. A name is not an endpoint
    /// and does not imply a provider supports the write; transport admission still decides that.</summary>
    public static IReadOnlyDictionary<CommandCase, string> Operations { get; } =
        new Dictionary<CommandCase, string>
        {
            [CommandCase.StartClimate] = "climate/start",
            [CommandCase.StopClimate] = "climate/stop",
            [CommandCase.StartPreCleaning] = "precleaning/start",
            [CommandCase.StopPreCleaning] = "precleaning/stop",
            [CommandCase.Lock] = "locks/lock",
            [CommandCase.LockReducedGuard] = "locks/reduced-guard",
            [CommandCase.Unlock] = "locks/unlock",
            [CommandCase.UnlockTrunk] = "locks/unlock-trunk",
            [CommandCase.OpenTailgate] = "tailgate/open",
            [CommandCase.CloseTailgate] = "tailgate/close",
            [CommandCase.OpenWindows] = "windows/open",
            [CommandCase.CloseWindows] = "windows/close",
            [CommandCase.FlashLights] = "lights/flash",
            [CommandCase.HonkAndFlash] = "lights/honk-flash",
            [CommandCase.HonkHorn] = "lights/honk",
            [CommandCase.SetChargeTarget] = "charging/target",
            [CommandCase.SetAmpLimit] = "charging/amperage",
            [CommandCase.StartChargingOverride] = "charging/start-override",
            [CommandCase.StopChargingOverride] = "charging/stop-override",
            [CommandCase.SetGlobalChargeTimer] = "timers/charging",
            [CommandCase.SetClimateTimer] = "timers/climate",
            [CommandCase.DeleteClimateTimer] = "timers/climate/delete",
            [CommandCase.ScheduleOta] = "software/schedule",
            [CommandCase.InstallOtaNow] = "software/install",
            [CommandCase.CancelOta] = "software/cancel",
            [CommandCase.CreateChargeLocationAtCar] = "locations/create",
            [CommandCase.UpdateChargeLocationAlias] = "locations/rename",
            [CommandCase.UpdateChargeLocationAmpLimit] = "locations/amperage",
            [CommandCase.UpdateChargeLocationMinimumSoc] = "locations/minimum-soc",
            [CommandCase.SetChargeLocationOptimisedCharging] = "locations/optimised-charging",
            [CommandCase.DeleteChargeLocation] = "locations/delete",
            [CommandCase.StartEngine] = "engine/start",
            [CommandCase.StopEngine] = "engine/stop"
        };

    public static string Error(ProviderCommandRefusal refusal) => refusal switch
    {
        ProviderCommandRefusal.UnknownCase => "unsupported_command",
        ProviderCommandRefusal.InvalidParameters => "invalid_parameters",
        ProviderCommandRefusal.MissingAccount => "no_account",
        ProviderCommandRefusal.MissingWriteGrant => "no_write_grant",
        ProviderCommandRefusal.MissingCapability => "no_capability",
        ProviderCommandRefusal.MissingTransport => "command_transport_unavailable",
        ProviderCommandRefusal.WrongProvider => "wrong_provider",
        ProviderCommandRefusal.TransportFailed => "transport_failed",
        ProviderCommandRefusal.NoRemoteReceipt => "no_remote_receipt",
        ProviderCommandRefusal.Cancelled => "transport_cancelled",
        _ => "command_refused"
    };

    /// <summary>Builds a plan only for a known case. The operation is a label, never a URL.</summary>
    public static ProviderCommandPlan? Plan(
        CommandCase command,
        TripHistoryScope scope,
        IReadOnlyDictionary<string, string>? parameters,
        CredentialGrant grant) =>
        Operations.TryGetValue(command, out var operation)
            ? new ProviderCommandPlan(command, scope, parameters ?? NoParameters, grant, operation)
            : null;

    /// <summary>
    /// All three gates must be supplied and answer yes. A missing gate is a refusal, never an
    /// assumed capability, so a host with no account store or no grant cannot dispatch a write.
    /// </summary>
    public static ProviderCommandRefusal Admit(
        TripHistoryScope scope,
        CommandCase command,
        CredentialGrant grant,
        Func<TripHistoryScope, CommandCase, bool>? accountAvailable,
        Func<TripHistoryScope, CredentialGrant, bool>? grantAvailable,
        Func<TripHistoryScope, CommandCase, bool>? capabilityAvailable)
    {
        if (scope is null || accountAvailable?.Invoke(scope, command) != true)
        {
            return ProviderCommandRefusal.MissingAccount;
        }

        if (grantAvailable?.Invoke(scope, grant) != true)
        {
            return ProviderCommandRefusal.MissingWriteGrant;
        }

        if (capabilityAvailable?.Invoke(scope, command) != true)
        {
            return ProviderCommandRefusal.MissingCapability;
        }

        return ProviderCommandRefusal.None;
    }

    /// <summary>Validates the values the authority checks, so a sink never posts a bad write.</summary>
    public static ProviderCommandRefusal Validate(
        CommandCase command, IReadOnlyDictionary<string, string>? parameters)
    {
        return CommandParameters.Validate(command, parameters ?? NoParameters, out _)
            ? ProviderCommandRefusal.None
            : ProviderCommandRefusal.InvalidParameters;
    }

    /// <summary>An accepted flag without a provider receipt is a refusal, not a delivery.</summary>
    public static bool DeliveryAccepted(ProviderDelivery delivery) =>
        delivery.Accepted && !string.IsNullOrWhiteSpace(delivery.RemoteReceipt);
}

/// <summary>One attempt to dispatch a command. Every call gets an attempt id, including refusals;
/// a remote receipt exists only when a real transport accepted the write.</summary>
public readonly record struct ProviderCommandAttempt(
    string AttemptId,
    CommandCase Command,
    TripHistoryScope Scope,
    ProviderDelivery Delivery,
    DateTimeOffset At)
{
    public bool Accepted => ProviderCommandPolicy.DeliveryAccepted(Delivery);

    public string? RemoteReceipt => Accepted ? Delivery.RemoteReceipt : null;
}

/// <summary>
/// Host-supplied gates for a provider sink. Every gate is required: a missing account store, write
/// grant, capability answer or transport is a refusal, never an assumed permission.
/// </summary>
public sealed record ProviderCommandSinkPolicy(
    Func<TripHistoryScope, CommandCase, bool>? AccountAvailable = null,
    Func<TripHistoryScope, CredentialGrant, bool>? GrantAvailable = null,
    Func<TripHistoryScope, CommandCase, bool>? CapabilityAvailable = null,
    Func<ProviderCommandPlan, CancellationToken, Task<ProviderDelivery>>? Send = null,
    Func<DateTimeOffset>? Now = null);

/// <summary>
/// The pure attempt path shared by the App sink and its tests. It maps and validates the case,
/// checks all three gates, then calls the one supplied transport. A refusal always carries an
/// attempt id and a stable refusal code; it never carries a remote receipt or a success flag.
/// </summary>
public static class ProviderCommandExecutor
{
    public static async Task<ProviderCommandAttempt> ExecuteAsync(
        ProviderCommandSinkPolicy? policy,
        CommandCase command,
        TripHistoryScope scope,
        IReadOnlyDictionary<string, string>? parameters,
        CredentialGrant grant,
        CancellationToken cancellationToken,
        Func<ProviderCommandPlan, CancellationToken, Task<ProviderDelivery>>? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var at = policy?.Now?.Invoke() ?? DateTimeOffset.UtcNow;
        var attemptId = Guid.NewGuid().ToString("N");
        var plan = ProviderCommandPolicy.Plan(command, scope, parameters, grant);
        if (plan is null)
        {
            return Refuse(attemptId, command, scope, at, ProviderCommandRefusal.UnknownCase);
        }

        var invalid = ProviderCommandPolicy.Validate(command, parameters);
        if (invalid != ProviderCommandRefusal.None)
        {
            return Refuse(attemptId, command, scope, at, invalid);
        }

        var refusal = ProviderCommandPolicy.Admit(
            scope, command, grant,
            policy?.AccountAvailable, policy?.GrantAvailable, policy?.CapabilityAvailable);
        if (refusal != ProviderCommandRefusal.None)
        {
            return Refuse(attemptId, command, scope, at, refusal);
        }

        var send = policy?.Send ?? fallback;
        if (send is null)
        {
            return Refuse(attemptId, command, scope, at, ProviderCommandRefusal.MissingTransport);
        }

        try
        {
            var delivery = await send(plan.Value, cancellationToken).ConfigureAwait(false);
            if (!delivery.Accepted)
            {
                // A provider refusal already carries words that are safe to show.
                if (delivery.Error?.StartsWith("rejected:", StringComparison.Ordinal) == true)
                {
                    return new ProviderCommandAttempt(attemptId, command, scope, delivery, at);
                }

                // The shipped sinks report a missing command endpoint as "unsupported:...".
                // Classify it as a missing transport so the host sees the same stable code it
                // uses for a transport that was never supplied, without echoing the raw text.
                var classified = delivery.Error switch
                {
                    var error when error?.StartsWith("unsupported:", StringComparison.Ordinal) == true =>
                        ProviderCommandRefusal.MissingTransport,
                    "wrong_provider" => ProviderCommandRefusal.WrongProvider,
                    _ => ProviderCommandRefusal.TransportFailed
                };
                return Refuse(attemptId, command, scope, at, classified);
            }

            if (string.IsNullOrWhiteSpace(delivery.RemoteReceipt))
            {
                return Refuse(attemptId, command, scope, at, ProviderCommandRefusal.NoRemoteReceipt);
            }

            return new ProviderCommandAttempt(attemptId, command, scope, delivery, at);
        }
        catch (Providers.CommandOutcomeUnknownException)
        {
            // It may have reached the car, so it is not turned into a refusal here.
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Refuse(attemptId, command, scope, at, ProviderCommandRefusal.Cancelled);
        }
        catch
        {
            // Exception text can contain a token or a local path: only a stable code is returned.
            return Refuse(attemptId, command, scope, at, ProviderCommandRefusal.TransportFailed);
        }
    }

    private static ProviderCommandAttempt Refuse(
        string attemptId,
        CommandCase command,
        TripHistoryScope scope,
        DateTimeOffset at,
        ProviderCommandRefusal refusal) =>
        new(attemptId, command, scope,
            new ProviderDelivery(false, null, ProviderCommandPolicy.Error(refusal)), at);
}

/// <summary>The result of a device-owner check, including an honest "unavailable" answer.</summary>
public enum OwnerVerificationState
{
    NotChecked,
    Verified,
    Refused,
    Unavailable,
    Cancelled,
    Error
}

/// <summary>The stable answer the host can show. It never carries a VIN, account or token.</summary>
public readonly record struct OwnerVerificationResult(OwnerVerificationState State, string Reason)
{
    public const string UnavailableMessage = "Owner verification is unavailable on this device.";

    public bool Success => State == OwnerVerificationState.Verified;

    public string Message => State switch
    {
        OwnerVerificationState.Verified => "Owner verified.",
        OwnerVerificationState.Refused => "Owner verification was refused.",
        OwnerVerificationState.Unavailable => UnavailableMessage,
        OwnerVerificationState.Cancelled => "Owner verification was cancelled.",
        OwnerVerificationState.Error => "Owner verification could not be completed.",
        _ => "Owner verification has not run."
    };
}

/// <summary>
/// Turns Hello availability and challenge answers into the owner-verification contract. A missing
/// or unusable device maps to <see cref="OwnerVerificationState.Unavailable"/>, never to Verified,
/// and a cancelled or failed prompt stays a refusal.
/// </summary>
public static class OwnerVerificationPolicy
{
    public static OwnerVerificationResult FromAvailability(bool available, string reason) =>
        available
            ? new OwnerVerificationResult(OwnerVerificationState.NotChecked, reason)
            : new OwnerVerificationResult(OwnerVerificationState.Unavailable, reason);

    public static OwnerVerificationResult FromChallenge(bool verified, bool cancelled) =>
        cancelled
            ? new OwnerVerificationResult(OwnerVerificationState.Cancelled, "cancelled")
            : verified
                ? new OwnerVerificationResult(OwnerVerificationState.Verified, "verified")
                : new OwnerVerificationResult(OwnerVerificationState.Refused, "not-verified");

    public static OwnerVerificationResult Failed(string reason) =>
        new(OwnerVerificationState.Error, reason);
}

/// <summary>How one receipt lifecycle step ended.</summary>
public enum ReceiptOutcome
{
    Filed,
    AlreadyFiled,
    NotDelivered,
    Confirmed,
    Replayed,
    OutOfWindow,
    Unknown,
    WrongScope
}

/// <summary>One receipt decision. A receipt is returned for review on every outcome where one exists.</summary>
public readonly record struct ReceiptDecision(ReceiptOutcome Outcome, CommandReceiptRecord? Receipt)
{
    public bool Changed => Outcome is ReceiptOutcome.Filed or ReceiptOutcome.Confirmed;
}

/// <summary>
/// The host-facing receipt lifecycle: a send files a delivered receipt, a provider observation
/// confirms it once inside the bounded window, and undo stays available for the shorter window.
/// Every read and write is scoped to provider, account and VIN; replaying an observation cannot
/// move a confirmed receipt again.
/// </summary>
public sealed class CommandReceiptLifecycle(
    CommandReceiptStore receiptStore,
    Func<DateTimeOffset>? clock = null)
{
    private readonly CommandReceiptStore store =
        receiptStore ?? throw new ArgumentNullException(nameof(receiptStore));
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);

    /// <summary>Files the receipt of a send. Delivery alone leaves it pending, never confirmed.</summary>
    public ReceiptDecision File(
        TripHistoryScope scope, CommandResult result, CommandCase command, int? requestedValue = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (result.Status is not (CommandStatus.Delivered or CommandStatus.Observed
                or CommandStatus.UnknownOutcome) || string.IsNullOrWhiteSpace(result.ReceiptId))
        {
            return new ReceiptDecision(ReceiptOutcome.NotDelivered, null);
        }

        var receipt = CommandReceiptRecord.Create(result.ReceiptId, command, result.At) with
        {
            OutcomeUncertain = result.Status == CommandStatus.UnknownOutcome,
            RequestedValue = requestedValue,
            ProviderStage = result.Stage
        };
        return store.Save(scope, receipt)
            ? new ReceiptDecision(ReceiptOutcome.Filed, receipt)
            : new ReceiptDecision(ReceiptOutcome.AlreadyFiled, store.Read(scope, receipt.ReceiptId));
    }

    /// <summary>
    /// Confirms one pending receipt from a caller-supplied observation. The stamp must be fresh,
    /// inside the confirmation window and scoped to the same car. A second observation is a replay.
    /// </summary>
    public ReceiptDecision Observe(TripHistoryScope scope, string receiptId, DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var receipt = store.Read(scope, receiptId);
        if (receipt is null)
        {
            // A receipt can exist for another car; answer without returning any of its fields.
            return new ReceiptDecision(
                store.Read(receiptId) is null ? ReceiptOutcome.Unknown : ReceiptOutcome.WrongScope,
                null);
        }

        if (receipt.State != CommandReceiptStatus.Pending)
        {
            return new ReceiptDecision(
                receipt.State == CommandReceiptStatus.Confirmed
                    ? ReceiptOutcome.Replayed
                    : ReceiptOutcome.OutOfWindow,
                receipt);
        }

        if (observedAt < receipt.IssuedAt || observedAt >= receipt.ConfirmationDeadline)
        {
            return new ReceiptDecision(ReceiptOutcome.OutOfWindow, receipt);
        }

        return store.ConfirmObserved(scope, receiptId, observedAt)
            ? new ReceiptDecision(ReceiptOutcome.Confirmed, store.Read(scope, receiptId))
            : new ReceiptDecision(ReceiptOutcome.Replayed, receipt);
    }

    /// <summary>Whether the undo is still offered for one scoped receipt at the current time.</summary>
    public bool CanUndo(TripHistoryScope scope, string receiptId) =>
        store.CanUndo(scope, receiptId, now());

    /// <summary>Pending receipts of one vehicle whose confirmation window is still open.</summary>
    public IReadOnlyList<CommandReceiptRecord> Pending(TripHistoryScope scope) =>
        store.ReadPending(scope);

    /// <summary>Closes the confirmation window of every pending receipt whose deadline passed.</summary>
    public int ExpireStale() => store.ExpireStale(now());
}
