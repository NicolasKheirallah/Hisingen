using System.Text.Json;

namespace Hisingen.Domain;

/// <summary>
/// One row on the Charging card, in the reader's order. The first twelve values are the macOS
/// identifiers; <see cref="Power"/> is the live charging-power reading the Windows card adds
/// after them. A stored <c>power</c> value from an older Windows build keeps working.
/// </summary>
public enum ChargingStat
{
    Connection,
    Type,
    Draw,
    Limit,
    Voltage,
    Target,
    PowerModule,
    TimeToTarget,
    TimeToMinSoc,
    AvgConsumption,
    AvgSinceCharge,
    EnergySinceCharge,
    Power
}

public static class ChargingStatOrder
{
    /// <summary>The twelve macOS rows, in their shipped order.</summary>
    public static readonly IReadOnlyList<ChargingStat> MacOSStats =
    [
        ChargingStat.Connection, ChargingStat.Type, ChargingStat.Draw, ChargingStat.Limit,
        ChargingStat.Voltage, ChargingStat.Target, ChargingStat.PowerModule,
        ChargingStat.TimeToTarget, ChargingStat.TimeToMinSoc, ChargingStat.AvgConsumption,
        ChargingStat.AvgSinceCharge, ChargingStat.EnergySinceCharge
    ];

    /// <summary>Everything the Windows card can draw, macOS order first and live power last.</summary>
    public static readonly IReadOnlyList<ChargingStat> All = [.. MacOSStats, ChargingStat.Power];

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

        var known = All.ToDictionary(Id, StringComparer.Ordinal);
        var ordered = (ids ?? []).OfType<string>().Where(known.ContainsKey).Select(id => known[id]);
        return ordered.Concat(All).Distinct().ToArray();
    }

    public static string Write(IEnumerable<ChargingStat> order) => JsonSerializer.Serialize(order.Select(Id));
}
