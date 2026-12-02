using System.Globalization;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Storage;

/// <summary>What a read-only look at a database file found before the caller opens it.</summary>
public readonly record struct DatabaseProbe(
    bool Exists,
    bool Opened,
    bool QuickCheckPassed,
    int UserVersion,
    bool DamagedFormat)
{
    public bool CanOpen => Opened && QuickCheckPassed;

    public bool IsDamaged => Exists && (Opened ? !QuickCheckPassed : DamagedFormat);
}

/// <summary>File operations used by the guard, injectable so the policy is testable without SQLite.</summary>
public interface IDatabaseGuardFileSystem
{
    DatabaseProbe Probe(string path);
    bool Exists(string path);
    void Move(string source, string destination);
    void Copy(string source, string destination);
    void Delete(string path);
    string? ReadAllText(string path);
    void WriteAllText(string path, string contents);
}

/// <summary>The filesystem and SQLite implementation used by the app.</summary>
public sealed class PhysicalDatabaseGuardFileSystem : IDatabaseGuardFileSystem
{
    public DatabaseProbe Probe(string path)
    {
        if (!File.Exists(path))
        {
            return new DatabaseProbe(false, false, false, 0, false);
        }

        var options = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 1,
            Pooling = false
        };
        try
        {
            using var connection = new SqliteConnection(options.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            var check = command.ExecuteScalar() as string;
            command.CommandText = "PRAGMA user_version";
            var version = (int)(long)(command.ExecuteScalar() ?? 0L);
            return new DatabaseProbe(true, true,
                string.Equals(check, "ok", StringComparison.OrdinalIgnoreCase), version, false);
        }
        catch (SqliteException exception)
        {
            return new DatabaseProbe(true, false, false, 0, IsDamagedFormat(exception.Message));
        }
        catch (UnauthorizedAccessException)
        {
            return new DatabaseProbe(true, false, false, 0, false);
        }
        catch (IOException)
        {
            return new DatabaseProbe(true, false, false, 0, false);
        }
    }

    public bool Exists(string path) => File.Exists(path);

    public void Move(string source, string destination) => File.Move(source, destination);

    /// <summary>
    /// Copies through the SQLite online backup API so rows still in the write-ahead log are included.
    /// A plain file copy would miss them, because the main file alone can be stale in WAL mode.
    /// </summary>
    public void Copy(string source, string destination)
    {
        if (File.Exists(destination))
        {
            throw new IOException("The backup destination already exists.");
        }

        try
        {
            using var from = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(source),
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 5,
                Pooling = false
            }.ToString());
            from.Open();
            using var to = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(destination),
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString());
            to.Open();
            from.BackupDatabase(to);
        }
        catch (SqliteException exception)
        {
            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            throw new IOException("The database could not be backed up.", exception);
        }
    }

    public void Delete(string path) => File.Delete(path);

    public string? ReadAllText(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    public void WriteAllText(string path, string contents)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, contents, new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    private static bool IsDamagedFormat(string message)
    {
        var text = message.ToLowerInvariant();
        return text.Contains("not a database", StringComparison.Ordinal)
            || text.Contains("malformed", StringComparison.Ordinal)
            || text.Contains("corrupt", StringComparison.Ordinal)
            || text.Contains("disk image", StringComparison.Ordinal);
    }
}

public enum DatabaseGuardAction
{
    None,
    Quarantined,
    BackedUp,
    RefusedFutureVersion,
    Unavailable,
    QuarantineFailed,
    BackupFailed
}

public readonly record struct DatabaseGuardResult(
    DatabaseGuardAction Action,
    bool CanOpen,
    string? ArtifactPath)
{
    public static DatabaseGuardResult Open() => new(DatabaseGuardAction.None, true, null);

    public static DatabaseGuardResult Unavailable() =>
        new(DatabaseGuardAction.Unavailable, false, null);

    public static DatabaseGuardResult Refused() =>
        new(DatabaseGuardAction.RefusedFutureVersion, false, null);

    public static DatabaseGuardResult Quarantined(string path) =>
        new(DatabaseGuardAction.Quarantined, true, path);

    public static DatabaseGuardResult BackedUp(string path) =>
        new(DatabaseGuardAction.BackedUp, true, path);

    public static DatabaseGuardResult Failed(DatabaseGuardAction action) => new(action, false, null);
}

