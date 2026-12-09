using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class CalendarWriteBackTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 7, 6, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ComposerPlacesAChargingWindowOnTheNextStartAndKeepsTheKey()
    {
        var schedule = new PlanSchedule(
            ScheduleKind.GlobalCharging,
            StartHour: 22,
            StartMinute: 0,
            EndHour: 6,
            EndMinute: 0);

        var composed = PlanCalendarEvents.Compose(
            schedule,
            new DateTimeOffset(2026, 12, 7, 22, 0, 0, TimeSpan.Zero),
            "Charging",
            "Polestar 3",
            "vehicle|globalCharging|22:0",
            Now,
            TimeZoneInfo.Utc);

        Assert.IsNotNull(composed);
        Assert.AreEqual("Charging (Polestar 3)", composed.Title);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 8, 6, 0, 0, TimeSpan.Zero), composed.End);
        Assert.IsTrue(PlanCalendarEvents.NotesContainKey(
            composed.Notes, "vehicle|globalCharging|22:0"));
        CollectionAssert.AreEqual(
            new[] { "vehicle|globalCharging|22:0" },
            PlanCalendarEvents.KeysInNotes(composed.Notes).ToArray());
    }

    [TestMethod]
    public void ComposerRefusesAnInstantThatHasAlreadyPassed()
    {
        var schedule = new PlanSchedule(ScheduleKind.Departure, StartHour: 7, StartMinute: 0);

        var composed = PlanCalendarEvents.Compose(
            schedule, Now.AddMinutes(-1), "Departure", "Car", "key", Now, TimeZoneInfo.Utc);

        Assert.IsNull(composed);
    }

    [TestMethod]
    public void TheDedupeKeyIncludesTheVehicleScopeWhenOneIsSupplied()
    {
        var schedule = new PlanSchedule(ScheduleKind.Departure, StartHour: 7, StartMinute: 0);

        var scoped = PlanCalendarEvents.DedupeKey("vehicle-hash", schedule);
        var unscoped = PlanCalendarEvents.DedupeKey(null, schedule);

        StringAssert.StartsWith(scoped, "vehicle-hash|");
        Assert.AreEqual(PlanTimeline.Identity(schedule), unscoped);
    }

    [TestMethod]
    public async Task SyncCreatesOnceAndThenReportsTheExistingEvent()
    {
        var writer = new FakeCalendarWriter();
        var sync = new PlanCalendarSync(writer);
        var desired = new[]
        {
            Desired("key-1", Now.AddHours(1))
        };

        var first = await sync.SyncAsync(desired);
        var second = await sync.SyncAsync(desired);

        Assert.AreEqual(1, first.Created);
        Assert.AreEqual(1, writer.Writes);
        Assert.AreEqual(1, second.Existing);
        Assert.AreEqual(1, writer.Writes);
    }

    [TestMethod]
    public async Task DuplicateDesiredKeysProduceOneEvent()
    {
        var writer = new FakeCalendarWriter();
        var sync = new PlanCalendarSync(writer);
        var item = Desired("same", Now.AddHours(1));

        var result = await sync.SyncAsync([item, item]);

        Assert.AreEqual(1, result.Created);
        Assert.AreEqual(1, writer.Writes);
    }

    [TestMethod]
    public async Task AnEventAlreadyInTheCalendarStoreIsNotWrittenAgain()
    {
        var writer = new FakeCalendarWriter();
        var existing = Desired("persisted", Now.AddHours(1));
        writer.Events.Add(existing);
        var sync = new PlanCalendarSync(writer);

        var result = await sync.SyncAsync([existing]);

        Assert.AreEqual(0, result.Created);
        Assert.AreEqual(1, result.Existing);
        Assert.AreEqual(0, writer.Writes);
    }

    [TestMethod]
    public async Task CancellationStopsBeforeAnyWrite()
    {
        var writer = new FakeCalendarWriter();
        var sync = new PlanCalendarSync(writer);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await sync.SyncAsync([Desired("cancelled", Now.AddHours(1))], cancellation.Token);

        Assert.IsTrue(result.Cancelled);
        Assert.AreEqual(0, writer.Writes);
    }

    [TestMethod]
    public async Task AnUnavailableCalendarStoreIsReportedInsteadOfRetried()
    {
        var writer = new FakeCalendarWriter { FailRead = true };
        var sync = new PlanCalendarSync(writer);

        var result = await sync.SyncAsync([Desired("unavailable", Now.AddHours(1))]);

        Assert.IsTrue(result.StoreUnavailable);
        Assert.AreEqual(0, writer.Writes);
    }

    [TestMethod]
    public async Task AFailedSaveIsReportedAndDoesNotPoisonTheNextAttempt()
    {
        var writer = new FakeCalendarWriter { FailNextWrite = true };
        var sync = new PlanCalendarSync(writer);
        var desired = new[] { Desired("retry", Now.AddHours(1)) };

        var failed = await sync.SyncAsync(desired);
        var retried = await sync.SyncAsync(desired);

        Assert.AreEqual(1, failed.SaveFailed);
        Assert.AreEqual(1, retried.Created);
        Assert.AreEqual(1, writer.Writes);
    }

    private static PlanCalendarEvent Desired(string key, DateTimeOffset start) => new(
        key,
        "Charging",
        PlanCalendarEvents.NoteBody + "\n" + PlanCalendarEvents.KeyLine(key),
        start,
        start.AddHours(2));

    private sealed class FakeCalendarWriter : IPlanCalendarWriter
    {
        public List<PlanCalendarEvent> Events { get; } = [];
        public int Writes { get; private set; }
        public bool FailRead { get; init; }
        public bool FailNextWrite { get; set; }

        public Task<IReadOnlyList<PlanCalendarEvent>> ReadAsync(
            DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
        {
            if (FailRead)
            {
                throw new InvalidOperationException("Calendar unavailable.");
            }

            return Task.FromResult<IReadOnlyList<PlanCalendarEvent>>(
                Events.Where(item => item.End >= from && item.Start <= to).ToArray());
        }

        public Task WriteAsync(PlanCalendarEvent value, CancellationToken cancellationToken)
        {
            if (FailNextWrite)
            {
                FailNextWrite = false;
                throw new InvalidOperationException("Save failed.");
            }

            Writes++;
            Events.Add(value);
            return Task.CompletedTask;
        }
    }
}
