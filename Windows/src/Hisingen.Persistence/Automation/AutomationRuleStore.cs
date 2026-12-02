using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hisingen.Persistence.Commands;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Automation;

/// <summary>
/// Global, durable store for authored automations. Each trigger is encoded as a kind plus an
/// explicit JSON payload; a row that cannot be decoded strictly counts as no rule at all. Writes
/// are validated and committed in one transaction, and only whitelisted command payload keys are
/// persisted, so credentials can never be stored here.
/// </summary>
public sealed class AutomationRuleStore
{
    private const int ApplicationId = 0x4155524C;
    private const int SchemaVersion = 2;
    private const int MaxRules = 256;
    private const int MaxRoutines = 64;
    private const string ScheduleKind = "schedule";
    private const string GeofenceKind = "geofence";
    private const string CalendarKind = "calendar";
    private const string PriceKind = "price";
    private const string DateFormat = "yyyy-MM-dd";
    private const string Columns =
        "rule_id, trigger_kind, trigger_payload, command_case, enabled, last_fired_day, "
        + "rule_kind, target_provider, target_account, target_vin, command_parameters, rule_options";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    private readonly string connectionString;

    public AutomationRuleStore(string filePath)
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

                command.CommandText = FormattableString.Invariant($$"""
                    CREATE TABLE automation_rules (
                        rule_id TEXT PRIMARY KEY NOT NULL,
                        trigger_kind TEXT NOT NULL,
                        trigger_payload TEXT NOT NULL,
                        command_case TEXT NOT NULL,
                        enabled INTEGER NOT NULL CHECK (enabled IN (0, 1)),
                        last_fired_day TEXT,
                        rule_kind TEXT NOT NULL DEFAULT 'Trigger',
                        target_provider TEXT NOT NULL DEFAULT '',
                        target_account TEXT NOT NULL DEFAULT '',
                        target_vin TEXT NOT NULL DEFAULT '',
                        command_parameters TEXT NOT NULL DEFAULT '{}',
                        rule_options TEXT NOT NULL DEFAULT '{}'
                    ) STRICT;
                    PRAGMA application_id = {{ApplicationId}};
                    PRAGMA user_version = {{SchemaVersion}};
                    """);
                command.ExecuteNonQuery();
            }
            else if (applicationId == ApplicationId && version == 1)
            {
                // Installed builds wrote the original six columns. Every added column has a
                // non-null default, so old rows keep meaning "active vehicle, plain trigger".
                command.CommandText = """
                    ALTER TABLE automation_rules ADD COLUMN rule_kind TEXT NOT NULL DEFAULT 'Trigger';
                    ALTER TABLE automation_rules ADD COLUMN target_provider TEXT NOT NULL DEFAULT '';
                    ALTER TABLE automation_rules ADD COLUMN target_account TEXT NOT NULL DEFAULT '';
                    ALTER TABLE automation_rules ADD COLUMN target_vin TEXT NOT NULL DEFAULT '';
                    ALTER TABLE automation_rules ADD COLUMN command_parameters TEXT NOT NULL DEFAULT '{}';
                    ALTER TABLE automation_rules ADD COLUMN rule_options TEXT NOT NULL DEFAULT '{}';
                    """;
                command.ExecuteNonQuery();

                // A v1 row that cannot produce a safe v2 rule (an interactive command, a location
                // write with no saved id, or a malformed payload) is retired during migration.
                // Leaving it in place would make every later ReadAll fail closed and hide good rows.
                RetireUndecodableRows(connection, transaction);

                command.CommandText = FormattableString.Invariant($"PRAGMA user_version = {SchemaVersion};");
                command.ExecuteNonQuery();
            }
            else if (applicationId != ApplicationId || version != SchemaVersion)
            {
                throw new InvalidDataException("This automation rule database has an unsupported format or version.");
            }

            command.CommandText = """
                CREATE TABLE IF NOT EXISTS automation_routines (
                    routine_id TEXT PRIMARY KEY NOT NULL,
                    name TEXT NOT NULL,
                    steps TEXT NOT NULL
                ) STRICT;
                """;
            command.ExecuteNonQuery();

            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The automation rule database failed its integrity check.");
            }

            transaction.Commit();
        }

        using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode = WAL";
        if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The automation rule database could not enable write-ahead logging.");
        }

        options.Mode = SqliteOpenMode.ReadWrite;
        connectionString = options.ToString();
    }

    // ---- Public rule authoring API -------------------------------------------------------

    /// <summary>Every saved rule. A single undecodable row makes the read fail closed.</summary>
    public IReadOnlyList<AutomationRule> ReadAll() => List();

    /// <summary>Every saved rule, ordered by id. The list the settings editor binds to.</summary>
    public IReadOnlyList<AutomationRule> List()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM automation_rules ORDER BY rule_id";

        var rules = new List<AutomationRule>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (DecodeRow(reader) is not { } rule)
            {
                return [];
            }

            rules.Add(rule);
        }

        return rules;
    }

    /// <summary>Adds a new rule. An existing id is refused rather than silently replaced.</summary>
    public bool Add(AutomationRule rule) => Write(rule, WriteMode.Insert);

    /// <summary>Updates an existing rule. A missing id is refused rather than silently inserted.</summary>
    public bool Update(AutomationRule rule) => Write(rule, WriteMode.Update);

    /// <summary>Inserts or replaces one rule by id. Unknown shapes and invalid headers are refused.</summary>
    public bool Upsert(AutomationRule rule) => Write(rule, WriteMode.Upsert);

    public bool TryAdd(AutomationRule rule, out string reason) => TryWrite(rule, WriteMode.Insert, out reason);

    public bool TryUpdate(AutomationRule rule, out string reason) => TryWrite(rule, WriteMode.Update, out reason);

    /// <summary>Replaces the whole authored set in one transaction; invalid input changes nothing.</summary>
    public bool ReplaceAll(IEnumerable<AutomationRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var batch = rules.ToArray();
        if (batch.Length > MaxRules)
        {
            return false;
        }

        foreach (var rule in batch)
        {
            if (!AutomationRuleValidator.TryValidate(rule, out _))
            {
                return false;
            }
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM automation_rules";
            clear.ExecuteNonQuery();
        }

        foreach (var rule in batch)
        {
            if (!TryEncode(rule.Trigger, out var kind, out var payload))
            {
                return false;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = InsertSql;
            Bind(command, rule, kind, payload);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    public bool Delete(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Execute("DELETE FROM automation_rules WHERE rule_id = $id", id);
    }

    public bool SetEnabled(string id, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Execute("UPDATE automation_rules SET enabled = $enabled WHERE rule_id = $id", id,
            command => command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0));
    }

    /// <summary>Persists the firing day so a relaunch cannot fire the same rule twice.</summary>
    public bool MarkFired(string id, DateOnly day)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Execute("UPDATE automation_rules SET last_fired_day = $day WHERE rule_id = $id", id,
            command => command.Parameters.AddWithValue("$day", day.ToString(DateFormat, CultureInfo.InvariantCulture)));
    }

    private enum WriteMode
    {
        Insert,
        Update,
        Upsert
    }

    private const string InsertSql = """
        INSERT INTO automation_rules
            (rule_id, trigger_kind, trigger_payload, command_case, enabled, last_fired_day,
             rule_kind, target_provider, target_account, target_vin, command_parameters, rule_options)
        VALUES ($id, $kind, $payload, $command, $enabled, $day, $rule_kind, $provider, $account, $vin,
                $parameters, $options)
        """;

    private const string UpdateSql = """
        UPDATE automation_rules SET
            trigger_kind = $kind, trigger_payload = $payload, command_case = $command,
            enabled = $enabled, last_fired_day = $day, rule_kind = $rule_kind,
            target_provider = $provider, target_account = $account, target_vin = $vin,
            command_parameters = $parameters, rule_options = $options
        WHERE rule_id = $id
        """;

    private const string UpsertSql = InsertSql + """
        ON CONFLICT(rule_id) DO UPDATE SET
            trigger_kind = excluded.trigger_kind,
            trigger_payload = excluded.trigger_payload,
            command_case = excluded.command_case,
            enabled = excluded.enabled,
            last_fired_day = excluded.last_fired_day,
            rule_kind = excluded.rule_kind,
            target_provider = excluded.target_provider,
            target_account = excluded.target_account,
            target_vin = excluded.target_vin,
            command_parameters = excluded.command_parameters,
            rule_options = excluded.rule_options
        """;

    private bool Write(AutomationRule rule, WriteMode mode) => TryWrite(rule, mode, out _);

    private bool TryWrite(AutomationRule rule, WriteMode mode, out string reason)
    {
        if (!AutomationRuleValidator.TryValidate(rule, out reason)
            || !TryEncode(rule.Trigger, out var kind, out var payload))
        {
            return false;
        }

        reason = string.Empty;
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);

        // The cap is checked in the same transaction as the write so two editors cannot exceed it.
        using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = "SELECT COUNT(*) FROM automation_rules";
            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM automation_rules WHERE rule_id = $id";
            exists.Parameters.AddWithValue("$id", rule.Id);
            if (exists.ExecuteScalar() is null
                && count.ExecuteScalar() is long total && total >= MaxRules)
            {
                return false;
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = mode switch
        {
            WriteMode.Insert => InsertSql + " ON CONFLICT(rule_id) DO NOTHING",
            WriteMode.Update => UpdateSql,
            _ => UpsertSql
        };
        Bind(command, rule, kind, payload);

        var written = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return written;
    }

    private static void Bind(SqliteCommand command, AutomationRule rule, string kind, string payload)
    {
        command.Parameters.AddWithValue("$id", rule.Id);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$command", rule.Command.ToString());
        command.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
        command.Parameters.Add("$day", SqliteType.Text).Value =
            (object?)rule.LastFiredDay?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? DBNull.Value;
        command.Parameters.AddWithValue("$rule_kind", rule.Kind.ToString());
        command.Parameters.AddWithValue("$provider", rule.Target.Provider);
        command.Parameters.AddWithValue("$account", rule.Target.AccountId);
        command.Parameters.AddWithValue("$vin", rule.Target.Vin);
        command.Parameters.AddWithValue("$parameters", JsonSerializer.Serialize(
            rule.Parameters.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal), JsonOptions));
        command.Parameters.AddWithValue("$options", JsonSerializer.Serialize(
            new RuleOptionsPayload(
                rule.LeadMinutes,
                rule.RequiresConfirmation,
                rule.ConfirmedByOwner,
                rule.CalendarIds.ToArray(),
                rule.ReportCadence.ToString(),
                rule.FleetOptIn,
                rule.VehicleOptIns.ToDictionary(
                    pair => pair.Key.ToUpperInvariant(), pair => pair.Value, StringComparer.OrdinalIgnoreCase)),
            JsonOptions));
    }

    private bool Execute(string sql, string id, Action<SqliteCommand>? bind = null)
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        bind?.Invoke(command);

        var changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed == 1;
    }

    // ---- Public routine authoring API ----------------------------------------------------

    public bool SaveRoutine(RoutineDefinition routine)
    {
        if (!routine.IsValid(out _))
        {
            return false;
        }

        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = "SELECT COUNT(*) FROM automation_routines";
            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM automation_routines WHERE routine_id = $id";
            exists.Parameters.AddWithValue("$id", routine.Id);
            if (exists.ExecuteScalar() is null
                && count.ExecuteScalar() is long total && total >= MaxRoutines)
            {
                return false;
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO automation_routines (routine_id, name, steps)
            VALUES ($id, $name, $steps)
            ON CONFLICT(routine_id) DO UPDATE SET name = excluded.name, steps = excluded.steps
            """;
        command.Parameters.AddWithValue("$id", routine.Id);
        command.Parameters.AddWithValue("$name", routine.Name);
        command.Parameters.AddWithValue("$steps", JsonSerializer.Serialize(
            routine.Steps.Select(EncodeStep).ToArray(), JsonOptions));
        var written = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return written;
    }

    public bool DeleteRoutine(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM automation_routines WHERE routine_id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() == 1;
    }

    public bool RenameRoutine(string id, string name) =>
        MutateRoutine(id, routine => routine with { Name = name.Trim() });

    public bool InsertRoutineStep(string id, int index, RoutineStep step) =>
        MutateRoutine(id, routine => routine with
        {
            Steps = Take(routine.Steps.ToList(), list => list.Insert(Math.Clamp(index, 0, list.Count), step))
        });

    public bool MoveRoutineStep(string id, int from, int to) =>
        MutateRoutine(id, routine => routine with { Steps = routine.MoveStep(from, to).Steps });

    public bool RemoveRoutineStep(string id, int index) =>
        MutateRoutine(id, routine => routine with { Steps = routine.RemoveStep(index).Steps });

    public bool ReplaceRoutineStep(string id, int index, RoutineStep step) =>
        MutateRoutine(id, routine => routine with { Steps = routine.ReplaceStep(index, step).Steps });

    public RoutineDefinition? ReadRoutine(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT routine_id, name, steps FROM automation_routines WHERE routine_id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? DecodeRoutine(reader) : null;
    }

    public IReadOnlyList<RoutineDefinition> ListRoutines()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT routine_id, name, steps FROM automation_routines ORDER BY routine_id";
        var routines = new List<RoutineDefinition>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (DecodeRoutine(reader) is not { } routine)
            {
                return [];
            }

            routines.Add(routine);
        }

        return routines;
    }

    private bool MutateRoutine(string id, Func<RoutineDefinition, RoutineDefinition> change)
    {
        using var connection = OpenConnection(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        RoutineDefinition? current;
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT routine_id, name, steps FROM automation_routines WHERE routine_id = $id";
            read.Parameters.AddWithValue("$id", id);
            using var reader = read.ExecuteReader();
            current = reader.Read() ? DecodeRoutine(reader) : null;
        }

        if (current is null)
        {
            return false;
        }

        var updated = change(current);
        if (updated == current)
        {
            return false;
        }

        if (!updated.IsValid(out _))
        {
            return false;
        }

        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = "UPDATE automation_routines SET name = $name, steps = $steps WHERE routine_id = $id";
        write.Parameters.AddWithValue("$id", id);
        write.Parameters.AddWithValue("$name", updated.Name);
        write.Parameters.AddWithValue("$steps", JsonSerializer.Serialize(
            updated.Steps.Select(EncodeStep).ToArray(), JsonOptions));
        write.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    private static RoutineDefinition? DecodeRoutine(SqliteDataReader reader)
    {
        var id = reader.GetString(0);
        var name = reader.GetString(1);
        IReadOnlyList<RoutineStep> steps;
        try
        {
            var payload = JsonSerializer.Deserialize<RoutineStepPayload[]>(reader.GetString(2), JsonOptions);
            if (payload is null)
            {
                return null;
            }

            var decoded = new List<RoutineStep>(payload.Length);
            foreach (var step in payload)
            {
                if (!Enum.TryParse<CommandCase>(step.Command, ignoreCase: false, out var command)
                    || !Enum.IsDefined(command) || !AutomationParameters.IsValid(command, step.Parameters))
                {
                    return null;
                }

                decoded.Add(new RoutineStep(command, step.Authorized, step.Parameters));
            }

            steps = decoded;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }

        var routine = new RoutineDefinition { Id = id, Name = name, Steps = steps };
        return routine.IsValid(out _) ? routine : null;
    }

    private static RoutineStepPayload EncodeStep(RoutineStep step) => new(
        step.Command.ToString(),
        step.Authorized,
        (step.Parameters ?? AutomationParameters.Empty)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static IReadOnlyList<T> Take<T>(List<T> list, Action<List<T>> change)
    {
        change(list);
        return list;
    }

    // ---- Strict encoding and decoding ----------------------------------------------------

    private static bool TryEncode(AutomationTrigger? trigger, out string kind, out string payload)
    {
        kind = string.Empty;
        payload = string.Empty;
        switch (trigger)
        {
            case ScheduleTrigger schedule:
                if (schedule.Hour is < 0 or > 23 || schedule.Minute is < 0 or > 59
                    || schedule.Weekdays.Any(day => day is < DayOfWeek.Sunday or > DayOfWeek.Saturday))
                {
                    return false;
                }

                kind = ScheduleKind;
                payload = JsonSerializer.Serialize(new SchedulePayload(
                    schedule.Hour,
                    schedule.Minute,
                    schedule.Weekdays.Distinct().OrderBy(day => (int)day)
                        .Select(day => day.ToString()).ToArray()), JsonOptions);
                return true;

            case GeofenceTrigger geofence:
                if (!double.IsFinite(geofence.Latitude) || geofence.Latitude is < -90 or > 90
                    || !double.IsFinite(geofence.Longitude) || geofence.Longitude is < -180 or > 180
                    || !double.IsFinite(geofence.RadiusMeters) || geofence.RadiusMeters < 0
                    || !Enum.IsDefined(geofence.Event))
                {
                    return false;
                }

                kind = GeofenceKind;
                payload = JsonSerializer.Serialize(new GeofencePayload(
                    geofence.Latitude, geofence.Longitude, geofence.RadiusMeters,
                    geofence.Event.ToString()), JsonOptions);
                return true;

            case CalendarEventTrigger calendar:
                if (calendar.LeadMinutes < 1)
                {
                    return false;
                }

                kind = CalendarKind;
                payload = JsonSerializer.Serialize(new CalendarPayload(calendar.LeadMinutes), JsonOptions);
                return true;

            case PriceThresholdTrigger price:
                if (!double.IsFinite(price.ThresholdSekPerKwh) || price.ThresholdSekPerKwh <= 0
                    || !Enum.IsDefined(price.Basis))
                {
                    return false;
                }

                kind = PriceKind;
                payload = JsonSerializer.Serialize(new PricePayload(
                    price.ThresholdSekPerKwh, price.Basis.ToString()), JsonOptions);
                return true;

            default:
                return false;
        }
    }

    private static AutomationTrigger? DecodeTrigger(string kind, string payload)
    {
        try
        {
            return kind switch
            {
                ScheduleKind => DecodeSchedule(payload),
                GeofenceKind => DecodeGeofence(payload),
                CalendarKind => DecodeCalendar(payload),
                PriceKind => DecodePrice(payload),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static ScheduleTrigger? DecodeSchedule(string payload)
    {
        var data = JsonSerializer.Deserialize<SchedulePayload>(payload, JsonOptions);
        if (data is null || data.Hour is < 0 or > 23 || data.Minute is < 0 or > 59 || data.Weekdays is null)
        {
            return null;
        }

        var days = new HashSet<DayOfWeek>();
        foreach (var name in data.Weekdays)
        {
            if (name is null || !Enum.TryParse<DayOfWeek>(name, ignoreCase: false, out var day)
                || !Enum.IsDefined(day))
            {
                return null;
            }

            days.Add(day);
        }

        return new ScheduleTrigger(data.Hour, data.Minute, days);
    }

    private static GeofenceTrigger? DecodeGeofence(string payload)
    {
        var data = JsonSerializer.Deserialize<GeofencePayload>(payload, JsonOptions);
        if (data is null || !double.IsFinite(data.Latitude) || data.Latitude is < -90 or > 90
            || !double.IsFinite(data.Longitude) || data.Longitude is < -180 or > 180
            || !double.IsFinite(data.RadiusMeters) || data.RadiusMeters < 0
            || !Enum.TryParse<GeofenceEvent>(data.Event, ignoreCase: false, out var geofenceEvent)
            || !Enum.IsDefined(geofenceEvent))
        {
            return null;
        }

        return new GeofenceTrigger(data.Latitude, data.Longitude, data.RadiusMeters, geofenceEvent);
    }

    private static CalendarEventTrigger? DecodeCalendar(string payload)
    {
        var data = JsonSerializer.Deserialize<CalendarPayload>(payload, JsonOptions);
        return data is null || data.LeadMinutes < 1 ? null : new CalendarEventTrigger(data.LeadMinutes);
    }

    private static PriceThresholdTrigger? DecodePrice(string payload)
    {
        var data = JsonSerializer.Deserialize<PricePayload>(payload, JsonOptions);
        if (data is null || !double.IsFinite(data.ThresholdSekPerKwh) || data.ThresholdSekPerKwh <= 0
            || !Enum.TryParse<PriceBasis>(data.Basis, ignoreCase: false, out var basis)
            || !Enum.IsDefined(basis))
        {
            return null;
        }

        return new PriceThresholdTrigger(data.ThresholdSekPerKwh, basis);
    }

    private static AutomationRule? DecodeRow(SqliteDataReader reader)
    {
        var id = reader.GetString(0);
        var commandName = reader.GetString(3);
        if (string.IsNullOrWhiteSpace(id)
            || !Enum.TryParse<CommandCase>(commandName, ignoreCase: false, out var command)
            || !Enum.IsDefined(command)
            || !Enum.TryParse<AutomationRuleKind>(reader.GetString(6), ignoreCase: false, out var kind)
            || !Enum.IsDefined(kind))
        {
            return null;
        }

        var enabled = reader.GetInt64(4);
        if (enabled is not (0 or 1))
        {
            return null;
        }

        var trigger = DecodeTrigger(reader.GetString(1), reader.GetString(2));
        if (trigger is null || DecodeParameters(reader.GetString(10)) is not { } parameters
            || DecodeOptions(reader.GetString(11)) is not { } options)
        {
            return null;
        }

        DateOnly? day = null;
        if (!reader.IsDBNull(5))
        {
            if (!DateOnly.TryParseExact(reader.GetString(5), DateFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
            {
                return null;
            }

            day = parsed;
        }

        var target = new AutomationTarget(reader.GetString(7), reader.GetString(8), reader.GetString(9));
        if (!target.IsValid)
        {
            return null;
        }

        var rule = new AutomationRule
        {
            Id = id,
            Kind = kind,
            Target = target,
            Trigger = trigger,
            Command = command,
            Parameters = parameters,
            LeadMinutes = options.LeadMinutes,
            RequiresConfirmation = options.RequiresConfirmation,
            ConfirmedByOwner = options.ConfirmedByOwner,
            CalendarIds = options.CalendarIds,
            ReportCadence = options.ReportCadence,
            FleetOptIn = options.FleetOptIn,
            VehicleOptIns = options.VehicleOptIns,
            Enabled = enabled == 1,
            LastFiredDay = day
        };
        return AutomationRuleValidator.IsValid(rule) ? rule : null;
    }

    private static IReadOnlyDictionary<string, string>? DecodeParameters(string payload)
    {
        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(payload, JsonOptions);
            if (data is null || data.Any(pair => pair.Value is null))
            {
                return null;
            }

            return data;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static DecodedOptions? DecodeOptions(string payload)
    {
        try
        {
            var data = JsonSerializer.Deserialize<RuleOptionsPayload>(payload, JsonOptions);
            // A v1 row migrated to the new schema has an empty options object, so absent arrays
            // and dictionaries mean "none", not "corrupt".
            var calendarIds = data?.CalendarIds ?? System.Array.Empty<string>();
            var vehicleOptIns = data?.VehicleOptIns ?? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (data is null || data.LeadMinutes is < 0 or > 1440
                || calendarIds.Any(string.IsNullOrWhiteSpace)
                || vehicleOptIns.Any(pair => string.IsNullOrWhiteSpace(pair.Key)))
            {
                return null;
            }

            var cadence = ReportCadence.Weekly;
            if (data.ReportCadence is not null
                && (!Enum.TryParse(data.ReportCadence, ignoreCase: false, out cadence)
                    || !Enum.IsDefined(cadence)))
            {
                return null;
            }

            return new DecodedOptions(
                data.LeadMinutes,
                data.RequiresConfirmation,
                data.ConfirmedByOwner,
                calendarIds,
                cadence,
                data.FleetOptIn,
                new Dictionary<string, bool>(vehicleOptIns, StringComparer.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static void RetireUndecodableRows(SqliteConnection connection, SqliteTransaction transaction)
    {
        var retired = new List<string>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = $"SELECT {Columns} FROM automation_rules";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                if (id.Length > 0 && DecodeRow(reader) is null)
                {
                    retired.Add(id);
                }
            }
        }

        foreach (var id in retired)
        {
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM automation_rules WHERE rule_id = $id";
            delete.Parameters.AddWithValue("$id", id);
            delete.ExecuteNonQuery();
        }
    }

    private static long ReadPragma(SqliteCommand command, string name)
    {
        command.CommandText = $"PRAGMA {name}";
        return command.ExecuteScalar() is long value
            ? value
            : throw new InvalidDataException($"The automation rule database has an unreadable {name}.");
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

    private sealed record DecodedOptions(
        int LeadMinutes,
        bool RequiresConfirmation,
        bool ConfirmedByOwner,
        IReadOnlyList<string> CalendarIds,
        ReportCadence ReportCadence,
        bool FleetOptIn,
        IReadOnlyDictionary<string, bool> VehicleOptIns);

    private sealed record SchedulePayload(
        [property: JsonPropertyName("hour")] int Hour,
        [property: JsonPropertyName("minute")] int Minute,
        [property: JsonPropertyName("weekdays")] string[] Weekdays);

    private sealed record GeofencePayload(
        [property: JsonPropertyName("latitude")] double Latitude,
        [property: JsonPropertyName("longitude")] double Longitude,
        [property: JsonPropertyName("radius_meters")] double RadiusMeters,
        [property: JsonPropertyName("event")] string Event);

    private sealed record CalendarPayload(
        [property: JsonPropertyName("lead_minutes")] int LeadMinutes);

    private sealed record PricePayload(
        [property: JsonPropertyName("threshold_sek_per_kwh")] double ThresholdSekPerKwh,
        [property: JsonPropertyName("basis")] string Basis);

    private sealed record RuleOptionsPayload(
        [property: JsonPropertyName("lead_minutes")] int LeadMinutes,
        [property: JsonPropertyName("requires_confirmation")] bool RequiresConfirmation,
        [property: JsonPropertyName("confirmed_by_owner")] bool ConfirmedByOwner,
        [property: JsonPropertyName("calendar_ids")] string[] CalendarIds,
        [property: JsonPropertyName("report_cadence")] string ReportCadence,
        [property: JsonPropertyName("fleet_opt_in")] bool FleetOptIn,
        [property: JsonPropertyName("vehicle_opt_ins")] Dictionary<string, bool> VehicleOptIns);

    private sealed record RoutineStepPayload(
        [property: JsonPropertyName("command")] string Command,
        [property: JsonPropertyName("authorized")] bool Authorized,
        [property: JsonPropertyName("parameters")] Dictionary<string, string> Parameters);
}
