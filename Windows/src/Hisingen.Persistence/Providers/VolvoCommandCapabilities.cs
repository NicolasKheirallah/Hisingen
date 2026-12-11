using System.Text.Json;
using Hisingen.Persistence.Commands;

namespace Hisingen.Persistence.Providers;

public static class VolvoCommandCapabilities
{
    public static IReadOnlySet<CommandCase>? Decode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            // macOS accepts either the {data:[...]} envelope or a bare root array; any
            // other shape stays unreadable so the caller can refuse a garbage 200 body.
            JsonElement items;
            if (root.ValueKind == JsonValueKind.Array)
            {
                items = root;
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Array)
            {
                items = data;
            }
            else return null;

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? value = null;
                if (item.TryGetProperty("href", out var href) && href.ValueKind == JsonValueKind.String)
                {
                    value = href.GetString()?.Trim().TrimEnd('/').Split('/').LastOrDefault();
                }
                if (string.IsNullOrWhiteSpace(value) && item.TryGetProperty("command", out var name)
                    && name.ValueKind == JsonValueKind.String) value = name.GetString();
                if (!string.IsNullOrWhiteSpace(value)) names.Add(value.Trim().Replace('_', '-'));
            }

            return VolvoCommandSink.KnownEndpoints
                .Where(pair => names.Contains(pair.Value.Path)
                    || (pair.Key == CommandCase.HonkAndFlash && names.Contains("honk-and-flash")))
                .Select(pair => pair.Key).ToHashSet();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
