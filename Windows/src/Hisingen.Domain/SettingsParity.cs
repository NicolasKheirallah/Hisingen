using System.Text.Json;

namespace Hisingen.Domain;

/// <summary>
/// Stable key names for preferences that were renamed after a Windows build shipped them. A
/// reader's stored value moves to the current key on first read, and an archive that still uses
/// the old spelling is accepted as an alias.
/// </summary>
public static class RenamedSettings
{
    /// <summary>The key Windows wrote before the macOS spelling was adopted.</summary>
    public const string EraseDataOnSignOutLegacyKey = "erase_data_on_sign_out";

    /// <summary>The macOS key the Windows preference now uses.</summary>
    public const string EraseHistoryOnSignOutKey = "erase_history_on_sign_out";

    /// <summary>The macOS key for the reader's fleet order.</summary>
    public const string GarageVehicleOrderKey = "garage_vehicle_order_v1";
}

/// <summary>
/// The per-history-card page size map stored under <c>history_page_sizes</c>. The value is a JSON
/// object keyed by the card's stable raw id; a missing entry means the shipped page size. Unknown
/// ids and sizes outside the published choices are dropped instead of reaching a page.
/// </summary>
public static class HistoryPageSizeMap
{
    public const string Key = "history_page_sizes";

    /// <summary>The page-size choices the macOS History cards publish.</summary>
    public static IReadOnlyList<int> Choices => TabCatalog.HistoryPageSizes;

    public static IReadOnlyDictionary<TabItemId, int> Read(string? stored)
    {
        var result = new Dictionary<TabItemId, int>();
        if (string.IsNullOrWhiteSpace(stored))
        {
            return result;
        }

        Dictionary<string, int>? raw;
        try
        {
            raw = JsonSerializer.Deserialize<Dictionary<string, int>>(stored);
        }
        catch (JsonException)
        {
            return result;
        }

        if (raw is null)
        {
            return result;
        }

        foreach (var (id, size) in raw)
        {
            if (TabCatalog.Resolve(id) is { } item && Choices.Contains(size))
            {
                result[TabCatalog.Canonical(item)] = size;
            }
        }

        return result;
    }

    public static int Size(string? stored, TabItemId item)
    {
        var canonical = TabCatalog.Canonical(item);
        return Read(stored).TryGetValue(canonical, out var size)
            ? size
            : TabCatalog.DefaultHistoryPageSize(canonical);
    }

    public static string Write(IEnumerable<KeyValuePair<TabItemId, int>> sizes)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        var mapped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (item, size) in sizes)
        {
            var canonical = TabCatalog.Canonical(item);
            if (Choices.Contains(size) && TabCatalog.DefaultHistoryPageSize(canonical) > 0)
            {
                mapped[TabCatalog.Id(canonical)] = size;
            }
        }

        return mapped.Count == 0 ? "{}" : JsonSerializer.Serialize(mapped);
    }

    public static string Write(string? stored, TabItemId item, int size)
    {
        var map = Read(stored).ToDictionary(entry => entry.Key, entry => entry.Value);
        var canonical = TabCatalog.Canonical(item);
        if (size == 0)
        {
            map.Remove(canonical);
            return Write(map.Select(entry => new KeyValuePair<TabItemId, int>(entry.Key, entry.Value)));
        }

        map[canonical] = size;
        return Write(map.Select(entry => new KeyValuePair<TabItemId, int>(entry.Key, entry.Value)));
    }
}
