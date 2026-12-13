using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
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
    int RemoteCommands = 0,
    int Ownership = 0,
    string? Error = null,
    string? Note = null)
{
    public int Total => Sessions + Telemetry + ChargingSamples + BatteryHealth + AirQuality
        + TyrePressure + Warnings + Connectivity + CabinClimate + Fuel + Maintenance
        + RemoteCommands + Ownership;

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

    // Size ceilings for a picked backup archive, aligned with the caps the app already applies
    // to picked backup files: the compressed archive builds on
    // HistoryBackupValidator.MaximumBackupBytes (50 MB, the macOS history-backup ceiling the
    // settings import gates already use), and the manifest on SettingsTransfer's 1 MB JSON
    // archive ceiling. A VACUUM INTO snapshot is SQLite, so it expands past its compressed
    // size when unzipped (repeated JSON payload keys and empty pages compress well): one
    // store may reach twice the archive ceiling uncompressed and the extracted stores
    // together four times it. The writer emits at most the seven live stores, and the
    // manifest naming them serialises to well under a kilobyte, so every ceiling has wide
    // headroom over a legitimate backup while still bounding how far a small picked file
    // can expand into the restore staging folder.
    public const long MaximumArchiveBytes = HistoryBackupValidator.MaximumBackupBytes;
    public const long MaximumManifestBytes = SettingsTransfer.MaximumArchiveBytes;
    public const long MaximumEntryBytes = 2 * HistoryBackupValidator.MaximumBackupBytes;
    public const long MaximumTotalExtractedBytes = 4 * HistoryBackupValidator.MaximumBackupBytes;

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
    /// readable SQLite header, <c>quick_check = ok</c>, and the manifest's application id and
    /// schema <c>user_version</c> before the first live file is touched. Returns the number of
    /// files restored.
    /// </summary>
    public static int Restore(string sourcePath, IReadOnlyDictionary<string, string> databases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(databases);
        if (new FileInfo(Path.GetFullPath(sourcePath)).Length > MaximumArchiveBytes)
        {
            throw new InvalidDataException("The backup archive is too large.");
        }

        var root = Path.Combine(Path.GetTempPath(), "hisingen-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var archive = ZipFile.OpenRead(Path.GetFullPath(sourcePath));
            var manifestEntry = archive.GetEntry(ManifestName)
                ?? throw new InvalidDataException("The backup has no manifest.");
            if (manifestEntry.Length > MaximumManifestBytes)
            {
                throw new InvalidDataException("The backup manifest is too large.");
            }

            var manifest = JsonSerializer.Deserialize<LocalBackupManifest>(ReadManifest(manifestEntry))
                ?? throw new InvalidDataException("The backup manifest is unreadable.");

            if (!string.Equals(manifest.Format, Format, StringComparison.Ordinal)
                || manifest.Version > CurrentVersion)
            {
                throw new InvalidDataException("The backup format is not supported by this build.");
            }

            // Resolve every declared entry and size-check it before anything is extracted.
            // The uncompressed lengths are in the zip headers, so an oversized entry (or a
            // total that expands too far) is refused before a byte reaches the staging
            // folder, and the unknown-store and missing-entry refusals keep their place
            // ahead of the extraction and validation loop below.
            var validated = new List<(LocalBackupEntry Entry, ZipArchiveEntry ArchiveEntry, string Target)>();
            long totalExtractedBytes = 0;
            foreach (var entry in manifest.Files
                         ?? throw new InvalidDataException("The backup manifest is unreadable."))
            {
                if (!databases.TryGetValue(entry.Name, out var target))
                {
                    throw new InvalidDataException($"The backup names an unknown store: {entry.Name}.");
                }

                var declared = archive.GetEntry(entry.Name)
                    ?? throw new InvalidDataException($"The backup is missing {entry.Name}.");
                if (declared.Length > MaximumEntryBytes)
                {
                    throw new InvalidDataException($"The backup's {entry.Name} is too large.");
                }

                totalExtractedBytes += declared.Length;
                if (totalExtractedBytes > MaximumTotalExtractedBytes)
                {
                    throw new InvalidDataException("The backup expands to too large a total size.");
                }

                validated.Add((entry, declared, target));
            }

            var staged = new List<(string Target, string Path)>();
            foreach (var (entry, archiveEntry, target) in validated)
            {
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

                command.CommandText = "PRAGMA user_version";
                var userVersion = (long)command.ExecuteScalar()!;
                if (userVersion != entry.UserVersion)
                {
                    throw new InvalidDataException(
                        $"The backup's {entry.Name} has a different schema version than its manifest.");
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
    /// <remarks>
    /// Each row is keyed by its source collection's identity, so importing the same file twice
    /// adds no second session, reading or command entry. Ownership goes to the vehicle's report
    /// preference when that store is available and otherwise to an activity row. Remote command
    /// audits are activity rows because a Windows receipt needs a command case and receipt id the
    /// macOS backup does not carry.
    /// </remarks>
    public static MacHistoryImportResult ImportMacHistory(
        string json,
        string provider,
        string accountId,
        VehicleHistoryStore history,
        TripHistoryStore trips,
        string? fallbackVin = null,
        PreferencesStore? preferences = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(trips);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var sessions = 0;
        var telemetry = 0;
        var samples = 0;
        var batteryHealth = 0;
        var airQuality = 0;
        var tyrePressure = 0;
        var warnings = 0;
        var connectivity = 0;
        var cabinClimate = 0;
        var fuel = 0;
        var maintenance = 0;
        var remoteCommands = 0;
        var ownership = 0;
        var ownershipInPreferences = 0;
        var notes = new List<string>();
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

            var ledger = new ImportLedger(history);
            var ownershipPreferences = preferences ?? SiblingPreferences(history);
            var sessionWindows = new List<ImportedSession>();

            foreach (var row in Rows(root, "chargingSessions"))
            {
                if (row.ValueKind != JsonValueKind.Object
                    || Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "startedAt") is not { } started)
                {
                    continue;
                }

                var id = String(row, "id")
                    ?? "mac-" + started.UtcTicks.ToString(CultureInfo.InvariantCulture);
                sessionWindows.Add(
                    new ImportedSession(scope.Vin, started, Instant(row, "endedAt"), id));
                var payload = SessionPayload(row, id, started);
                var key = PayloadKey(HistoryKind.ChargingSession, started, payload);
                if (key is null || ledger.Exists(scope, HistoryKind.ChargingSession, started, key)
                    || history.Append(scope, HistoryKind.ChargingSession, started, payload) <= 0)
                {
                    continue;
                }

                ledger.Add(scope, HistoryKind.ChargingSession, started, key);
                sessions++;
            }

            foreach (var row in Rows(root, "telemetry"))
            {
                if (row.ValueKind != JsonValueKind.Object
                    || Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "timestamp") is not { } timestamp)
                {
                    continue;
                }

                var values = new Dictionary<string, double>(StringComparer.Ordinal);
                Add(values, "odometerKm", Number(row, "odometerKm"));
                Add(values, "tripManualKm", Number(row, "tripManualKm"));
                Add(values, "tripAutomaticKm", Number(row, "tripAutomaticKm"));
                Add(values, "averageConsumption", Number(row, "averageConsumption"));
                Add(values, "ambientTemperatureCelsius",
                    Number(row, "ambientTemperatureCelsius", "ambientTempC"));
                Add(values, "latitude", Number(row, "latitude"));
                Add(values, "longitude", Number(row, "longitude"));
                var payload = JsonSerializer.Serialize(new
                {
                    fetchedAt = timestamp,
                    values,
                    averageConsumptionUnit = String(row, "unit", "averageConsumptionUnit"),
                    source = "macosImport"
                });
                var key = PayloadKey(HistoryKind.ConsumptionUnit, timestamp, payload);
                if (key is null || ledger.Exists(scope, HistoryKind.ConsumptionUnit, timestamp, key)
                    || history.Append(scope, HistoryKind.ConsumptionUnit, timestamp, payload) <= 0)
                {
                    continue;
                }

                ledger.Add(scope, HistoryKind.ConsumptionUnit, timestamp, key);
                telemetry++;
            }

            foreach (var row in Rows(root, "chargingSamples"))
            {
                if (row.ValueKind != JsonValueKind.Object
                    || Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "timestamp") is not { } timestamp
                    || String(row, "sessionId") is not { Length: > 0 } sourceSessionId)
                {
                    continue;
                }

                var sessionId = SessionForSample(sessionWindows, scope.Vin, sourceSessionId, timestamp);
                var payload = SamplePayload(row, sessionId, sourceSessionId);
                var key = PayloadKey(HistoryKind.ChargingSample, timestamp, payload);
                if (key is null || ledger.Exists(scope, HistoryKind.ChargingSample, timestamp, key)
                    || history.Append(scope, HistoryKind.ChargingSample, timestamp, payload) <= 0)
                {
                    continue;
                }

                ledger.Add(scope, HistoryKind.ChargingSample, timestamp, key);
                samples++;
            }

            batteryHealth = ImportFamily("batteryHealth", HistoryKind.Health, "timestamp");
            airQuality = ImportFamily("airQuality", HistoryKind.AirQuality, "timestamp",
                NormalizeAirQuality);
            tyrePressure = ImportFamily("tyrePressure", HistoryKind.TyrePressure, "timestamp");
            warnings = ImportFamily("warningEvents", HistoryKind.Warning, "firstSeen",
                NormalizeWarning);
            connectivity = ImportFamily("connectivity", HistoryKind.Connectivity, "timestamp");
            cabinClimate = ImportFamily("cabinClimate", HistoryKind.CabinClimate, "timestamp");
            fuel = ImportFamily("fuelEntries", HistoryKind.Fuel, "date");
            maintenance = ImportFamily("maintenanceEntries", HistoryKind.Maintenance, "date");

            var remoteRows = Rows(root, "remoteCommands").ToArray();
            foreach (var row in remoteRows)
            {
                if (row.ValueKind != JsonValueKind.Object
                    || Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Instant(row, "executedAt", "timestamp") is not { } executedAt)
                {
                    continue;
                }

                var payload = RemoteCommandPayload(row, executedAt);
                var key = PayloadKey(HistoryKind.Activity, executedAt, payload);
                if (key is null || ledger.Exists(scope, HistoryKind.Activity, executedAt, key)
                    || history.Append(scope, HistoryKind.Activity, executedAt, payload) <= 0)
                {
                    continue;
                }

                ledger.Add(scope, HistoryKind.Activity, executedAt, key);
                remoteCommands++;
            }

            if (remoteRows.Length > 0 && remoteCommands > 0)
            {
                notes.Add("Remote command audits were stored as activity records.");
            }

            var ownershipRows = Rows(root, "ownership").ToArray();
            foreach (var row in ownershipRows)
            {
                if (row.ValueKind != JsonValueKind.Object)
                {
                    notes.Add("An ownership row was not an object and was skipped.");
                    continue;
                }

                if (Scope(row, provider, accountId, fallbackVin) is not { } scope
                    || Number(row, "purchasePrice") is not { } price
                    || Instant(row, "purchaseDate") is not { } purchaseDate
                    || Number(row, "annualDeclinePercent") is not { } decline)
                {
                    notes.Add("An ownership row was missing its price, purchase date, or annual decline and was skipped.");
                    continue;
                }

                var assumption = new DepreciationAssumption(price, purchaseDate, decline);
                if (VehicleOwnership.Validate(assumption, DateTimeOffset.UtcNow)
                    != VehicleOwnershipValidationCode.Valid)
                {
                    notes.Add("An ownership row did not pass its price and date checks.");
                    continue;
                }

                if (ownershipPreferences is not null
                    && TrySaveOwnership(ownershipPreferences, scope.Vin, assumption, out var changed))
                {
                    if (changed)
                    {
                        ownership++;
                        ownershipInPreferences++;
                    }

                    continue;
                }

                var payload = OwnershipPayload(assumption);
                var key = PayloadKey(HistoryKind.Activity, purchaseDate, payload);
                if (key is null || ledger.Exists(scope, HistoryKind.Activity, purchaseDate, key)
                    || history.Append(scope, HistoryKind.Activity, purchaseDate, payload) <= 0)
                {
                    continue;
                }

                ledger.Add(scope, HistoryKind.Activity, purchaseDate, key);
                ownership++;
            }

            if (ownershipRows.Length > 0 && ownership > 0)
            {
                notes.Add(ownershipInPreferences > 0
                    ? "Ownership was saved to the vehicle's report preference."
                    : "Ownership was stored as an activity record because the report preference was not available.");
            }

            return new MacHistoryImportResult(
                sessions, telemetry, samples, batteryHealth, airQuality, tyrePressure,
                warnings, connectivity, cabinClimate, fuel, maintenance, remoteCommands, ownership,
                Note: notes.Count == 0 ? null : string.Join(" ", notes));

            int ImportFamily(
                string name, HistoryKind kind, string timeField,
                Action<JsonElement, JsonObject>? normalize = null)
            {
                var count = 0;
                foreach (var row in Rows(root, name))
                {
                    if (row.ValueKind != JsonValueKind.Object
                        || Scope(row, provider, accountId, fallbackVin) is not { } rowScope
                        || Instant(row, timeField) is not { } timestamp
                        || FamilyPayload(row) is not { } payload)
                    {
                        continue;
                    }

                    normalize?.Invoke(row, payload);
                    var serialized = payload.ToJsonString();
                    var key = PayloadKey(kind, timestamp, serialized);
                    if (key is null || ledger.Exists(rowScope, kind, timestamp, key)
                        || history.Append(rowScope, kind, timestamp, serialized) <= 0)
                    {
                        continue;
                    }

                    ledger.Add(rowScope, kind, timestamp, key);
                    count++;
                }

                return count;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new MacHistoryImportResult(
                sessions, telemetry, samples, batteryHealth, airQuality, tyrePressure,
                warnings, connectivity, cabinClimate, fuel, maintenance, remoteCommands, ownership,
                Error: "The macOS backup could not be read.",
                Note: notes.Count == 0 ? null : string.Join(" ", notes));
        }
        catch (IOException)
        {
            // Some rows may already be committed; report the partial write instead of pretending
            // the file changed nothing.
            return new MacHistoryImportResult(
                sessions, telemetry, samples, batteryHealth, airQuality, tyrePressure,
                warnings, connectivity, cabinClimate, fuel, maintenance, remoteCommands, ownership,
                Error: "The macOS backup was only partly imported.",
                Note: notes.Count == 0 ? null : string.Join(" ", notes));
        }
        catch (SqliteException)
        {
            return new MacHistoryImportResult(
                sessions, telemetry, samples, batteryHealth, airQuality, tyrePressure,
                warnings, connectivity, cabinClimate, fuel, maintenance, remoteCommands, ownership,
                Error: "The macOS backup was only partly imported because local history storage failed.",
                Note: notes.Count == 0 ? null : string.Join(" ", notes));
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

    private static string? String(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private static double? Number(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number) && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static bool? Bool(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (row.TryGetProperty(name, out var value)
                && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return value.GetBoolean();
            }
        }

        return null;
    }

    private static DateTimeOffset? Instant(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var instant))
            {
                return instant;
            }
        }

        return null;
    }

    private static void Add(Dictionary<string, double> values, string key, double? value)
    {
        if (value is { } number)
        {
            values[key] = number;
        }
    }

    /// <summary>The stable identity of one imported row, computed the same way from a fresh row
    /// and from a row already in the ledger.</summary>
    private static string? PayloadKey(HistoryKind kind, DateTimeOffset recordedAt, string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var ticks = recordedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);
            return kind switch
            {
                HistoryKind.ChargingSession => "session|" + (String(root, "id") ?? ticks),
                HistoryKind.ChargingSample => "sample|"
                    + (String(root, "sourceSessionId") ?? String(root, "sessionId") ?? string.Empty)
                    + "|" + ticks,
                HistoryKind.ConsumptionUnit => "telemetry|" + ticks,
                HistoryKind.Health => "health|" + ticks + "|"
                    + (String(root, "measurementSource", "method", "source") ?? string.Empty),
                HistoryKind.AirQuality => "air|" + ticks,
                HistoryKind.TyrePressure => "tyre|" + ticks + "|"
                    + (String(root, "position", "wheel", "corner") ?? string.Empty),
                HistoryKind.Warning => "warning|" + ticks + "|"
                    + (String(root, "code", "warning", "message", "title") ?? string.Empty),
                HistoryKind.Connectivity => "connectivity|" + ticks,
                HistoryKind.CabinClimate => "cabin|" + ticks,
                HistoryKind.Fuel => "fuel|" + ticks + "|"
                    + (String(root, "station", "location", "locationName") ?? string.Empty) + "|"
                    + (Number(root, "odometerKm", "odometer")
                        ?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty),
                HistoryKind.Maintenance => "maintenance|" + ticks + "|"
                    + (String(root, "title", "description", "name") ?? string.Empty),
                HistoryKind.Activity => "activity|"
                    + (String(root, "kind", "type", "category", "family") ?? string.Empty) + "|"
                    + ticks + "|"
                    + (String(root, "title", "message", "name", "code", "warning", "activity")
                        ?? string.Empty),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject? FamilyPayload(JsonElement row)
    {
        // The scope already carries the VIN; the row keeps only its readings.
        if (JsonNode.Parse(row.GetRawText()) is not JsonObject payload)
        {
            return null;
        }

        payload.Remove("vin");
        payload.Remove("id");
        payload["source"] = "macosImport";
        return payload;
    }

    private static void NormalizeAirQuality(JsonElement row, JsonObject payload)
    {
        if (Number(row, "filterPercent") is { } filter
            && !payload.ContainsKey("filterRemainingPercent"))
        {
            payload["filterRemainingPercent"] = filter;
        }

        if (Number(row, "hepaFilterPercent", "hepaPercent") is { } hepa
            && !payload.ContainsKey("hepaFilterRemainingPercent"))
        {
            payload["hepaFilterRemainingPercent"] = hepa;
        }
    }

    private static void NormalizeWarning(JsonElement row, JsonObject payload)
    {
        // macOS omits a nil clearedAt for an open warning; an explicit null means the same. Only a
        // real timestamp closes the episode.
        var open = !row.TryGetProperty("clearedAt", out var cleared)
            || cleared.ValueKind == JsonValueKind.Null
            || Instant(row, "clearedAt") is null;
        payload["isOpen"] = open;
        payload["active"] = open;
        payload["status"] = open ? "open" : "cleared";
    }

    private static string SessionPayload(JsonElement row, string id, DateTimeOffset started)
    {
        var currency = String(row, "currency") ?? String(row, "currencySymbol");
        var wallboxEnergy = Number(row, "wallboxEnergyKwh");
        var wallboxCost = Number(row, "wallboxCost");
        var chargerId = String(row, "wallboxChargerID", "wallboxChargerId", "chargerId");
        return JsonSerializer.Serialize(new
        {
            id,
            startedAt = started,
            endedAt = Instant(row, "endedAt"),
            startSoc = Number(row, "startSoc", "startBatteryPercent"),
            endSoc = Number(row, "endSoc", "endBatteryPercent"),
            energyKwh = Number(row, "energyKwh"),
            energyKwhKnown = Number(row, "energyKwh") is not null,
            peakKw = Number(row, "peakKw", "peakPowerKw"),
            averageKw = Number(row, "averageKw", "averagePowerKw"),
            confidence = String(row, "confidence"),
            sampleCoverage = Number(row, "sampleCoverage"),
            usableCapacityKwh = Number(row, "usableCapacityKwh"),
            locationName = String(row, "locationName"),
            place = String(row, "place") ?? "home",
            lifecycleState = String(row, "lifecycle", "lifecycleState"),
            completionReason = String(row, "completionReason"),
            energySource = String(row, "energySource"),
            summaryVersion = Number(row, "summaryVersion") is { } version ? (int)version : (int?)null,
            targetSoc = Number(row, "targetSoc"),
            tariffPricePerKwh = Number(row, "tariffPricePerKwh"),
            nightTariffEnabled = Bool(row, "nightTariffEnabled") ?? false,
            nightTariffPricePerKwh = Number(row, "nightTariffPricePerKwh"),
            nightTariffStartHour = Number(row, "nightTariffStartHour") is { } startHour
                ? (int)startHour : (int?)null,
            nightTariffEndHour = Number(row, "nightTariffEndHour") is { } endHour
                ? (int)endHour : (int?)null,
            storedCost = Number(row, "storedCost", "estimatedCost"),
            estimatedCost = Number(row, "estimatedCost", "storedCost"),
            currencySymbol = currency,
            currency,
            wallboxEnergyKwh = wallboxEnergy,
            wallboxEnergySource = String(row, "wallboxEnergySource"),
            wallboxMeasuredAt = Instant(row, "wallboxMeasuredAt"),
            wallboxCost,
            wallboxCostMethod = String(row, "wallboxCostMethod"),
            wallboxPriceSource = String(row, "wallboxPriceSource"),
            wallboxChargerID = chargerId,
            hasWallbox = wallboxEnergy is not null || wallboxCost is not null || chargerId is not null,
            costManuallyEdited = false,
            source = "macosImport"
        });
    }

    private static string SamplePayload(
        JsonElement row, string sessionId, string sourceSessionId) =>
        JsonSerializer.Serialize(new
        {
            sessionId,
            sourceSessionId,
            batteryPercent = Number(row, "soc", "batteryPercent"),
            powerWatts = Number(row, "powerKw", "powerWatts") is { } kw
                ? kw * 1000 : (double?)null,
            currentAmps = Number(row, "currentAmps"),
            voltageVolts = Number(row, "voltageVolts"),
            chargingType = String(row, "chargingType"),
            paused = Bool(row, "paused") ?? false
        });

    private static string RemoteCommandPayload(JsonElement row, DateTimeOffset executedAt)
    {
        var command = String(row, "command", "commandName", "name") ?? "Command";
        var status = String(row, "status") ?? "unknown";
        var error = String(row, "errorMessage", "error");
        var duration = Number(row, "durationMs");
        var note = error ?? (duration is { } milliseconds
            ? milliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms" : null);
        return JsonSerializer.Serialize(new
        {
            kind = "remote-command",
            title = command,
            value = status,
            status,
            command,
            note,
            errorMessage = error,
            durationMs = duration,
            executedAt,
            timestamp = executedAt,
            source = "macosImport"
        });
    }

    private static string OwnershipPayload(DepreciationAssumption assumption) =>
        JsonSerializer.Serialize(new
        {
            kind = "ownership",
            title = "Ownership assumption",
            value = assumption.PurchasePrice.ToString("0.##", CultureInfo.InvariantCulture),
            purchasePrice = assumption.PurchasePrice,
            purchaseDate = assumption.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            annualDeclinePercent = assumption.AnnualDeclinePercent,
            timestamp = assumption.PurchaseDate,
            source = "macosImport"
        });

    private static string SessionForSample(
        IReadOnlyList<ImportedSession> sessions, string vin, string fallback, DateTimeOffset at)
    {
        foreach (var session in sessions
                     .Where(item => string.Equals(item.Vin, vin, StringComparison.Ordinal))
                     .OrderByDescending(item => item.StartedAt))
        {
            if (at >= session.StartedAt && (session.EndedAt is not { } ended || at <= ended))
            {
                return session.Id;
            }
        }

        return fallback;
    }

    private static PreferencesStore? SiblingPreferences(VehicleHistoryStore history)
    {
        try
        {
            var path = Path.Combine(
                Path.GetDirectoryName(history.DatabasePath)!, "preferences.sqlite3");
            return File.Exists(path) ? new PreferencesStore(path) : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TrySaveOwnership(
        PreferencesStore preferences,
        string vin,
        DepreciationAssumption assumption,
        out bool changed)
    {
        changed = false;
        try
        {
            var stored = JsonSerializer.Serialize(new StoredOwnership(
                assumption.PurchasePrice,
                assumption.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                assumption.AnnualDeclinePercent));
            var scope = PreferenceScope.Vehicle(vin);
            if (string.Equals(preferences.Get(OwnershipDescriptor, scope), stored,
                    StringComparison.Ordinal))
            {
                return true;
            }

            preferences.Set(OwnershipDescriptor, stored, scope);
            changed = true;
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>One imported session's window, used to attach its samples to the row the import
    /// actually wrote rather than to the macOS session identifier.</summary>
    private readonly record struct ImportedSession(
        string Vin, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string Id);

    private sealed record StoredOwnership(
        double PurchasePrice, string PurchaseDate, double AnnualDeclinePercent);

    private static readonly PreferenceDescriptor<string> OwnershipDescriptor = new(
        VehicleOwnership.PreferenceKey, string.Empty, value => value);

    private sealed class ImportLedger(VehicleHistoryStore history)
    {
        private readonly Dictionary<string, HashSet<string>> keys =
            new(StringComparer.Ordinal);

        public bool Exists(
            TripHistoryScope scope, HistoryKind kind, DateTimeOffset at, string key) =>
            Load(scope, kind, at).Contains(key);

        public void Add(
            TripHistoryScope scope, HistoryKind kind, DateTimeOffset at, string key) =>
            Load(scope, kind, at).Add(key);

        private HashSet<string> Load(
            TripHistoryScope scope, HistoryKind kind, DateTimeOffset at)
        {
            var id = scope.Vin + "\u001F" + ((int)kind).ToString(CultureInfo.InvariantCulture)
                + "\u001F" + at.UtcTicks.ToString(CultureInfo.InvariantCulture);
            if (keys.TryGetValue(id, out var known))
            {
                return known;
            }

            known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in history.Read(scope, kind, since: at, until: at, limit: 2_000))
            {
                if (PayloadKey(kind, record.RecordedAt, record.Payload) is { } stored)
                {
                    known.Add(stored);
                }
            }

            keys[id] = known;
            return known;
        }
    }

    /// <summary>
    /// Reads the manifest through a byte budget, so an entry whose header understates its
    /// size still cannot be decompressed without limit into memory.
    /// </summary>
    private static string ReadManifest(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        long total = 0;
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > MaximumManifestBytes)
            {
                throw new InvalidDataException("The backup manifest is too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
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
