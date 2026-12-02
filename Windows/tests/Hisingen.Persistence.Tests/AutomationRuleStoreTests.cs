using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class AutomationRuleStoreTests
{
    private readonly List<string> paths = [];

    [TestInitialize]
    public void SetUp() => paths.Clear();

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var path in paths)
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }

        paths.Clear();
    }

    [TestMethod]
    public void RoundTripsAllFourTriggerShapesWithExactFields()
    {
        var rules = new[]
        {
            new AutomationRule
            {
                Id = "schedule",
                Trigger = ScheduleTrigger.Create(7, 30, new[] { DayOfWeek.Monday, DayOfWeek.Wednesday }),
                Command = CommandCase.Lock,
                Enabled = true,
                LastFiredDay = new DateOnly(2026, 11, 28)
            },
            new AutomationRule
            {
                Id = "geofence",
                Trigger = GeofenceTrigger.Create(57.7, 11.97, 250.5, GeofenceEvent.Entry),
                Command = CommandCase.StartClimate,
                Enabled = false
            },
            new AutomationRule
            {
                Id = "calendar",
                Trigger = CalendarEventTrigger.Create(45),
                Command = CommandCase.StartPreCleaning,
                Enabled = true,
                LastFiredDay = new DateOnly(2026, 11, 29)
            },
            new AutomationRule
            {
                Id = "price",
                Trigger = new PriceThresholdTrigger(3.75, PriceBasis.AllIn),
                Command = CommandCase.StartChargingOverride,
                Enabled = false
            }
        };
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        foreach (var rule in rules)
        {
            Assert.IsTrue(store.Upsert(rule));
        }

        var reopened = new AutomationRuleStore(path);
        var decoded = reopened.ReadAll();
        Assert.HasCount(rules.Length, decoded);
        foreach (var expected in rules)
        {
            AssertRule(expected, decoded.Single(rule => rule.Id == expected.Id));
        }
    }

    [TestMethod]
    public void UpsertReplacesTheRuleWithTheSameId()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        var original = new AutomationRule
        {
            Id = "same",
            Trigger = new CalendarEventTrigger(10),
            Command = CommandCase.Lock,
            Enabled = true,
            LastFiredDay = new DateOnly(2026, 1, 1)
        };
        var replacement = new AutomationRule
        {
            Id = "same",
            Trigger = new PriceThresholdTrigger(2.5, PriceBasis.Retail),
            Command = CommandCase.StopClimate,
            Enabled = false,
            LastFiredDay = new DateOnly(2026, 2, 2)
        };

        Assert.IsTrue(store.Upsert(original));
        Assert.IsTrue(store.Upsert(replacement));

        var decoded = store.ReadAll();
        Assert.HasCount(1, decoded);
        AssertRule(replacement, decoded[0]);
        AssertRule(replacement, new AutomationRuleStore(path).ReadAll().Single());
    }

    [TestMethod]
    public void DeleteRemovesOnlyTheNamedRule()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        Assert.IsTrue(store.Upsert(Rule("one", new CalendarEventTrigger(5))));
        Assert.IsTrue(store.Upsert(Rule("two", new CalendarEventTrigger(10))));

        Assert.IsTrue(store.Delete("one"));
        Assert.IsFalse(store.Delete("one"));
        Assert.IsFalse(store.Delete("missing"));

        var decoded = new AutomationRuleStore(path).ReadAll();
        Assert.HasCount(1, decoded);
        Assert.AreEqual("two", decoded[0].Id);
    }

    [TestMethod]
    public void SetEnabledPersistsBothDirections()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        Assert.IsTrue(store.Upsert(Rule("toggle", new CalendarEventTrigger(15))));

        Assert.IsTrue(store.SetEnabled("toggle", false));
        Assert.IsFalse(store.ReadAll()[0].Enabled);
        Assert.IsFalse(new AutomationRuleStore(path).ReadAll()[0].Enabled);

        Assert.IsTrue(store.SetEnabled("toggle", true));
        Assert.IsTrue(new AutomationRuleStore(path).ReadAll()[0].Enabled);
        Assert.IsFalse(store.SetEnabled("missing", true));
    }

    [TestMethod]
    public void MarkFiredSurvivesReopen()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        Assert.IsTrue(store.Upsert(Rule("daily", ScheduleTrigger.Create(8, 0))));
        var day = new DateOnly(2026, 11, 29);

        Assert.IsTrue(store.MarkFired("daily", day));
        Assert.AreEqual<DateOnly?>(day, store.ReadAll()[0].LastFiredDay);
        Assert.AreEqual<DateOnly?>(day, new AutomationRuleStore(path).ReadAll()[0].LastFiredDay);
        Assert.IsFalse(store.MarkFired("missing", day));
    }

    [TestMethod]
    public void UnknownTriggerShapeAndInvalidHeadersAreRefused()
    {
        var store = new AutomationRuleStore(NewPath());
        Assert.IsFalse(store.Upsert(Rule("custom", new CustomTrigger())));
        Assert.IsFalse(store.Upsert(new AutomationRule
        {
            Id = string.Empty,
            Trigger = new CalendarEventTrigger(10),
            Command = CommandCase.Lock
        }));
        Assert.IsFalse(store.Upsert(new AutomationRule
        {
            Id = "   ",
            Trigger = new CalendarEventTrigger(10),
            Command = CommandCase.Lock
        }));
        Assert.IsFalse(store.Upsert(Rule("undefined", new CalendarEventTrigger(10), (CommandCase)9999)));
        // Non-finite geometry and price thresholds are refused before anything is persisted.
        Assert.IsFalse(store.Upsert(Rule("nan-lat", new GeofenceTrigger(double.NaN, 10, 100, GeofenceEvent.Entry))));
        Assert.IsFalse(store.Upsert(Rule("inf-radius", new GeofenceTrigger(10, 10, double.PositiveInfinity, GeofenceEvent.Exit))));
        Assert.IsFalse(store.Upsert(Rule("nan-price", new PriceThresholdTrigger(double.NaN, PriceBasis.Retail))));
        Assert.IsEmpty(store.ReadAll());
    }

    [TestMethod]
    public void UnknownKindAndMalformedPayloadFailClosed()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        Assert.IsTrue(store.Upsert(Rule("valid", new CalendarEventTrigger(15))));

        var cases = new (string Id, string Kind, string Payload)[]
        {
            ("unknown-kind", "teleport", """{"lead_minutes":15}"""),
            ("bad-json", "calendar", "{"),
            ("wrong-shape", "calendar", """{"lead_minutes":"fifteen"}"""),
            ("extra-field", "calendar", """{"lead_minutes":15,"extra":1}"""),
            ("unknown-event", "geofence",
                """{"latitude":57.7,"longitude":11.9,"radius_meters":100,"event":"Teleport"}"""),
            ("unknown-basis", "price", """{"threshold_sek_per_kwh":3.5,"basis":"Wholesale"}"""),
            ("bad-weekday", "schedule", """{"hour":8,"minute":0,"weekdays":["Funday"]}""")
        };
        foreach (var (id, kind, payload) in cases)
        {
            InsertRaw(path, id, kind, payload);
            Assert.IsEmpty(store.ReadAll());
            DeleteRaw(path, id);
        }

        Assert.HasCount(1, store.ReadAll());
    }

    [TestMethod]
    public void MalformedCommandAndDateFailClosed()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        Assert.IsTrue(store.Upsert(Rule("valid", new CalendarEventTrigger(15))));

        InsertRaw(path, "bad-command", "calendar", """{"lead_minutes":15}""", commandCase: "NotACommand");
        Assert.IsEmpty(store.ReadAll());
        DeleteRaw(path, "bad-command");

        InsertRaw(path, "bad-date", "calendar", """{"lead_minutes":15}""", lastFiredDay: "29-11-2026");
        Assert.IsEmpty(store.ReadAll());
        DeleteRaw(path, "bad-date");

        Assert.HasCount(1, store.ReadAll());
    }

    [TestMethod]
    public void ForeignDatabaseFileIsRefused()
    {
        var path = NewPath();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated (id INTEGER PRIMARY KEY)";
            command.ExecuteNonQuery();
        }

        Assert.ThrowsExactly<InvalidDataException>(() => new AutomationRuleStore(path));
    }

    [TestMethod]
    public void Av1DatabaseMigratesAndKeepsSafeRulesWhileRetiringUnsafeOnes()
    {
        var path = NewPath();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA application_id = 0x4155524C;
                PRAGMA user_version = 1;
                CREATE TABLE automation_rules (
                    rule_id TEXT PRIMARY KEY NOT NULL,
                    trigger_kind TEXT NOT NULL,
                    trigger_payload TEXT NOT NULL,
                    command_case TEXT NOT NULL,
                    enabled INTEGER NOT NULL CHECK (enabled IN (0, 1)),
                    last_fired_day TEXT
                ) STRICT;
                INSERT INTO automation_rules
                    (rule_id, trigger_kind, trigger_payload, command_case, enabled, last_fired_day)
                VALUES
                    ('schedule', 'schedule', '{"hour":7,"minute":30,"weekdays":["Monday"]}', 'Lock', 1, NULL),
                    ('geofence', 'geofence',
                        '{"latitude":57.7,"longitude":11.97,"radius_meters":250.5,"event":"Entry"}',
                        'StartClimate', 1, NULL),
                    ('calendar', 'calendar', '{"lead_minutes":45}', 'StartPreCleaning', 1, NULL),
                    ('price', 'price', '{"threshold_sek_per_kwh":3.75,"basis":"AllIn"}',
                        'StartChargingOverride', 1, NULL),
                    ('retired-unlock', 'calendar', '{"lead_minutes":15}', 'Unlock', 1, NULL),
                    ('retired-no-id', 'calendar', '{"lead_minutes":15}', 'UpdateChargeLocationAlias', 1, NULL);
                """;
            command.ExecuteNonQuery();
        }

        var migrated = new AutomationRuleStore(path);
        var rules = migrated.List();
        Assert.HasCount(4, rules);
        Assert.AreEqual(7, ((ScheduleTrigger)rules.Single(rule => rule.Id == "schedule").Trigger).Hour);
        Assert.AreEqual(GeofenceEvent.Entry,
            ((GeofenceTrigger)rules.Single(rule => rule.Id == "geofence").Trigger).Event);
        Assert.AreEqual(45, ((CalendarEventTrigger)rules.Single(rule => rule.Id == "calendar").Trigger).LeadMinutes);
        Assert.AreEqual(3.75,
            ((PriceThresholdTrigger)rules.Single(rule => rule.Id == "price").Trigger).ThresholdSekPerKwh);

        // A v1 row that would fire a confirmation-required command, or a location write with no
        // saved identifier, is intentionally retired rather than migrated into a dangerous rule.
        Assert.IsFalse(rules.Any(rule => rule.Id == "retired-unlock"));
        Assert.IsFalse(rules.Any(rule => rule.Id == "retired-no-id"));

        Assert.IsTrue(migrated.SetEnabled("schedule", false));
        Assert.IsFalse(new AutomationRuleStore(path).List().Single(rule => rule.Id == "schedule").Enabled);
    }

    private static AutomationRule Rule(
        string id, AutomationTrigger trigger, CommandCase command = CommandCase.Lock) =>
        new() { Id = id, Trigger = trigger, Command = command };

    private static void AssertRule(AutomationRule expected, AutomationRule actual)
    {
        Assert.AreEqual(expected.Id, actual.Id);
        Assert.AreEqual(expected.Command, actual.Command);
        Assert.AreEqual(expected.Enabled, actual.Enabled);
        Assert.AreEqual<DateOnly?>(expected.LastFiredDay, actual.LastFiredDay);
        Assert.AreEqual(expected.Trigger.GetType(), actual.Trigger.GetType());

        switch (expected.Trigger)
        {
            case ScheduleTrigger schedule:
                Assert.IsInstanceOfType(actual.Trigger, typeof(ScheduleTrigger));
                var decodedSchedule = (ScheduleTrigger)actual.Trigger;
                Assert.AreEqual(schedule.Hour, decodedSchedule.Hour);
                Assert.AreEqual(schedule.Minute, decodedSchedule.Minute);
                Assert.IsTrue(schedule.Weekdays.SetEquals(decodedSchedule.Weekdays));
                break;
            case GeofenceTrigger geofence:
                Assert.IsInstanceOfType(actual.Trigger, typeof(GeofenceTrigger));
                var decodedGeofence = (GeofenceTrigger)actual.Trigger;
                Assert.AreEqual(geofence.Latitude, decodedGeofence.Latitude);
                Assert.AreEqual(geofence.Longitude, decodedGeofence.Longitude);
                Assert.AreEqual(geofence.RadiusMeters, decodedGeofence.RadiusMeters);
                Assert.AreEqual(geofence.Event, decodedGeofence.Event);
                break;
            case CalendarEventTrigger calendar:
                Assert.IsInstanceOfType(actual.Trigger, typeof(CalendarEventTrigger));
                Assert.AreEqual(calendar.LeadMinutes, ((CalendarEventTrigger)actual.Trigger).LeadMinutes);
                break;
            case PriceThresholdTrigger price:
                Assert.IsInstanceOfType(actual.Trigger, typeof(PriceThresholdTrigger));
                var decodedPrice = (PriceThresholdTrigger)actual.Trigger;
                Assert.AreEqual(price.ThresholdSekPerKwh, decodedPrice.ThresholdSekPerKwh);
                Assert.AreEqual(price.Basis, decodedPrice.Basis);
                break;
            default:
                Assert.Fail("Unexpected trigger shape.");
                break;
        }
    }

    private string NewPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-automation-test-{Guid.NewGuid():N}.sqlite3");
        paths.Add(path);
        return path;
    }

    private static SqliteConnection OpenRaw(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void InsertRaw(
        string path, string id, string kind, string payload,
        string commandCase = "Lock", int enabled = 1, string? lastFiredDay = null)
    {
        using var connection = OpenRaw(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO automation_rules
                (rule_id, trigger_kind, trigger_payload, command_case, enabled, last_fired_day)
            VALUES ($id, $kind, $payload, $command, $enabled, $day)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$command", commandCase);
        command.Parameters.AddWithValue("$enabled", enabled);
        command.Parameters.Add("$day", SqliteType.Text).Value = (object?)lastFiredDay ?? DBNull.Value;
        command.ExecuteNonQuery();
    }

    private static void DeleteRaw(string path, string id)
    {
        using var connection = OpenRaw(path);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM automation_rules WHERE rule_id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private sealed record CustomTrigger : AutomationTrigger;
}
