using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.History;

public sealed partial class VehicleHistoryStore
{
    public const int DefaultSnapshotPageSize = 500;

    /// <summary>
    /// A frozen view of one scope and kind, read newest first in keyset pages. Rows added,
    /// changed or removed after it opens are not seen, so repeated passes return the same rows.
    /// Dispose it promptly: an open view delays journal truncation, including during an erase.
    /// </summary>
    public HistorySnapshot OpenSnapshot(
        TripHistoryScope scope, HistoryKind kind, int pageSize = DefaultSnapshotPageSize)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        var connection = OpenConnection(connectionString);
        try
        {
            var transaction = connection.BeginTransaction(deferred: true);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            BindScope(command, scope);
            command.Parameters.AddWithValue("$kind", (int)kind);
            // The first read is what fixes the WAL snapshot.
            command.CommandText = $"SELECT COUNT(*) FROM history_records WHERE {ScopeFilter} AND kind = $kind";
            var count = (long)command.ExecuteScalar()!;
            return new HistorySnapshot(connection, transaction, scope, kind, pageSize, count);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public sealed class HistorySnapshot : IDisposable
    {
        private readonly SqliteConnection connection;
        private readonly SqliteTransaction transaction;
        private readonly TripHistoryScope scope;
        private readonly HistoryKind kind;
        private readonly int pageSize;

        internal HistorySnapshot(SqliteConnection connection, SqliteTransaction transaction,
            TripHistoryScope scope, HistoryKind kind, int pageSize, long count)
        {
            this.connection = connection;
            this.transaction = transaction;
            this.scope = scope;
            this.kind = kind;
            this.pageSize = pageSize;
            Count = count;
        }

        public long Count { get; }

        /// <summary>Enumerates the view. Only one page is held at a time.</summary>
        public IEnumerable<HistoryRecord> Read(CancellationToken cancellationToken = default)
        {
            var page = new List<HistoryRecord>(pageSize);
            (long Ticks, long Id)? cursor = null;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadPage(page, cursor);
                foreach (var record in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return record;
                }

                if (page.Count < pageSize)
                {
                    yield break;
                }

                cursor = (page[^1].RecordedAt.UtcTicks, page[^1].Id);
            }
        }

        private void ReadPage(List<HistoryRecord> page, (long Ticks, long Id)? cursor)
        {
            page.Clear();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            BindScope(command, scope);
            command.Parameters.AddWithValue("$kind", (int)kind);
            command.Parameters.AddWithValue("$limit", pageSize);
            var after = string.Empty;
            if (cursor is { } last)
            {
                after = " AND (recorded_ticks, id) < ($ticks, $id)";
                command.Parameters.AddWithValue("$ticks", last.Ticks);
                command.Parameters.AddWithValue("$id", last.Id);
            }

            command.CommandText = $"""
                SELECT id, recorded_ticks, payload FROM history_records
                WHERE {ScopeFilter} AND kind = $kind{after}
                ORDER BY recorded_ticks DESC, id DESC LIMIT $limit
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                page.Add(new HistoryRecord(reader.GetInt64(0), kind,
                    new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero), reader.GetString(2)));
            }
        }

        public void Dispose()
        {
            transaction.Dispose();
            connection.Dispose();
        }
    }
}
