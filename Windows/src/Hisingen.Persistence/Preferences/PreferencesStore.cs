using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Hisingen.Persistence.Storage;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Preferences;

/// <summary>
/// Typed, account- and vehicle-scoped preferences. Storage is a separate SQLite file with its
/// own application id: credentials, account bundles and history never live here. Values are
/// coerced through their descriptor on read and write, so a corrupt or hand-edited value
/// degrades to the documented default instead of changing behavior.
/// </summary>
public sealed class PreferencesStore
{
    private const int ApplicationId = 0x48535052;
    private const int SchemaVersion = 2;
    private const int MaximumArchiveBytes = 1_000_000;

    /// <summary>
    /// How long (in <see cref="Environment.TickCount64"/> ticks, i.e. milliseconds) a validated
    /// file stamp may be reused without hashing the database and WAL again. See
    /// <see cref="PathCache"/> for the accepted cross-process tradeoff inside this window.
    /// </summary>
    internal const long StampLeaseMilliseconds = 500;

    private readonly string connectionString;
    private readonly string fullPath;

    /// <summary>
    /// Process-wide raw-value cache, one entry per database file. The projection path reads
    /// preferences hundreds of times per present, and every uncached read opened a fresh
    /// unpooled SQLite connection; at the 30 s live cadence that screening alone cost roughly
    /// two seconds of UI-thread time per minute. All instances on the same file share the
    /// cache, so a write through any of them is visible to the rest. Entries are validated
    /// against the database and WAL file stamps: a file replaced or written by another
    /// process moves the stamp and drops the cache, so a stale value can never outlive the
    /// file it came from — with one deliberate exception. The measured idle cost was the
    /// re-hash itself (hundreds to thousands of reads per present, each hashing the whole
    /// database plus WAL at roughly 10–50 µs, for about 1.7–3.4 s of UI-thread time per
    /// minute in live samples), so a validated stamp is now leased for
    /// <see cref="StampLeaseMilliseconds"/> ms: reads inside the lease trust the cached raw
    /// values without re-hashing, and the first read after the lease revalidates the stamp
    /// exactly as before. A write from another <i>process</i> can therefore stay invisible
    /// for up to one lease window; that is the accepted tradeoff (this is a single-instance
    /// app, so a concurrent writer process is essentially impossible). In-process mutators
    /// (<see cref="Write"/>, <see cref="Reset"/>, <see cref="ResetTransferable"/>,
    /// <see cref="ImportTransferable"/>, <see cref="EraseVehicle"/>,
    /// <see cref="EraseAllVehicles"/> and the constructor path) bypass the lease: they
    /// re-hash immediately and republish stamp, lease start and generation, so their own
    /// writes are visible on the very next read. A null entry is a proven miss (the row
    /// does not exist).
    /// <para>
    /// Locking: every field except <see cref="StampComputations"/> is guarded by
    /// <see cref="Gate"/>, and the tick source is only invoked under the gate (the default
    /// is <see cref="Environment.TickCount64"/>; a test source must be cheap and
    /// non-reentrant). Hashing never happens under the gate — it can block readers — so a
    /// revalidation or mutator hashes outside the gate and then publishes under it.
    /// <see cref="Generation"/> increments on every published mutation and on every
    /// stamp-change clear; a reader that hashed (or read the database) against an older
    /// generation discards its result instead of overwriting the fresher publication, and
    /// retries against the new lease. A stamp-unchanged revalidation does not bump the
    /// generation, so in-flight database readers under the same stamp may still cache.
    /// </para>
    /// </summary>
    private sealed class PathCache
    {
        public readonly object Gate = new();
        public readonly Dictionary<string, string?> Values = new(StringComparer.Ordinal);
        public string Stamp = string.Empty;
        public long StampValidatedTick;
        public bool HasStamp;
        public long Generation;
        public long StampComputations;
        public Func<long> TickSource = static () => Environment.TickCount64;
    }

    private static readonly ConcurrentDictionary<string, PathCache> PathCaches =
        new(StringComparer.OrdinalIgnoreCase);

    private PathCache Cache => PathCaches.GetOrAdd(fullPath, static _ => new PathCache());

    public PreferencesStore(string filePath)
        : this(filePath, null)
    {
    }

