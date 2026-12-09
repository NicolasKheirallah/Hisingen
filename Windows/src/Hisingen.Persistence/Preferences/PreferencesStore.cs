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
    private readonly string connectionString;

    public PreferencesStore(string filePath)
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
        return command.ExecuteNonQuery();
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

        return command.ExecuteNonQuery();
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

        return removed;
    }

    public IReadOnlyList<string> Keys(PreferenceScope scope)
    {
        using var connection = OpenConnection(connectionString);
        return ReadKeys(connection, scope);
    }

    private string? Read(PreferenceScope scope, string key)
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT value FROM preferences WHERE scope_kind = $kind AND scope_key = $key AND key = $name
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$name", key);
        return command.ExecuteScalar() as string;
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
