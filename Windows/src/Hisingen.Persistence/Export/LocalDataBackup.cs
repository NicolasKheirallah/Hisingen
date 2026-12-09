using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Export;

/// <summary>One SQLite file and the schema identity recorded beside it in a backup.</summary>
public sealed record LocalBackupEntry(string Name, string ApplicationId, long UserVersion);

/// <summary>The manifest stored as <c>manifest.json</c> in a Windows local-data backup.</summary>
public sealed record LocalBackupManifest(
    string Format,
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyList<LocalBackupEntry> Files);

/// <summary>What one macOS backup import wrote, so the surface can report it honestly.</summary>
public readonly record struct MacHistoryImportResult(
    int Sessions,
    int Telemetry,
    int ChargingSamples,
    int BatteryHealth = 0,
    int AirQuality = 0,
    int TyrePressure = 0,
    int Warnings = 0,
    int Connectivity = 0,
    int CabinClimate = 0,
    int Fuel = 0,
    int Maintenance = 0,
    string? Error = null)
{
    public int Total => Sessions + Telemetry + ChargingSamples + BatteryHealth + AirQuality
        + TyrePressure + Warnings + Connectivity + CabinClimate + Fuel + Maintenance;

    public bool Imported => Error is null && Total > 0;
}

/// <summary>
/// Whole-store SQLite backup and restore for the Windows local databases. A backup is a ZIP of
/// consistent <c>VACUUM INTO</c> snapshots plus a manifest naming each store's application id and
/// schema version. Restore validates every snapshot before replacing any live file and keeps a
/// <c>.pre-restore</c> copy of each file it replaces.
/// </summary>
public static class LocalDataBackup
{
    public const string Format = "hisingen-windows-backup-v1";
    public const int CurrentVersion = 1;
    private const string ManifestName = "manifest.json";