    /// <summary>
    /// Test seam: supplies the monotonic tick source for this file's stamp lease. The source
    /// lives on the shared <see cref="PathCache"/>, so it governs every instance on the same
    /// file; a null source leaves the cache's current source (the default
    /// <see cref="Environment.TickCount64"/>) untouched. The source must be cheap and must
    /// not call back into the store: it is invoked under the cache gate.
    /// </summary>
    internal PreferencesStore(string filePath, Func<long>? stampTickSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        GuardResult = DatabaseGuard.PrepareForOpen(Path.GetFullPath(filePath), SchemaVersion, "preferences");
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
            Migrate(connection, command);
            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The preferences database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The preferences database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
        fullPath = Path.GetFullPath(filePath);
        if (stampTickSource is not null)
        {
            var cache = Cache;
            lock (cache.Gate)
            {
                cache.TickSource = stampTickSource;
            }
        }

        // Migration may have inserted defaults; never trust entries another instance cached
        // against the pre-migration file.
        InvalidateCache();
    }

    /// <summary>
    /// Change stamp for one database file: a hash of the database and WAL contents. Neither
    /// mtime+length (an in-place update can land in the same timestamp quantum at the same
    /// file length) nor the SQLite header change counter (it does not move for WAL
    /// checkpoints on this platform) distinguishes every content change, so the stamp is
    /// the content itself. The preferences file is small (a few hundred rows), so hashing
    /// it per validation is still orders of magnitude cheaper than opening a connection
    /// and querying per read. On the sequential present path validation happens at most
    /// once per lease window per file (plus once per in-process mutation), so idle reads
    /// do not re-hash any more; concurrent readers racing an expiry may each hash once and
    /// discard all but the first publication.
    /// </summary>
    private static string StampOf(string path)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendFileHash(hash, path);
        AppendFileHash(hash, path + "-wal");
        return Convert.ToHexString(hash.GetCurrentHash());
    }

    /// <summary>
    /// Number of times this file's stamp has actually been hashed (revalidations, retries
    /// and mutator force-refreshes included). Test seam for the lease: a read inside the
    /// lease must not move this count.
    /// </summary>
    internal long StampComputationCount => Interlocked.Read(ref Cache.StampComputations);

    private string ComputeStamp(PathCache cache)
    {
        var stamp = StampOf(fullPath);
        Interlocked.Increment(ref cache.StampComputations);
        return stamp;
    }

    /// <summary>Caller must hold <see cref="PathCache.Gate"/>.</summary>
    private static bool StampLeaseIsFreshLocked(PathCache cache, long now) =>
        cache.HasStamp && now - cache.StampValidatedTick is >= 0 and < StampLeaseMilliseconds;

    /// <summary>Caller must hold <see cref="PathCache.Gate"/>.</summary>
    private static void PublishStampLocked(PathCache cache, string stamp)
    {
        cache.Stamp = stamp;
        cache.HasStamp = true;
        cache.StampValidatedTick = cache.TickSource();
    }

    private static void AppendFileHash(IncrementalHash hash, string path)
    {
        byte[]? buffer = null;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> length = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(length, stream.Length);
            hash.AppendData(length);
            buffer = ArrayPool<byte>.Shared.Rent(8192);
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                hash.AppendData(buffer.AsSpan(0, read));
            }
        }
        catch (FileNotFoundException)
        {
            hash.AppendData("absent"u8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An unreadable file must not serve stale values: fold in a marker no real
            // content produces, so the next readable stamp invalidates the cache.
            hash.AppendData("unreadable"u8);
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private static string EntryKey(PreferenceScope scope, string key) =>
        (int)scope.Kind + "\u001f" + (scope.Key ?? string.Empty) + "\u001f" + key;

    /// <summary>
    /// Drops cached raw values for this file and re-baselines the stamp. Mutators call this
    /// after their database write has committed: the stamp is hashed outside the gate (it
    /// can block readers) and published under it regardless of any live lease, together
    /// with a fresh lease start and a generation bump that discards racing readers.
    /// </summary>
    private void InvalidateCache()
    {
        var cache = Cache;
        var stamp = ComputeStamp(cache);
        lock (cache.Gate)
        {
            cache.Values.Clear();
            PublishStampLocked(cache, stamp);
            cache.Generation++;
        }
    }

    private void InvalidateCacheForScope(PreferenceScope scope)
    {
        var cache = Cache;
        var prefix = (int)scope.Kind + "\u001f" + (scope.Key ?? string.Empty) + "\u001f";
        var stamp = ComputeStamp(cache);
        lock (cache.Gate)
        {
            foreach (var entry in cache.Values.Keys.Where(
                         candidate => candidate.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                cache.Values.Remove(entry);
            }

            PublishStampLocked(cache, stamp);
            cache.Generation++;
        }
    }

    private void ForgetCached(PreferenceScope scope, string key)
    {
        var cache = Cache;
        var stamp = ComputeStamp(cache);
        lock (cache.Gate)
        {
            // Drop rather than publish the value: two concurrent writers can reach this point
            // in the reverse of their commit order, and the next read takes the committed row.
            cache.Values.Remove(EntryKey(scope, key));
            PublishStampLocked(cache, stamp);
            cache.Generation++;
        }
    }

    public DatabaseGuardResult GuardResult { get; }

    public T Get<T>(PreferenceDescriptor<T> descriptor, PreferenceScope scope = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var raw = Read(scope, descriptor.Key);
        if (raw is null)
        {
            return descriptor.Default;
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(raw);
            return value is null ? descriptor.Default : descriptor.Coerce(value);
        }
        catch (JsonException)
        {
            return descriptor.Default;
        }
    }

    public void Set<T>(PreferenceDescriptor<T> descriptor, T value, PreferenceScope scope = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var coerced = descriptor.Coerce(value);
        Write(scope, descriptor.Key, JsonSerializer.Serialize(coerced));
    }

    public int Reset(PreferenceScope scope)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM preferences WHERE scope_kind = $kind AND scope_key = $key
            """;
        BindScope(command, scope);
        var removed = command.ExecuteNonQuery();
        InvalidateCacheForScope(scope);
        return removed;
    }

    /// <summary>
    /// Returns presentation, feature, update and notification settings to their defaults.
    /// Identity, accounts, privacy consent, consent-derived switches and history keys are
    /// intentionally left alone.
    /// </summary>
    public int ResetTransferable()
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        var keys = ReadGlobalKeys(connection, transaction)
            .Where(PreferenceKeys.IsTransferable).ToArray();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM preferences WHERE scope_kind = 0 AND key = $key";
            var parameter = command.Parameters.Add("$key", SqliteType.Text);
            var removed = 0;
            foreach (var key in keys)
            {
                parameter.Value = key;
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            InvalidateCache();
            return removed;
        }
    }

    public string ExportTransferable()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT key, value FROM preferences
            WHERE scope_kind = 0 ORDER BY key
            """;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            if (PreferenceKeys.IsTransferable(key))
            {
                values[key] = reader.GetString(1);
            }
        }

        return JsonSerializer.Serialize(values);
    }

    /// <summary>
    /// Validates and replaces transferable keys. Every non-transferable key, including consent,
    /// automation and identity switches, is skipped so a macOS archive still imports the settings
    /// this build accepts. A credential-shaped key or an invalid value for a transferable key
    /// refuses the whole archive and changes nothing.
    /// </summary>
    public void ImportTransferable(string archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (System.Text.Encoding.UTF8.GetByteCount(archive) > MaximumArchiveBytes)
        {
            throw new InvalidDataException("The settings archive is too large.");
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var document = ParseArchive(archive))
        {
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var key = property.Name;
                if (CredentialKeyDetector.IsCredentialKey(key))
                {
                    throw new InvalidDataException("The settings archive contains a credential key.");
                }

                if (!PreferenceKeys.IsTransferable(key))
                {
                    continue;
                }

                if (!PreferenceKeys.TryNormalizeTransferValue(
                        key, property.Value, out var normalized, out _))
                {
                    throw new InvalidDataException("The settings archive contains an unsupported value.");
                }

                values[key] = normalized;
            }
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        var keys = ReadGlobalKeys(connection, transaction)
            .Where(PreferenceKeys.IsTransferable).ToArray();
        using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM preferences WHERE scope_kind = 0 AND key = $key";
        var deleted = delete.Parameters.AddWithValue("$key", string.Empty);
        foreach (var key in keys)
        {
            deleted.Value = key;
            delete.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO preferences (scope_kind, scope_key, key, value)
            VALUES (0, '', $key, $value)
            ON CONFLICT (scope_kind, scope_key, key) DO UPDATE SET value = excluded.value
            """;
        var writeKey = insert.Parameters.AddWithValue("$key", string.Empty);
        var writeValue = insert.Parameters.AddWithValue("$value", string.Empty);
        foreach (var (key, value) in values)
        {
            writeKey.Value = key;
            writeValue.Value = value;
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        InvalidateCache();
    }

    /// <summary>Removes one vehicle's preferences. Derived mirrors go before reader-authored ones.</summary>
    public int EraseVehicle(string vin, bool derivedOnly = false)
    {
        var scope = PreferenceScope.Vehicle(vin);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        var keys = derivedOnly ? PreferenceKeys.VehicleDerivedKeys : PreferenceKeys.VehicleKeys;
        var inList = string.Join(", ", keys.Select((_, index) => $"$key{index}"));
        command.CommandText = $"""
            DELETE FROM preferences
            WHERE scope_kind = 2 AND scope_key = $key AND key IN ({inList})
            """;
        command.Parameters.AddWithValue("$key", scope.Key);
        for (var index = 0; index < keys.Length; index++)
        {
            command.Parameters.AddWithValue($"$key{index}", keys[index]);
        }

        var removed = command.ExecuteNonQuery();
        InvalidateCache();
        return removed;
    }

    /// <summary>
    /// Removes every per-VIN preference, including keys this build does not know about, then
    /// compacts the file so erased names, themes and cached snapshots do not remain in free pages
    /// or the write-ahead journal. Global and account settings are left alone.
    /// </summary>
    public int EraseAllVehicles()
    {
        using var connection = OpenConnection(connectionString);
        using (var secure = connection.CreateCommand())
        {
            secure.CommandText = "PRAGMA secure_delete = ON";
            secure.ExecuteNonQuery();
        }

        int removed;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM preferences WHERE scope_kind = 2";
            removed = command.ExecuteNonQuery();
        }

        using var cleanup = connection.CreateCommand();
        cleanup.CommandText = "VACUUM";
        cleanup.ExecuteNonQuery();
        cleanup.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        if ((long)cleanup.ExecuteScalar()! != 0)
        {
            throw new IOException("Vehicle preferences were erased, but the SQLite journal could not be truncated.");
        }

        InvalidateCache();
        return removed;
    }

    public IReadOnlyList<string> Keys(PreferenceScope scope)
    {
        using var connection = OpenConnection(connectionString);
        return ReadKeys(connection, scope);
    }

    private string? Read(PreferenceScope scope, string key)
    {
        var cache = Cache;
        var entryKey = EntryKey(scope, key);
        while (true)
        {
            long generation;
            string stampBaseline;
            bool leaseFresh;
            lock (cache.Gate)
            {
                leaseFresh = StampLeaseIsFreshLocked(cache, cache.TickSource());
                if (leaseFresh && cache.Values.TryGetValue(entryKey, out var hit))
                {
                    return hit;
                }

                generation = cache.Generation;
                stampBaseline = cache.Stamp;
            }

            if (!leaseFresh)
            {
                // Revalidate outside the gate so hashing never blocks other readers.
                var stamp = ComputeStamp(cache);
                bool retry;
                lock (cache.Gate)
                {
                    if (cache.Generation != generation)
                    {
                        // A mutator (or a stamp-change clear) published while this hash
                        // was in flight. Discard it instead of overwriting the fresher
                        // publication with a possibly stale file snapshot, and retry
                        // against the new lease.
                        retry = true;
                    }
                    else
                    {
                        retry = false;
                        if (stamp != cache.Stamp)
                        {
                            cache.Values.Clear();
                            // Invalidate database readers still running against the old
                            // stamp so they cannot cache a pre-change value afterwards.
                            cache.Generation++;
                        }

                        PublishStampLocked(cache, stamp);
                        if (cache.Values.TryGetValue(entryKey, out var hit))
                        {
                            return hit;
                        }

                        generation = cache.Generation;
                        stampBaseline = cache.Stamp;
                    }
                }

                if (retry)
                {
                    continue;
                }
            }

            string? raw;
            using (var connection = OpenConnection(connectionString))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT value FROM preferences WHERE scope_kind = $kind AND scope_key = $key AND key = $name
                    """;
                BindScope(command, scope);
                command.Parameters.AddWithValue("$name", key);
                raw = command.ExecuteScalar() as string;
            }

            lock (cache.Gate)
            {
                // Cache only against the stamp and generation this read started from: an
                // in-process mutator or a stamp-change clear bumps the generation, and the
                // next call re-reads instead of trusting this value. No second hash is
                // needed — inside a fresh lease the generation is the proof, and an
                // external-process write landing mid-read is picked up at the next expiry.
                if (cache.Generation == generation && cache.Stamp == stampBaseline)
                {
                    cache.Values[entryKey] = raw;
                }
            }

            return raw;
        }
    }

    private void Write(PreferenceScope scope, string key, string value)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO preferences (scope_kind, scope_key, key, value)
            VALUES ($kind, $key, $name, $value)
            ON CONFLICT (scope_kind, scope_key, key) DO UPDATE SET value = excluded.value
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$name", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
        ForgetCached(scope, key);
    }

    private static IReadOnlyList<string> ReadGlobalKeys(
        SqliteConnection connection, SqliteTransaction? transaction = null) =>
        ReadKeys(connection, PreferenceScope.Global, transaction);

    private static IReadOnlyList<string> ReadKeys(
        SqliteConnection connection,
        PreferenceScope scope,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT key FROM preferences WHERE scope_kind = $kind AND scope_key = $key ORDER BY key";
        BindScope(command, scope);
        var keys = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    private static void BindScope(SqliteCommand command, PreferenceScope scope)
    {
        command.Parameters.AddWithValue("$kind", (int)scope.Kind);
        // `default(PreferenceScope)` is the global scope; a default struct has a null Key.
        command.Parameters.AddWithValue("$key", scope.Key ?? string.Empty);
    }

    private static JsonDocument ParseArchive(string archive)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(archive);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The settings archive is not valid JSON.", exception);
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new InvalidDataException("The settings archive must be a JSON object.");
        }

        return document;
    }

    private static void Migrate(SqliteConnection connection, SqliteCommand command)
    {
        command.CommandText = "PRAGMA application_id";
        var applicationId = (long)command.ExecuteScalar()!;
        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        if (applicationId != 0 && applicationId != ApplicationId)
        {
            throw new InvalidDataException("This file is not a Hisingen preferences database.");
        }

        if (version is 0 && applicationId == 0)
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
            if ((long)command.ExecuteScalar()! != 0)
            {
                throw new InvalidDataException("The file already contains a different database.");
            }
        }
        else if (version is < 1 or > SchemaVersion)
        {
            throw new InvalidDataException("This preferences database has an unsupported version.");
        }

        if (version == 1)
        {
            command.CommandText = FormattableString.Invariant($"""
                ALTER TABLE preferences RENAME TO preferences_v1;
                CREATE TABLE preferences (
                    scope_kind INTEGER NOT NULL CHECK (scope_kind IN (0, 1, 2)),
                    scope_key TEXT NOT NULL,
                    key TEXT NOT NULL,
                    value TEXT NOT NULL,
                    PRIMARY KEY (scope_kind, scope_key, key)
                ) STRICT;
                INSERT INTO preferences (scope_kind, scope_key, key, value)
                    SELECT 0, '', key, value FROM preferences_v1;
                DROP TABLE preferences_v1;
                PRAGMA application_id = {ApplicationId};
                PRAGMA user_version = 2;
                """);
        }
        else
        {
            command.CommandText = FormattableString.Invariant($"""
                CREATE TABLE IF NOT EXISTS preferences (
                    scope_kind INTEGER NOT NULL CHECK (scope_kind IN (0, 1, 2)),
                    scope_key TEXT NOT NULL,
                    key TEXT NOT NULL,
                    value TEXT NOT NULL,
                    PRIMARY KEY (scope_kind, scope_key, key)
                ) STRICT;
                PRAGMA application_id = {ApplicationId};
                PRAGMA user_version = {SchemaVersion};
                """);
        }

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
