using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Trips;

public readonly record struct TripHistoryPrivacy(bool PersistLocation, bool ErasePending);

public sealed partial class TripHistoryStore
{
    public sealed class Refresh
    {
        internal Refresh(TripHistoryStore store, TripHistoryScope scope, string revision)
        {
            Store = store;
            Scope = scope;
            Revision = revision;
        }

        internal TripHistoryStore Store { get; }
        internal TripHistoryScope Scope { get; }
        internal string Revision { get; }
    }

    public Refresh? BeginRefresh(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        var state = ReadPrivacy(command);
        if (state.Pending != EraseKind.None)
        {
            return null;
        }

        var revision = state.Revision;
        if (revision is null)
        {
            revision = Guid.NewGuid().ToString("N");
            WritePrivacy(command, revision, persistLocation: false, EraseKind.None);
        }

        transaction.Commit();
        return new Refresh(this, scope, revision);
    }

    public TripHistoryPrivacy GetPrivacy(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        BindScope(command, scope);
        var state = ReadPrivacy(command);
        return new TripHistoryPrivacy(state.PersistLocation, state.Pending != EraseKind.None);
    }

    public void SetLocationHistory(TripHistoryScope scope, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!enabled)
        {
            ClearLocations(scope);
            return;
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindScope(command, scope);
        var state = ReadPrivacy(command);
        if (state.Pending != EraseKind.None)
        {
            throw new InvalidOperationException("Finish clearing trip history before enabling location history.");
        }

        if (!state.PersistLocation)
        {
            WritePrivacy(command, Guid.NewGuid().ToString("N"), persistLocation: true, EraseKind.None);
        }

        transaction.Commit();
    }

    public int ClearLocations(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Hisingen.Persistence.History.CoordinatedEraseRegistry.HistoryFor(this) is { } history
            ? new Hisingen.Persistence.History.HistoryEraseCoordinator(history, this)
                .ClearLocations(scope)
            : StartErase(scope, EraseKind.Locations);
    }

    public int Erase(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Hisingen.Persistence.History.CoordinatedEraseRegistry.HistoryFor(this) is { } history
            ? new Hisingen.Persistence.History.HistoryEraseCoordinator(history, this).Erase(scope)
            : StartErase(scope, EraseKind.All);
    }

    internal void BeginLocationErase(TripHistoryScope scope) => BeginErase(scope, EraseKind.Locations);

    internal void BeginFullErase(TripHistoryScope scope) => BeginErase(scope, EraseKind.All);