    public static LocalBackupManifest Export(
        string destinationPath, IReadOnlyDictionary<string, string> databases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(databases);
        if (databases.Count == 0)
        {
            throw new InvalidOperationException("No local databases were supplied.");
        }

        var destination = Path.GetFullPath(destinationPath);
        if (databases.Values.Any(path => string.Equals(
                Path.GetFullPath(path), destination, StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException("The backup destination is one of the live databases.");
        }

        var root = Path.Combine(Path.GetTempPath(), "hisingen-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var temporary = Path.Combine(root, "backup.zip");
        try
        {
            var entries = new List<LocalBackupEntry>();
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                foreach (var (name, path) in databases)
                {
                    var snapshot = Path.Combine(root, name);
                    using (var connection = Open(Path.GetFullPath(path), SqliteOpenMode.ReadWrite))
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "VACUUM INTO '"
                            + snapshot.Replace("'", "''", StringComparison.Ordinal) + "';";
                        command.ExecuteNonQuery();
                    }

                    using (var snapshotConnection = Open(snapshot, SqliteOpenMode.ReadOnly))
                    using (var command = snapshotConnection.CreateCommand())
                    {
                        command.CommandText = "PRAGMA application_id";
                        var applicationId = ((long)command.ExecuteScalar()!).ToString(
                            CultureInfo.InvariantCulture);
                        command.CommandText = "PRAGMA user_version";
                        var userVersion = (long)command.ExecuteScalar()!;
                        entries.Add(new LocalBackupEntry(name, applicationId, userVersion));
                    }

                    archive.CreateEntryFromFile(snapshot, name, CompressionLevel.Optimal);
                }

                var manifest = new LocalBackupManifest(
                    Format, CurrentVersion, DateTimeOffset.UtcNow, entries);
                var manifestJson = JsonSerializer.Serialize(manifest);
                // The production privacy gate runs before the archive entry is created; a
                // credential-shaped value in the manifest blocks the whole backup.
                ExportAudit.InspectOrThrow(ManifestName, manifestJson, context: "backup");
                var manifestEntry = archive.CreateEntry(ManifestName, CompressionLevel.Optimal);
                using var writer = new StreamWriter(manifestEntry.Open());
                writer.Write(manifestJson);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(temporary, destination, overwrite: true);
            return new LocalBackupManifest(Format, CurrentVersion, DateTimeOffset.UtcNow, entries);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// Replaces the named live databases from a backup. Every file is extracted and checked for a
    /// readable SQLite header, <c>quick_check = ok</c> and the manifest's application id before the
    /// first live file is touched. Returns the number of files restored.
    /// </summary>
    public static int Restore(string sourcePath, IReadOnlyDictionary<string, string> databases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(databases);
        var root = Path.Combine(Path.GetTempPath(), "hisingen-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var archive = ZipFile.OpenRead(Path.GetFullPath(sourcePath));
            var manifestEntry = archive.GetEntry(ManifestName)
                ?? throw new InvalidDataException("The backup has no manifest.");
            LocalBackupManifest manifest;
            using (var reader = new StreamReader(manifestEntry.Open()))
            {
                manifest = JsonSerializer.Deserialize<LocalBackupManifest>(reader.ReadToEnd())
                    ?? throw new InvalidDataException("The backup manifest is unreadable.");
            }

            if (!string.Equals(manifest.Format, Format, StringComparison.Ordinal)
                || manifest.Version > CurrentVersion)
            {
                throw new InvalidDataException("The backup format is not supported by this build.");
            }

            var staged = new List<(string Target, string Path)>();
            foreach (var entry in manifest.Files)
            {
                if (!databases.TryGetValue(entry.Name, out var target))
                {
                    throw new InvalidDataException($"The backup names an unknown store: {entry.Name}.");
                }

                var archiveEntry = archive.GetEntry(entry.Name)
                    ?? throw new InvalidDataException($"The backup is missing {entry.Name}.");
                var path = Path.Combine(root, entry.Name);
                archiveEntry.ExtractToFile(path, overwrite: true);
                using var connection = Open(path, SqliteOpenMode.ReadOnly);
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA quick_check";
                if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"The backup's {entry.Name} failed its integrity check.");
                }

                command.CommandText = "PRAGMA application_id";
                var applicationId = ((long)command.ExecuteScalar()!).ToString(CultureInfo.InvariantCulture);
                if (!string.Equals(applicationId, entry.ApplicationId, StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"The backup's {entry.Name} names a different store.");
                }

                staged.Add((Path.GetFullPath(target), path));
            }

            foreach (var (target, path) in staged)
            {
                if (File.Exists(target))
                {
                    File.Copy(target, target + ".pre-restore", overwrite: true);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path, target, overwrite: true);
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    File.Delete(target + suffix);
                }
            }

            return staged.Count;
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// Imports the portable JSON backup written by the macOS app. Only history rows are read;
    /// settings, accounts and credentials in the file are ignored. Rows whose VIN is empty use
    /// <paramref name="fallbackVin"/>; an empty VIN is skipped rather than guessed.
    /// </summary>
    public static MacHistoryImportResult ImportMacHistory(
        string json,
        string provider,
        string accountId,
        VehicleHistoryStore history,
        TripHistoryStore trips,
        string? fallbackVin = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(trips);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out var schema)
                || schema.ValueKind != JsonValueKind.String
                || !schema.GetString()!.StartsWith("hisingen-backup-v1", StringComparison.Ordinal))
            {
                return new MacHistoryImportResult(0, 0, 0, Error: "Not a Hisingen macOS backup.");
            }

            // A source-format archive that declares provenance or coordinate consent is validated
            // whole before the first row is written. Legacy fixtures without those fields keep the
            // existing lenient read.
            if (root.TryGetProperty("includesCoordinates", out _)
                || root.TryGetProperty("provenance", out _))
            {
                var validation = HistoryBackupValidator.Validate(
                    json, new HistoryBackupValidationOptions { AllowLocation = true });
                if (!validation.IsValid)
                {
                    return new MacHistoryImportResult(
                        0, 0, 0, Error: "The macOS backup did not pass its privacy validation.");
                }
            }

            var sessions = 0;
            var telemetry = 0;
            var samples = 0;
            var knownSessions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Rows(root, "chargingSessions"))
            {
                if (Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "startedAt") is not { } started)
                {
                    continue;
                }

                var id = String(row, "id") ?? "mac-" + started.UtcTicks.ToString(CultureInfo.InvariantCulture);
                if (!knownSessions.Add(scope.Vin + "|" + id))
                {
                    continue;
                }

                var payload = JsonSerializer.Serialize(new
                {
                    id,
                    startedAt = started,
                    endedAt = Instant(row, "endedAt"),
                    energyKwh = Number(row, "energyKwh"),
                    energyKwhKnown = Number(row, "energyKwh") is not null,
                    locationName = String(row, "locationName"),
                    wallboxEnergyKwh = Number(row, "wallboxEnergyKwh"),
                    wallboxCost = Number(row, "wallboxCost"),
                    hasWallbox = Number(row, "wallboxEnergyKwh") is not null,
                    storedCost = Number(row, "estimatedCost"),
                    tariffPricePerKwh = Number(row, "tariffPricePerKwh"),
                    currencySymbol = String(row, "currencySymbol"),
                    source = "macosImport"
                });
                history.Append(scope, HistoryKind.ChargingSession, started, payload);
                sessions++;
            }

