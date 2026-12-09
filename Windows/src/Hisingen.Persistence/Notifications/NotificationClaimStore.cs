using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Notifications;

/// <summary>
/// Durable once-per-day notification claims. A claim is written before the banner reaches the
/// shell, so a restart inside the same local day cannot send the same alert twice. Keys use the
/// opaque <see cref="NotificationVehicleReference"/>, never a VIN, address or token.
/// </summary>
public interface INotificationClaimStore
{
    bool TryClaim(string key, DateTimeOffset at);

    void Clear();
}

public static class NotificationClaimLimits
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    public const int MaximumClaims = 4096;
}

/// <summary>A process-lifetime claim store for tests and hosts without a writable data folder.</summary>
public sealed class InMemoryNotificationClaimStore : INotificationClaimStore
{
    private readonly Dictionary<string, DateTimeOffset> claimed = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public bool TryClaim(string key, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (gate)
        {
            Prune(at);
            return claimed.TryAdd(key, at);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            claimed.Clear();
        }
    }

    private void Prune(DateTimeOffset at)
    {
        var cutoff = at - NotificationClaimLimits.Retention;
        foreach (var expired in claimed.Where(pair => pair.Value < cutoff)
                     .Select(pair => pair.Key).ToArray())
        {
            claimed.Remove(expired);
        }

        var excess = claimed.Count - NotificationClaimLimits.MaximumClaims;
        if (excess > 0)
        {
            foreach (var old in claimed.OrderBy(pair => pair.Value).Take(excess)
                         .Select(pair => pair.Key).ToArray())
            {
                claimed.Remove(old);
            }
        }
    }
}

/// <summary>SQLite claim ledger. The table stores only the opaque key and its UTC ticks.</summary>
public sealed class NotificationClaimStore : INotificationClaimStore
{
    private const int ApplicationId = 0x4E434C41;
    private const int SchemaVersion = 1;
    private const string FileName = "notification-claims.sqlite3";

    private readonly string connectionString;

    public NotificationClaimStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var options = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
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
            var applicationId = command.ExecuteScalar() is long applied ? applied : 0;
            command.CommandText = "PRAGMA user_version";
            var version = command.ExecuteScalar() is long stored ? stored : 0;
            if (applicationId == 0 && version == 0)
            {
                command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
                if (command.ExecuteScalar() is not 0L)
                {
                    throw new InvalidDataException("The file already contains a different database.");
                }

                command.CommandText = FormattableString.Invariant($"""
                    CREATE TABLE notification_claims (
                        claim_key TEXT PRIMARY KEY NOT NULL,
                        claimed_ticks INTEGER NOT NULL
                    ) STRICT;
                    PRAGMA application_id = {ApplicationId};
                    PRAGMA user_version = {SchemaVersion};
                    """);
                command.ExecuteNonQuery();
            }
            else if (applicationId != ApplicationId || version != SchemaVersion)
            {
                throw new InvalidDataException("This notification claim database has an unsupported format or version.");
            }

            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The notification claim database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The notification claim database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
    }

    /// <summary>The per-user location the app uses. A failure to create it leaves the caller on the
    /// in-memory store rather than blocking every banner.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Hisingen",
        FileName);

    public static NotificationClaimStore? TryCreate(string? filePath = null)
    {
        try
        {
            return new NotificationClaimStore(filePath ?? DefaultPath);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool TryClaim(string key, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO notification_claims (claim_key, claimed_ticks)
            VALUES ($key, $at)
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$at", at.UtcTicks);
        var claimed = command.ExecuteNonQuery() == 1;

        using (var cleanup = connection.CreateCommand())
        {
            cleanup.CommandText = "DELETE FROM notification_claims WHERE claimed_ticks < $cutoff";
            cleanup.Parameters.AddWithValue(
                "$cutoff", at.UtcTicks - NotificationClaimLimits.Retention.Ticks);
            cleanup.ExecuteNonQuery();
        }

        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM notification_claims";
            var total = count.ExecuteScalar() is long value ? value : 0;
            if (total > NotificationClaimLimits.MaximumClaims)
            {
                using var trim = connection.CreateCommand();
                trim.CommandText = """
                    DELETE FROM notification_claims WHERE claim_key IN (
                        SELECT claim_key FROM notification_claims
                        ORDER BY claimed_ticks LIMIT $excess)
                    """;
                trim.Parameters.AddWithValue("$excess", total - NotificationClaimLimits.MaximumClaims);
                trim.ExecuteNonQuery();
            }
        }

        return claimed;
    }

    public void Clear()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM notification_claims";
        command.ExecuteNonQuery();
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