/// <summary>
/// The pre-open guards shared by every SQLite store. A newer build's file is refused untouched,
/// a damaged pre-existing file is renamed aside with its journal siblings, and a pre-existing
/// file that needs a version migration is backed up before the migration runs. Quarantine writes
/// a durable move intent first, so a crash can finish or roll back every sibling before any store
/// opens the source path again.
/// </summary>
public static class DatabaseGuard
{
    public const string ExceptionActionKey = "Hisingen.DatabaseGuard.Action";
    private static readonly TimeSpan PreparedWindow = TimeSpan.FromMinutes(1);
    private static readonly ConcurrentDictionary<string, PreparedOpen> Prepared =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Guards a production store before its read/write connection can interpret the database.
    /// The result remains available to the store for diagnostics after a recoverable action.
    /// </summary>
    public static DatabaseGuardResult PrepareForOpen(
        string databasePath, int supportedVersion, string storeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeName);
        var fullPath = Path.GetFullPath(databasePath);
        DatabaseGuardResult result;
        var age = TimeSpan.Zero;
        if (Prepared.TryRemove(fullPath, out var prepared)
            && prepared.Version == supportedVersion
            && (age = DateTimeOffset.UtcNow - prepared.At) >= TimeSpan.Zero
            && age <= PreparedWindow)
        {
            result = prepared.Result;
        }
        else
        {
            result = Prepare(fullPath, supportedVersion, File.Exists(fullPath));
            Prepared.TryRemove(fullPath, out _);
        }

        if (!result.CanOpen)
        {
            var exception = new InvalidDataException(
                $"The {storeName} database cannot be opened safely ({result.Action}).");
            exception.Data[ExceptionActionKey] = result.Action;
            throw exception;
        }

