using System.Globalization;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Randomized equivalence between the indexed WarningEpisodesOf and the original
/// brute-force algorithm (kept below as the oracle), plus a scaled sequential count. The
/// generated facts use only payload shapes whose WarningFact mapping is mirrored field for
/// field in the oracle, with heavily overlapping imported intervals so the first-created
/// containing-episode rule is exercised.
/// </summary>
[TestClass]
public sealed class ScaledWarningEpisodesTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-scaled-warnings-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private sealed record Fact(
        long Id,
        string Key,
        string Title,
        string? Detail,
        DateTimeOffset RecordedAt,
        DateTimeOffset EventAt,
        DateTimeOffset FirstSeen,
        DateTimeOffset? OpenedAt,
        DateTimeOffset? ClearedAt,
        bool IsOpen,
        bool HasFirstSeen,
        bool HasCompleteEvent);

    private sealed class MutableEpisode(
        string code, string title, DateTimeOffset firstSeen, DateTimeOffset lastSeen, string? detail)
    {
        public string Code { get; } = code;
        public string Title { get; set; } = title;
        public DateTimeOffset FirstSeen { get; set; } = firstSeen;
        public DateTimeOffset LastSeen { get; set; } = lastSeen;
        public DateTimeOffset? ClearedAt { get; set; }
        public string? Detail { get; set; } = detail;

        public WarningEpisode ToRecord() => new(Code, Title, FirstSeen, LastSeen, ClearedAt, Detail);
    }

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) =>
        left <= right ? left : right;

    private static DateTimeOffset Later(DateTimeOffset left, DateTimeOffset right) =>
        left >= right ? left : right;

    // The original WarningEpisodesOf state machine, verbatim in behavior, with the linear
    // ClosedEpisodeContaining scan over every episode.
    private static IReadOnlyList<WarningEpisode> OracleEpisodesOf(IReadOnlyList<Fact> source)
    {
        var facts = source
            .OrderBy(fact => fact.EventAt)
            .ThenBy(fact => fact.RecordedAt)
            .ThenBy(fact => fact.Id)
            .ToArray();
        var episodes = new List<MutableEpisode>();
        var open = new Dictionary<string, MutableEpisode>(StringComparer.OrdinalIgnoreCase);

        MutableEpisode? ClosedEpisodeContaining(string key, DateTimeOffset at) =>
            episodes.FirstOrDefault(episode => episode.ClearedAt is { } cleared
                && string.Equals(episode.Code, key, StringComparison.OrdinalIgnoreCase)
                && at >= episode.FirstSeen && at <= cleared);

        foreach (var fact in facts)
        {
            if (ClosedEpisodeContaining(fact.Key, fact.FirstSeen) is { } containing && fact.IsOpen)
            {
                containing.LastSeen = Later(containing.LastSeen, fact.EventAt);
                containing.Title = fact.Title;
                containing.Detail = fact.Detail ?? containing.Detail;
                continue;
            }

            if (fact.IsOpen)
            {
                if (open.TryGetValue(fact.Key, out var current))
                {
                    current.FirstSeen = Earlier(current.FirstSeen, fact.FirstSeen);
                    current.LastSeen = Later(current.LastSeen, fact.EventAt);
                    current.Title = fact.Title;
                    current.Detail = fact.Detail ?? current.Detail;
                    continue;
                }

                var episode = new MutableEpisode(
                    fact.Key, fact.Title, fact.FirstSeen, fact.EventAt, fact.Detail);
                open[fact.Key] = episode;
                episodes.Add(episode);
                continue;
            }

            if (open.Remove(fact.Key, out var closing))
            {
                closing.ClearedAt = fact.ClearedAt ?? fact.EventAt;
                closing.LastSeen = Later(closing.LastSeen, closing.ClearedAt.Value);
                closing.FirstSeen = fact.HasFirstSeen
                    ? Earlier(closing.FirstSeen, fact.FirstSeen)
                    : closing.FirstSeen;
                closing.Title = fact.Title;
                closing.Detail = fact.Detail ?? closing.Detail;
                continue;
            }

            if (!fact.HasCompleteEvent
                || ClosedEpisodeContaining(fact.Key, fact.FirstSeen) is not null)
            {
                continue;
            }

            var firstSeen = fact.OpenedAt ?? fact.FirstSeen;
            if (episodes.Any(existing => string.Equals(
                    existing.Code, fact.Key, StringComparison.OrdinalIgnoreCase)
                && existing.FirstSeen == firstSeen))
            {
                continue;
            }

            var closed = new MutableEpisode(fact.Key, fact.Title, firstSeen, fact.EventAt, fact.Detail)
            {
                ClearedAt = fact.ClearedAt
            };
            closed.LastSeen = Later(closed.LastSeen, fact.ClearedAt!.Value);
            episodes.Add(closed);
        }

        return episodes
            .Select(episode => episode.ToRecord())
            .OrderByDescending(episode => episode.ClearedAt ?? episode.FirstSeen)
            .ToArray();
    }

    private static string Stamp(DateTimeOffset at) =>
        at.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture);

    private static string DetailField(string? detail) =>
        detail is null ? string.Empty : $"\"detail\":{Json(detail)},";

    private static string Json(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private void InsertAll(IReadOnlyList<(DateTimeOffset RecordedAt, string Payload)> rows)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = filePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
            VALUES ($provider, $account, $vin, $kind, $ticks, $payload)
            """;
        command.Parameters.AddWithValue("$provider", Vehicle.Provider);
        command.Parameters.AddWithValue("$account", Vehicle.AccountId);
        command.Parameters.AddWithValue("$vin", Vehicle.Vin);
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.Warning);
        var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);
        var payload = command.Parameters.Add("$payload", SqliteType.Text);
        foreach (var (recordedAt, text) in rows)
        {
            ticks.Value = recordedAt.UtcTicks;
            payload.Value = text;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    [TestMethod]
    public void RandomizedOverlappingIntervalsMatchTheBruteForceOracle()
    {
        var store = new VehicleHistoryStore(filePath);
        var random = new Random(20260201);
        var codes = new[] { "oil", "coolant", "washerfluid", "tyrepressure" };
        var facts = new List<Fact>();
        var rows = new List<(DateTimeOffset, string)>();
        const int factCount = 3_000;
        for (var index = 0; index < factCount; index++)
        {
            var code = codes[random.Next(codes.Length)];
            var title = $"Title {index}";
            var detail = random.Next(3) == 0 ? null : $"detail-{index}";
            var recordedAt = Origin.AddMinutes(index);
            Fact fact;
            string payload;
            switch (random.Next(4))
            {
                case 0:
                    {
                        var at = Origin.AddMinutes(random.Next(0, 60 * 24 * 30));
                        fact = new Fact(index + 1, code, title, detail, recordedAt, at, at,
                            null, null, true, false, false);
                        payload = $"{{\"code\":\"{code}\",\"message\":\"{title}\",{DetailField(detail)}\"isOpen\":true,\"reportedAt\":\"{Stamp(at)}\"}}";
                        break;
                    }
                case 1:
                    {
                        var firstSeen = Origin.AddMinutes(random.Next(0, 60 * 24 * 30));
                        var cleared = firstSeen.AddMinutes(random.Next(1, 60 * 24 * 3));
                        fact = new Fact(index + 1, code, title, detail, recordedAt, firstSeen, firstSeen,
                            null, cleared, false, true, true);
                        payload = $"{{\"warning\":\"{code}\",\"message\":\"{title}\",{DetailField(detail)}\"firstSeen\":\"{Stamp(firstSeen)}\",\"clearedAt\":\"{Stamp(cleared)}\"}}";
                        break;
                    }
                case 2:
                    {
                        var opened = Origin.AddMinutes(random.Next(0, 60 * 24 * 30));
                        var reported = opened.AddMinutes(random.Next(0, 60 * 24 * 2));
                        var cleared = reported.AddMinutes(random.Next(0, 60 * 24 * 2));
                        fact = new Fact(index + 1, code, title, detail, recordedAt, reported, opened,
                            opened, cleared, false, false, true);
                        payload = $"{{\"code\":\"{code}\",\"message\":\"{title}\",{DetailField(detail)}\"isOpen\":false,\"openedAt\":\"{Stamp(opened)}\",\"reportedAt\":\"{Stamp(reported)}\",\"clearedAt\":\"{Stamp(cleared)}\"}}";
                        break;
                    }
                default:
                    {
                        var at = Origin.AddMinutes(random.Next(0, 60 * 24 * 30));
                        fact = new Fact(index + 1, code, title, detail, recordedAt, at, at,
                            null, null, false, false, false);
                        payload = $"{{\"code\":\"{code}\",\"message\":\"{title}\",{DetailField(detail)}\"isOpen\":false,\"reportedAt\":\"{Stamp(at)}\"}}";
                        break;
                    }
            }

            facts.Add(fact);
            rows.Add((recordedAt, payload));
        }

        InsertAll(rows);
        var expected = OracleEpisodesOf(facts);
        var actual = HistoryFamilies.Read(store, Vehicle).WarningEpisodes;

        Assert.IsTrue(expected.Count > 100, $"fixture too weak: {expected.Count} episodes");
        CollectionAssert.AreEqual(expected.ToArray(), actual.ToArray());
    }

    [TestMethod]
    public void SequentialClosedEpisodesAtScaleKeepExactCount()
    {
        var store = new VehicleHistoryStore(filePath);
        const int episodeCount = 5_000;
        var rows = new List<(DateTimeOffset, string)>(episodeCount);
        for (var index = 0; index < episodeCount; index++)
        {
            var firstSeen = Origin.AddDays(index);
            var cleared = firstSeen.AddHours(1);
            rows.Add((Origin.AddMinutes(index),
                $"{{\"warning\":\"oil\",\"message\":\"Oil {index}\",\"firstSeen\":\"{Stamp(firstSeen)}\",\"clearedAt\":\"{Stamp(cleared)}\"}}"));
        }

        InsertAll(rows);
        var episodes = HistoryFamilies.Read(store, Vehicle).WarningEpisodes;

        Assert.AreEqual(episodeCount, episodes.Count);
        Assert.AreEqual(Origin.AddDays(episodeCount - 1), episodes[0].FirstSeen);
        Assert.AreEqual(Origin, episodes[^1].FirstSeen);
        Assert.AreEqual($"Oil {episodeCount - 1}", episodes[0].Title);
    }
}
