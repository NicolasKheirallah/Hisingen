using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TripHistoryPagingTests
{
    private static readonly TripHistoryScope Vehicle =
        new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-trip-paging-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void RequestedTripIsFoundPastTheOldTwelveThousandSampleBoundary()
    {
        _ = new TripHistoryStore(filePath);
        var epoch = new DateTimeOffset(2026, 4, 1, 8, 0, 0, TimeSpan.Zero);
        using (var connection = Open())
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO trip_samples
                    (provider, account_id, vin, recorded_ticks, odometer_km)
                VALUES ($provider, $account, $vin, $ticks, $odometer)
                """;
            command.Parameters.AddWithValue("$provider", Vehicle.Provider);
            command.Parameters.AddWithValue("$account", Vehicle.AccountId);
            command.Parameters.AddWithValue("$vin", Vehicle.Vin);
            var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);
            var odometer = command.Parameters.Add("$odometer", SqliteType.Real);

            ticks.Value = epoch.UtcTicks;
            odometer.Value = 1_000d;
            command.ExecuteNonQuery();
            ticks.Value = epoch.AddMinutes(1).UtcTicks;
            odometer.Value = 1_010d;
            command.ExecuteNonQuery();

            for (var index = 0; index < 13_001; index++)
            {
                ticks.Value = epoch.AddMinutes(index + 2).UtcTicks;
                odometer.Value = 1_010d;
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        var trip = new TripHistoryStore(filePath).ReadTrips(Vehicle, limit: 1).Single();

        Assert.AreEqual(epoch, trip.StartedAt);
        Assert.AreEqual(epoch.AddMinutes(1), trip.EndedAt);
        Assert.AreEqual(10d, trip.DistanceKm);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        return connection;
    }
}
