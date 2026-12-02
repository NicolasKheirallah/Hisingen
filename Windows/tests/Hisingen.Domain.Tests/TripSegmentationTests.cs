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