        return result;
    }

    /// <summary>
    /// Prepares a database for opening. <paramref name="preexisting"/> must describe the file
    /// before this launch created it: quarantine and backups are meaningless for a fresh file.
    /// </summary>
    public static DatabaseGuardResult Prepare(
        string databasePath,
        int supportedVersion,
        bool preexisting,
        IDatabaseGuardFileSystem? fileSystem = null,
        Func<DateTimeOffset>? now = null,
        Func<string>? stampFactory = null,
        int backupRotations = 3)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(supportedVersion, 1);
        var fs = fileSystem ?? new PhysicalDatabaseGuardFileSystem();
        var physical = fileSystem is null;
        var recovery = RecoverQuarantine(databasePath, fs);
        if (recovery.State == QuarantineRecoveryState.Failed)
        {
            return Complete(DatabaseGuardResult.Failed(DatabaseGuardAction.QuarantineFailed));
        }

        if (recovery.State == QuarantineRecoveryState.Quarantined)
        {
            return Complete(DatabaseGuardResult.Quarantined(recovery.ArtifactPath!));
        }

        if (recovery.State == QuarantineRecoveryState.RolledBack)
        {
            preexisting = true;
        }

        var probe = fs.Probe(databasePath);
        DatabaseGuardResult Complete(DatabaseGuardResult result)
        {
            if (physical && result.Action is DatabaseGuardAction.Quarantined or DatabaseGuardAction.BackedUp)
            {
                Prepared[Path.GetFullPath(databasePath)] = new PreparedOpen(
                    supportedVersion, DateTimeOffset.UtcNow, result);
            }

            return result;
        }

        // A future-version store is never opened, backed up or quarantined: the bytes belong to
        // the build that wrote them, and this build's SQL must not interpret its tables.
        if (probe.UserVersion > supportedVersion)
        {
            return Complete(DatabaseGuardResult.Refused());
        }

        if (!preexisting || !probe.Exists)
        {
            return Complete(DatabaseGuardResult.Open());
        }

        if (probe.IsDamaged)
        {
            var stamp = stampFactory is null ? DefaultStamp(now ?? (() => DateTimeOffset.UtcNow)) : stampFactory();
            var quarantined = Quarantine(databasePath, fs, stamp);
            return quarantined is null
                ? Complete(DatabaseGuardResult.Failed(DatabaseGuardAction.QuarantineFailed))
                : Complete(DatabaseGuardResult.Quarantined(quarantined));
        }

        if (!probe.CanOpen)
        {
            // A lock or a read-only volume may clear later. Do not destroy the file for it.
            return Complete(DatabaseGuardResult.Unavailable());
        }

        if (probe.UserVersion < supportedVersion)
        {
            var backup = BackupBeforeMigration(databasePath, fs, backupRotations);
            return backup is null
                ? Complete(DatabaseGuardResult.Failed(DatabaseGuardAction.BackupFailed))
                : Complete(DatabaseGuardResult.BackedUp(backup));
        }

        return Complete(DatabaseGuardResult.Open());
    }

    /// <summary>
    /// Renames the database and any WAL/SHM siblings aside under one durable intent. Ordinary
    /// I/O failures roll every completed move back; crash recovery finishes a move intent or
    /// completes a rollback before the caller may open the source path.
    /// </summary>
    public static string? Quarantine(string databasePath, IDatabaseGuardFileSystem fs, string stamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(stamp);
        ArgumentNullException.ThrowIfNull(fs);

        var recovery = RecoverQuarantine(databasePath, fs);
        if (recovery.State == QuarantineRecoveryState.Quarantined)
        {
            return recovery.ArtifactPath;
        }

        if (recovery.State == QuarantineRecoveryState.Failed)
        {
            return null;
        }

        var requestedDestination = databasePath + ".corrupt-" + stamp;
        var moves = new List<QuarantineMove>();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var source = databasePath + suffix;
            if (!fs.Exists(source))
            {
                continue;
            }

            var destination = requestedDestination + suffix;
            if (fs.Exists(destination))
            {
                var suffixPart = Guid.NewGuid().ToString("N")[..8];
                destination = databasePath + ".corrupt-" + stamp + "-" + suffixPart + suffix;
            }

            moves.Add(new QuarantineMove(source, destination));
        }

        var mainMove = moves.SingleOrDefault(move => move.Source == databasePath);
        if (mainMove is null)
        {
            return null;
        }

        var intentPath = QuarantineIntentPath(databasePath);
        var intent = new QuarantineIntent(
            mainMove.Destination, QuarantinePhase.Move, [.. moves]);
        try
        {
            fs.WriteAllText(intentPath, JsonSerializer.Serialize(intent));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        foreach (var move in moves)
        {
            try
            {
                fs.Move(move.Source, move.Destination);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                RollBackQuarantine(fs, intentPath, intent);
                return null;
            }
        }

        try
        {
            fs.Delete(intentPath);
            return mainMove.Destination;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RollBackQuarantine(fs, intentPath, intent);
            return null;
        }
    }

    /// <summary>
    /// Copies a database to <c>&lt;name&gt;.bak</c> before a migration and rotates the older
    /// copies to <c>.bak.1</c> and <c>.bak.2</c>. The copy stays in the source directory.
    /// </summary>
    public static string? BackupBeforeMigration(
        string databasePath, IDatabaseGuardFileSystem fs, int backupRotations = 3)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentOutOfRangeException.ThrowIfLessThan(backupRotations, 1);

        var backup = databasePath + ".bak";
        var count = Math.Max(1, backupRotations);
        try
        {
            if (count > 1)
            {
                var oldest = backup + "." + (count - 1).ToString(CultureInfo.InvariantCulture);
                if (fs.Exists(oldest))
                {
                    fs.Delete(oldest);
                }

                for (var index = count - 2; index >= 1; index--)
                {
                    var source = backup + "." + index.ToString(CultureInfo.InvariantCulture);
                    var target = backup + "." + (index + 1).ToString(CultureInfo.InvariantCulture);
                    if (fs.Exists(source))
                    {
                        fs.Move(source, target);
                    }
                }

                if (fs.Exists(backup))
                {
                    fs.Move(backup, backup + ".1");
                }
            }
            else if (fs.Exists(backup))
            {
                fs.Delete(backup);
            }

            fs.Copy(databasePath, backup);
            return backup;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string DefaultStamp(Func<DateTimeOffset> now)
    {
        var value = now().UtcDateTime;
        var baseStamp = value.ToString("yyyy-MM-ddTHH-mm-ss.fff", CultureInfo.InvariantCulture);
        var unique = RandomNumberGenerator.GetInt32(0, int.MaxValue).ToString("X8", CultureInfo.InvariantCulture);
        return baseStamp + "-" + unique;
    }

    internal static string QuarantineIntentPath(string databasePath) =>
        databasePath + ".quarantine-intent";

    private static QuarantineRecovery RecoverQuarantine(
        string databasePath, IDatabaseGuardFileSystem fs)
    {
        var intentPath = QuarantineIntentPath(databasePath);
        if (!fs.Exists(intentPath))
        {
            return QuarantineRecovery.None;
        }

        QuarantineIntent? intent;
        try
        {
            var json = fs.ReadAllText(intentPath);
            intent = json is null ? null : JsonSerializer.Deserialize<QuarantineIntent>(json);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return QuarantineRecovery.Failed;
        }

        if (intent is null || !ValidIntent(databasePath, intent))
        {
            return QuarantineRecovery.Failed;
        }

        if (intent.Phase == QuarantinePhase.Rollback)
        {
            return RollForwardRollback(fs, intentPath, intent);
        }

        foreach (var move in intent.Moves)
        {
            var sourceExists = fs.Exists(move.Source);
            var destinationExists = fs.Exists(move.Destination);
            try
            {
                if (sourceExists && !destinationExists)
                {
                    fs.Move(move.Source, move.Destination);
                }
                else if (sourceExists || !destinationExists)
                {
                    return QuarantineRecovery.Failed;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return QuarantineRecovery.Failed;
            }
        }

        try
        {
            fs.Delete(intentPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return QuarantineRecovery.Failed;
        }

        return new QuarantineRecovery(
            QuarantineRecoveryState.Quarantined, intent.ArtifactPath);
    }

    private static void RollBackQuarantine(
        IDatabaseGuardFileSystem fs,
        string intentPath,
        QuarantineIntent intent)
    {
        var rollbackIntent = intent with { Phase = QuarantinePhase.Rollback };
        try
        {
            fs.WriteAllText(intentPath, JsonSerializer.Serialize(rollbackIntent));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The original move intent remains recoverable by rolling forward.
        }

        var restored = RollBackMoves(fs, intent.Moves.Reverse());
        if (!restored)
        {
            return;
        }

        try
        {
            fs.Delete(intentPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A rollback-complete intent is retried before the next probe.
        }
    }

    private static QuarantineRecovery RollForwardRollback(
        IDatabaseGuardFileSystem fs,
        string intentPath,
        QuarantineIntent intent)
    {
        if (!RollBackMoves(fs, intent.Moves.Reverse()))
        {
            return QuarantineRecovery.Failed;
        }

        try
        {
            fs.Delete(intentPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return QuarantineRecovery.Failed;
        }

        return QuarantineRecovery.RolledBack;
    }

    private static bool RollBackMoves(
        IDatabaseGuardFileSystem fs,
        IEnumerable<QuarantineMove> moves)
    {
        var restored = true;
        foreach (var move in moves)
        {
            var sourceExists = fs.Exists(move.Source);
            var destinationExists = fs.Exists(move.Destination);
            if (sourceExists && !destinationExists)
            {
                continue;
            }

            if (!sourceExists && destinationExists)
            {
                try
                {
                    fs.Move(move.Destination, move.Source);
                    continue;
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    restored = false;
                    continue;
                }
            }

            restored = false;
        }

        return restored;
    }

    private static bool ValidIntent(string databasePath, QuarantineIntent intent)
    {
        var allowedSources = new[]
        {
            databasePath, databasePath + "-wal", databasePath + "-shm"
        };
        if (intent.Moves.Count == 0
            || intent.Moves.Select(move => move.Source).Distinct(StringComparer.Ordinal).Count()
                != intent.Moves.Count
            || intent.Moves.Any(move =>
                !allowedSources.Contains(move.Source, StringComparer.Ordinal)
                || string.IsNullOrWhiteSpace(move.Destination)
                || move.Source == move.Destination))
        {
            return false;
        }

        return intent.Moves.Any(move =>
            move.Source == databasePath && move.Destination == intent.ArtifactPath);
    }

    private enum QuarantinePhase
    {
        Move,
        Rollback
    }

    private sealed record QuarantineIntent(
        string ArtifactPath,
        QuarantinePhase Phase,
        IReadOnlyList<QuarantineMove> Moves);

    private sealed record QuarantineMove(string Source, string Destination);

    private enum QuarantineRecoveryState
    {
        None,
        RolledBack,
        Quarantined,
        Failed
    }

    private readonly record struct QuarantineRecovery(
        QuarantineRecoveryState State, string? ArtifactPath = null)
    {
        public static QuarantineRecovery None => new(QuarantineRecoveryState.None);
        public static QuarantineRecovery RolledBack => new(QuarantineRecoveryState.RolledBack);
        public static QuarantineRecovery Failed => new(QuarantineRecoveryState.Failed);
    }

    private readonly record struct PreparedOpen(
        int Version, DateTimeOffset At, DatabaseGuardResult Result);
}
