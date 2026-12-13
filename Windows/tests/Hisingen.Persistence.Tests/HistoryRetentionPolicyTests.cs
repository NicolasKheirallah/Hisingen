using System.Text.Json;
using Hisingen.Persistence.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryRetentionPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly HistoryRetentionPolicy Policy = new();

    [TestMethod]
    public void HorizonTableMatchesPortedRetentionContract()
    {
        var horizons = new Dictionary<HistoryKind, int>
        {
            [HistoryKind.ChargingSession] = 730,
            [HistoryKind.ChargingSample] = 90,
            [HistoryKind.ConsumptionUnit] = 365,
            [HistoryKind.Activity] = 180,
            [HistoryKind.Warning] = 365,
            [HistoryKind.Diagnostic] = 1,
            [HistoryKind.Health] = 730,
            [HistoryKind.Fuel] = 730,
            [HistoryKind.Maintenance] = 730,
            [HistoryKind.TripPurpose] = 730,
            [HistoryKind.HiddenTrip] = 730,
            [HistoryKind.TyrePressure] = 365,
            [HistoryKind.AirQuality] = 365,
            [HistoryKind.CabinClimate] = 180,
            [HistoryKind.Connectivity] = 180,
            [HistoryKind.SoftwareVersion] = 730,
            [HistoryKind.BatteryLevel] = 365,
            [HistoryKind.EnergyBreakdown] = 365
        };
        foreach (var (kind, days) in horizons)
        {
            Assert.AreEqual(days, Policy.HorizonDays(kind), $"horizon for {kind}");
        }

        // Cache is bounded by row rank rather than age.
        Assert.AreEqual(7, Policy.HorizonDays(HistoryKind.Cache));
        Assert.AreEqual(24, HistoryRetentionPolicy.CacheRowCap);
    }

    [TestMethod]
    public void RowsExpirePastTheirHorizonButNotAtTheBoundary()
    {
        Assert.AreEqual(730, Policy.HorizonDays(HistoryKind.ChargingSession));
        Assert.AreEqual(90, Policy.PruneHorizonDays(HistoryKind.ChargingSession));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.ChargingSession, Now.AddDays(-90), Now, Policy));
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.ChargingSession, Now.AddDays(-90).AddTicks(-1), Now, Policy));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Activity, Now.AddDays(-179), Now, Policy));
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.Activity, Now.AddDays(-181), Now, Policy));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Diagnostic, Now.AddDays(-1), Now, Policy));
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.Diagnostic, Now.AddDays(-2), Now, Policy));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Health, Now.AddDays(-729), Now, Policy));
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.Health, Now.AddDays(-731), Now, Policy));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Activity, Now.AddDays(1), Now, Policy));
    }

    [TestMethod]
    public void OpenWarningsAreNeverExpired()
    {
        var old = Now.AddDays(-400);
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.Warning, old, Now, Policy));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Warning, old, Now, Policy, isOpenWarning: true));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Warning, Now.AddDays(-364), Now, Policy));
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.Warning, Now.AddDays(-366), Now, Policy));
        foreach (var durable in new[] { HistoryKind.Fuel, HistoryKind.Maintenance, HistoryKind.HiddenTrip })
        {
            Assert.IsFalse(ExpiredRows.Includes(durable, Now.AddDays(-5000), Now, Policy), $"{durable} never ages out");
        }
    }

    [TestMethod]
    public void WarningRetentionAndEpisodeReaderAgreeOnClosedLegacyShapes()
    {
        foreach (var closed in new[]
        {
            """{"clearedAt":"2026-02-01T10:00:00Z"}""",
            """{"cleared_at":"2026-02-01T10:00:00Z"}""",
            """{"endedAt":"2026-02-01T10:00:00Z"}""",
            """{"closedAt":"2026-02-01T10:00:00Z"}""",
            """{"resolvedAt":"2026-02-01T10:00:00Z"}""",
            """{"closed":true}""",
            """{"resolved":true}""",
            """{"isOpen":false}""",
            """{"status":"cleared"}"""
        })
        {
            Assert.IsFalse(WarningRetention.IsOpen(closed), $"retention: {closed}");
            Assert.IsFalse(HistoryFamilies.IsWarningOpen(closed), $"timeline: {closed}");
        }

        foreach (var open in new[]
        {
            """{"isOpen":true}""",
            """{"clearedAt":null}""",
            """{"clearedAt":""}""",
            """{"closed":false}""",
            """{"status":"active"}""",
            "not json",
            "[]"
        })
        {
            Assert.IsTrue(WarningRetention.IsOpen(open), $"retention: {open}");
            Assert.IsTrue(HistoryFamilies.IsWarningOpen(open), $"timeline: {open}");
        }
    }

    [TestMethod]
    public void CacheExpirationUsesRankCapInsteadOfAge()
    {
        var old = Now.AddDays(-1000);
        foreach (var rank in new[] { -1, 0, 1, 24 })
        {
            Assert.IsFalse(ExpiredRows.Includes(HistoryKind.Cache, old, Now, Policy, cacheRank: rank));
        }

        foreach (var rank in new[] { 25, 26, 100 })
        {
            Assert.IsTrue(ExpiredRows.Includes(HistoryKind.Cache, old, Now, Policy, cacheRank: rank));
        }

        Assert.IsTrue(Policy.ShouldExpire(HistoryKind.Cache, Now, Now, cacheRank: 25));
        Assert.IsFalse(Policy.ShouldExpire(HistoryKind.Cache, Now, Now, cacheRank: 24));
    }

    [TestMethod]
    public void SavedRetentionIsClampedToAllowedValues()
    {
        foreach (var allowed in new[] { 30, 90, 180, 365 })
        {
            Assert.AreEqual(allowed, HistoryRetentionPolicy.NormalizeRetentionDays(allowed));
        }

        foreach (var invalid in new[] { -1, 0, 29, 45, 366, int.MaxValue })
        {
            Assert.AreEqual(90, HistoryRetentionPolicy.NormalizeRetentionDays(invalid));
        }

        Assert.AreEqual(90, HistoryRetentionPolicy.NormalizeRetentionDays(null));
        Assert.AreEqual(90, Policy.HorizonDays(HistoryKind.ChargingSample));

        var narrowed = new HistoryRetentionPolicy(30);
        Assert.AreEqual(30, narrowed.SampleRetentionDays);
        Assert.AreEqual(30, narrowed.HorizonDays(HistoryKind.ChargingSample));
        Assert.IsTrue(ExpiredRows.Includes(HistoryKind.ChargingSample, Now.AddDays(-31), Now, narrowed));
        Assert.IsFalse(ExpiredRows.Includes(HistoryKind.ChargingSample, Now.AddDays(-31), Now, Policy));

        var clamped = new HistoryRetentionPolicy(45);
        Assert.AreEqual(90, clamped.SampleRetentionDays);
        Assert.AreEqual(90, clamped.HorizonDays(HistoryKind.ChargingSample));
    }

    [TestMethod]
    public void SampleScopeRemovesOnlyHighVolumeKinds()
    {
        foreach (var kind in Enum.GetValues<HistoryKind>())
        {
            var expected = kind is HistoryKind.ChargingSample or HistoryKind.ConsumptionUnit
                or HistoryKind.BatteryLevel or HistoryKind.EnergyBreakdown;
            Assert.AreEqual(expected, HistoryEraseScope.Samples.Includes(kind), $"sample scope for {kind}");
        }

        Assert.IsTrue(HistoryEraseScope.Samples.RemovesRows());
        Assert.IsFalse(HistoryEraseScope.Samples.ScrubsLocations());
        Assert.IsFalse(HistoryEraseScope.Samples.TurnsOffLocationConsent());
    }

    [TestMethod]
    public void LocationsScopeScrubsPayloadsAndSparesCache()
    {
        foreach (var kind in Enum.GetValues<HistoryKind>())
        {
            Assert.AreEqual(kind != HistoryKind.Cache, HistoryEraseScope.Locations.Includes(kind),
                $"location scope for {kind}");
        }

        Assert.IsTrue(HistoryEraseScope.Locations.ScrubsLocations());
        Assert.IsTrue(HistoryEraseScope.Locations.TurnsOffLocationConsent());
        Assert.IsFalse(HistoryEraseScope.Locations.RemovesRows());
    }

    [TestMethod]
    public void SessionScopeDropsCachedSnapshotsAndKeepsDurableHistory()
    {
        foreach (var kind in Enum.GetValues<HistoryKind>())
        {
            Assert.AreEqual(kind == HistoryKind.Cache, HistoryEraseScope.Session.Includes(kind),
                $"session scope for {kind}");
        }

        Assert.IsFalse(HistoryEraseScope.Session.RemovesRows());
        Assert.IsFalse(HistoryEraseScope.Session.ScrubsLocations());
        Assert.IsFalse(HistoryEraseScope.Session.TurnsOffLocationConsent());
    }

    [TestMethod]
    public void EverythingScopeIncludesEveryKind()
    {
        foreach (var kind in Enum.GetValues<HistoryKind>())
        {
            Assert.IsTrue(HistoryEraseScope.Everything.Includes(kind), $"everything scope for {kind}");
        }

        Assert.IsTrue(HistoryEraseScope.Everything.RemovesRows());
    }

    [TestMethod]
    public void PayloadScrubberRemovesLocationKeysRecursively()
    {
        const string payload = """
            {
              "latitude": 57.7,
              "longitude": 11.9,
              "address": {"street": "Hidden"},
              "ADDRESS": "Also hidden",
              "kwh": 42,
              "trip": {
                "start": {"latitude": 1.0, "longitude": 2.0, "note": "keep"},
                "stops": [
                  {"latitude": 3.0, "label": "A"},
                  {"nested": [{"longitude": 4.0, "value": 5}]}
                ]
              },
              "locationName": "Gothenburg"
            }
            """;

        using var document = JsonDocument.Parse(PayloadScrubber.Scrub(payload));
        var root = document.RootElement;
        Assert.IsFalse(ContainsLocationKey(root));
        Assert.AreEqual(42, root.GetProperty("kwh").GetInt32());
        Assert.IsFalse(root.TryGetProperty("locationName", out _), "The charging-location label is location data.");
        var trip = root.GetProperty("trip");
        Assert.AreEqual("keep", trip.GetProperty("start").GetProperty("note").GetString());
        Assert.AreEqual("A", trip.GetProperty("stops")[0].GetProperty("label").GetString());
        Assert.AreEqual(5, trip.GetProperty("stops")[1].GetProperty("nested")[0].GetProperty("value").GetInt32());
    }

    [TestMethod]
    public void PayloadScrubberReturnsInvalidOrNonObjectJsonUnchanged()
    {
        foreach (var payload in new[] { "not json", "{\"latitude\": 1,", "42", "null", "[1,2,3]" })
        {
            Assert.AreEqual(payload, PayloadScrubber.Scrub(payload));
        }
    }

    [TestMethod]
    public void PayloadScrubberHandlesTopLevelArrays()
    {
        const string payload = """[{"latitude": 57.7, "kwh": 12}, {"locationName": "Gothenburg", "note": "keep"}]""";
        using var document = JsonDocument.Parse(PayloadScrubber.Scrub(payload));
        foreach (var element in document.RootElement.EnumerateArray())
        {
            Assert.IsFalse(ContainsLocationKey(element));
        }

        Assert.AreEqual(12, document.RootElement[0].GetProperty("kwh").GetInt32());
        Assert.AreEqual("keep", document.RootElement[1].GetProperty("note").GetString());
    }

    private static bool ContainsLocationKey(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.Equals("latitude", StringComparison.OrdinalIgnoreCase)
                        || property.Name.Equals("longitude", StringComparison.OrdinalIgnoreCase)
                        || property.Name.Equals("address", StringComparison.OrdinalIgnoreCase)
                        || property.Name.Equals("locationName", StringComparison.OrdinalIgnoreCase)
                        || ContainsLocationKey(property.Value))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(ContainsLocationKey);
            default:
                return false;
        }
    }
}
