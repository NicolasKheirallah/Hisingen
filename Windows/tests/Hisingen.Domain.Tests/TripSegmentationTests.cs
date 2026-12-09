using System.Text.Json;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class TripSegmentationTests
{
    public static IEnumerable<TestDataRow<TripCase>> Cases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "trip-segmentation.json");
        using var file = File.OpenRead(path);
        var fixture = JsonSerializer.Deserialize<Fixture>(file, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Trip segmentation fixture is empty.");

        foreach (var item in fixture.Cases)
        {
            yield return new TestDataRow<TripCase>(item with
            {
                Epoch = DateTimeOffset.FromUnixTimeSeconds(fixture.Epoch),
                Vin = fixture.Vin
            })
            {
                DisplayName = item.Name
            };
        }
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void MatchesSharedContract(TripCase item)
    {
        var readings = item.Readings.Select(row => new TripReading(
            row.Id, item.Epoch.AddMinutes(row.Minute), row.Odometer, row.Automatic,
            row.Manual, row.Consumption, row.Temperature, row.Latitude, row.Longitude)).ToArray();

        var expected = item.Expected.Select(row => new DetectedTrip(
            row.Id, item.Vin, item.Epoch.AddMinutes(row.StartMinute),
            item.Epoch.AddMinutes(row.EndMinute), row.DistanceKm, row.AverageConsumption,
            row.AmbientTemperatureCelsius, row.StartLatitude, row.StartLongitude,
            row.EndLatitude, row.EndLongitude)).ToArray();

        CollectionAssert.AreEqual(expected, TripSegmentation.Detect(readings, item.Vin, item.Limit).ToArray());
    }

    [TestMethod]
    public void ReconciledGapUsesTheOdometerOnlyWhenRequested()
    {
        var readings = new[]
        {
            new TripReading(1, DateTimeOffset.UnixEpoch, OdometerKm: 1000, AmbientTemperatureCelsius: 10),
            new TripReading(2, DateTimeOffset.UnixEpoch.AddMinutes(60), OdometerKm: 1010,
                AmbientTemperatureCelsius: 20)
        };

        Assert.AreEqual(0, TripSegmentation.Detect(readings, "VIN", 10).Count);
        var gap = TripSegmentation.Detect(readings, "VIN", 10, includeReconciledGaps: true);

        Assert.AreEqual(1, gap.Count);
        Assert.AreEqual("1-2-gap", gap[0].Id);
        Assert.AreEqual(10, gap[0].DistanceKm, 1e-9);
        Assert.AreEqual(15, gap[0].AmbientTemperatureCelsius!.Value, 1e-9);
        Assert.IsTrue(gap[0].IsReconciledGap);
    }

    private sealed record Fixture(long Epoch, string Vin, TripCase[] Cases);

    public sealed record TripCase(string Name, int Limit, Reading[] Readings, ExpectedTrip[] Expected)
    {
        public DateTimeOffset Epoch { get; init; }
        public string Vin { get; init; } = "";
    }

    public sealed record Reading(
        long Id, int Minute, double? Odometer, double? Automatic, double? Manual,
        double? Consumption, double? Temperature, double? Latitude, double? Longitude);

    public sealed record ExpectedTrip(
        string Id, int StartMinute, int EndMinute, double DistanceKm, double? AverageConsumption,
        double? AmbientTemperatureCelsius, double? StartLatitude, double? StartLongitude,
        double? EndLatitude, double? EndLongitude);
}
