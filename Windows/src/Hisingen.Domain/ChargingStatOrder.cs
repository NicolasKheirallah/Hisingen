using System.Text.Json;

namespace Hisingen.Domain;

public enum ChargingStat { Connection, Power, Draw, Limit, Voltage, Target, TimeToTarget }

public static class ChargingStatOrder
{
    private static readonly ChargingStat[] DefaultOrder = Enum.GetValues<ChargingStat>();

    public static string Id(this ChargingStat stat) => JsonNamingPolicy.CamelCase.ConvertName(stat.ToString());

    public static ChargingStat[] Read(string? stored)
    {
        string[]? ids;
        try
        {
            ids = string.IsNullOrWhiteSpace(stored) ? null : JsonSerializer.Deserialize<string[]>(stored);
        }
        catch (JsonException)
        {
            ids = null;
        }

        var known = DefaultOrder.ToDictionary(Id, StringComparer.Ordinal);
        var ordered = (ids ?? []).OfType<string>().Where(known.ContainsKey).Select(id => known[id]);
        return ordered.Concat(DefaultOrder).Distinct().ToArray();
    }

    public static string Write(IEnumerable<ChargingStat> order) => JsonSerializer.Serialize(order.Select(Id));
}