    internal IReadOnlyList<TripHistoryScope> StoredScopes()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, account_id, vin FROM trip_samples
            UNION SELECT provider, account_id, vin FROM trip_privacy
            """;
        using var reader = command.ExecuteReader();
        var scopes = new List<TripHistoryScope>();
        while (reader.Read())
        {
            scopes.Add(new TripHistoryScope(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }
        return scopes;
    }

    private int StartErase(TripHistoryScope scope, EraseKind kind)
    {
        BeginErase(scope, kind);
        return RetryPendingErase(scope);
    }

    private void BeginErase(TripHistoryScope scope, EraseKind kind)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using (var connection = OpenConnection(connectionString))
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            BindScope(command, scope);
            var state = ReadPrivacy(command);
            var pending = state.Pending == EraseKind.All ? EraseKind.All : kind;
            var revision = state.Pending == EraseKind.All
                ? state.Revision!
                : Guid.NewGuid().ToString("N");
            WritePrivacy(command, revision, persistLocation: false, pending);
            transaction.Commit();
        }
    }

    /// <summary>
    /// Removes every scope's samples and privacy rows, including pending barriers. The database
    /// is compacted and its WAL truncated so the rows do not remain in free pages or the journal.
    /// </summary>
    public int EraseAllLocalData()
    {
        using var connection = OpenConnection(connectionString);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA secure_delete = ON";
            command.ExecuteNonQuery();
        }

        int changed;
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM trip_samples;
                DELETE FROM trip_privacy;
                """;
            changed = command.ExecuteNonQuery();
            transaction.Commit();
        }

        using var cleanup = connection.CreateCommand();
        cleanup.CommandText = "VACUUM";
        cleanup.ExecuteNonQuery();
        cleanup.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)cleanup.ExecuteScalar()! != 0)
        {
            throw new IOException("Trip history was erased, but the SQLite journal could not be truncated.");
        }

        return changed;
    }

    public int RetryPendingErase(TripHistoryScope scope) => RetryPendingErase(scope, 3);

    /// <summary>
    /// Resumes every trip erase left pending by an earlier run, across all scopes. Admission stays
    /// closed for a scope until its erase finishes, so the host calls this at startup.
    /// </summary>
    public int ResumePendingErases()
    {
        var coordinated = Hisingen.Persistence.History.CoordinatedEraseRegistry.HistoryFor(this);
        var completed = coordinated?.CoordinatedErases().Count > 0
            ? coordinated.ResumePendingErases()
            : 0;
        var scopes = new List<TripHistoryScope>();
        using (var connection = OpenConnection(connectionString))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT provider, account_id, vin FROM trip_privacy WHERE pending_erase <> 0";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                scopes.Add(new TripHistoryScope(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        return completed + scopes.Sum(scope => RetryPendingErase(scope, 3));
    }

    private int RetryPendingErase(TripHistoryScope scope, int attempts)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        command.ExecuteNonQuery();
        BindScope(command, scope);

        PrivacyState state;
        int changed;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            state = ReadPrivacy(command);
            if (state.Pending == EraseKind.None)
            {
                return 0;
            }

            command.CommandText = state.Pending == EraseKind.All
                ? $"DELETE FROM trip_samples WHERE {ScopeFilter}"
                : $"""
                    UPDATE trip_samples SET latitude = NULL, longitude = NULL
                    WHERE {ScopeFilter} AND (latitude IS NOT NULL OR longitude IS NOT NULL)
                    """;
            changed = command.ExecuteNonQuery();
            transaction.Commit();
            command.Transaction = null;
        }

        if (changed > 0)
        {
            using var cleanup = connection.CreateCommand();
            cleanup.CommandText = "VACUUM";
            cleanup.ExecuteNonQuery();
            cleanup.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            if ((long)cleanup.ExecuteScalar()! != 0)
            {
                throw new IOException("Trip history rows were cleared, but the SQLite journal could not be truncated.");
            }
        }

        command.CommandText = state.Pending == EraseKind.All
            ? $"DELETE FROM trip_privacy WHERE {ScopeFilter} AND revision = $revision"
            : $"UPDATE trip_privacy SET pending_erase = 0 WHERE {ScopeFilter} AND revision = $revision";
        command.Parameters.AddWithValue("$revision", state.Revision!);
        var finalized = command.ExecuteNonQuery();
        if (finalized == 0 && attempts > 0)
        {
            // A concurrent erase replaced the revision while compaction was running. That
            // erase owns the final transition; retry so the caller is not told that a
            // superseded revision completed successfully. Admission stays fail-closed
            // until one of the retries removes the pending state.
            return RetryPendingErase(scope, attempts - 1);
        }

        if (finalized == 0)
        {
            throw new IOException("The trip erase revision remained superseded after retry.");
        }

        return changed;
    }

    private static PrivacyState ReadPrivacy(SqliteCommand command)
    {
        command.CommandText = $"""
            SELECT revision, persist_location, pending_erase FROM trip_privacy WHERE {ScopeFilter}
            """;
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new PrivacyState(reader.GetString(0), reader.GetBoolean(1), (EraseKind)reader.GetInt32(2))
            : default;
    }

    private static void WritePrivacy(SqliteCommand command, string revision, bool persistLocation, EraseKind pending)
    {
        command.CommandText = """
            INSERT INTO trip_privacy (provider, account_id, vin, revision, persist_location, pending_erase)
            VALUES ($provider, $account, $vin, $revision, $persistLocation, $pending)
            ON CONFLICT (provider, account_id, vin) DO UPDATE SET
                revision = excluded.revision,
                persist_location = excluded.persist_location,
                pending_erase = excluded.pending_erase
            """;
        command.Parameters.AddWithValue("$revision", revision);
        command.Parameters.AddWithValue("$persistLocation", persistLocation);
        command.Parameters.AddWithValue("$pending", (int)pending);
        command.ExecuteNonQuery();
    }

    private enum EraseKind { None, Locations, All }

    private readonly record struct PrivacyState(string? Revision, bool PersistLocation, EraseKind Pending);
}
