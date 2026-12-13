using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

public sealed partial class VehicleHistoryStore
{
    /// <summary>Cars with a cached reading, the most recently read first.</summary>
    public IReadOnlyList<TripHistoryScope> LatestCachedScopes()
    {
        using var connection = OpenConnection(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, account_id, vin FROM history_records
            WHERE kind = $kind
            GROUP BY provider, account_id, vin
            ORDER BY MAX(recorded_ticks) DESC
            """;
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.Cache);
        var scopes = new List<TripHistoryScope>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            scopes.Add(new TripHistoryScope(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return scopes;
    }
}