            foreach (var row in Rows(root, "telemetry"))
            {
                if (Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "timestamp") is not { } timestamp)
                {
                    continue;
                }

                var values = new Dictionary<string, double>(StringComparer.Ordinal);
                Add(values, "odometerKm", Number(row, "odometerKm"));
                Add(values, "averageConsumption", Number(row, "averageConsumption"));
                Add(values, "ambientTemperatureCelsius", Number(row, "ambientTemperatureCelsius"));
                Add(values, "latitude", Number(row, "latitude"));
                Add(values, "longitude", Number(row, "longitude"));
                var payload = JsonSerializer.Serialize(new
                {
                    fetchedAt = timestamp,
                    values,
                    averageConsumptionUnit = String(row, "averageConsumptionUnit")
                });
                history.Append(scope, HistoryKind.ConsumptionUnit, timestamp, payload);
                telemetry++;
            }

            foreach (var row in Rows(root, "chargingSamples"))
            {
                if (Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "timestamp") is not { } timestamp
                    || String(row, "sessionId") is not { Length: > 0 } sessionId)
                {
                    continue;
                }

                var payload = JsonSerializer.Serialize(new
                {
                    sessionId,
                    batteryPercent = Number(row, "soc"),
                    powerWatts = Number(row, "powerKw") is { } kw ? kw * 1000 : (double?)null,
                    currentAmps = Number(row, "currentAmps"),
                    voltageVolts = Number(row, "voltageVolts"),
                    paused = false
                });
                history.Append(scope, HistoryKind.ChargingSample, timestamp, payload);
                samples++;
            }

            var batteryHealth = Import("batteryHealth", HistoryKind.Health, "timestamp");
            var airQuality = Import("airQuality", HistoryKind.AirQuality, "timestamp");
            var tyrePressure = Import("tyrePressure", HistoryKind.TyrePressure, "timestamp");
            var warnings = Import("warningEvents", HistoryKind.Warning, "firstSeen");
            var connectivity = Import("connectivity", HistoryKind.Connectivity, "timestamp");
            var cabinClimate = Import("cabinClimate", HistoryKind.CabinClimate, "timestamp");
            var fuel = Import("fuelEntries", HistoryKind.Fuel, "date");
            var maintenance = Import("maintenanceEntries", HistoryKind.Maintenance, "date");
            return new MacHistoryImportResult(
                sessions, telemetry, samples, batteryHealth, airQuality, tyrePressure,
                warnings, connectivity, cabinClimate, fuel, maintenance);

            int Import(string name, HistoryKind kind, string timeField)
            {
                var count = 0;
                foreach (var row in Rows(root, name))
                {
                    if (Scope(row, provider, accountId, fallbackVin) is not { } rowScope
                        || Instant(row, timeField) is not { } timestamp)
                    {
                        continue;
                    }

                    // The scope already carries the VIN; the row keeps only its readings.
                    var payload = JsonSerializer.Serialize(
                        row.EnumerateObject()
                            .Where(property => property.Name is not ("vin" or "id"))
                            .ToDictionary(property => property.Name, property => property.Value));
                    history.Append(rowScope, kind, timestamp, payload);
                    count++;
                }

                return count;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new MacHistoryImportResult(0, 0, 0, Error: "The macOS backup could not be read.");
        }
    }

    private static IEnumerable<JsonElement> Rows(JsonElement root, string name) =>
        root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : [];

    private static TripHistoryScope? Scope(
        JsonElement row, string provider, string accountId, string? fallbackVin)
    {
        var vin = String(row, "vin") ?? fallbackVin;
        return string.IsNullOrWhiteSpace(vin)
            ? null
            : new TripHistoryScope(provider, accountId, vin.Trim());
    }

    private static string? String(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text ? text : null;

    private static double? Number(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static DateTimeOffset? Instant(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var instant) ? instant : null;
    }

    private static void Add(Dictionary<string, double> values, string key, double? value)
    {
        if (value is { } number)
        {
            values[key] = number;
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }
}
