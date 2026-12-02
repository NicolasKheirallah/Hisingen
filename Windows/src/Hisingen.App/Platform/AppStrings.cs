using Microsoft.Windows.ApplicationModel.Resources;

namespace Hisingen.App.Platform;

/// <summary>
/// The one lookup for strings read from code. A dotted resw name (Tab.Now.Header) is addressed by
/// its path form (Tab/Now/Header). Generated application strings are checked first; runtime
/// additions live in a separate PRI subtree and are used only when the primary key is absent.
/// Lookups never throw: a WinRT exception raised inside a layout pass ends the process even when
/// managed code catches it, so a missing name returns null.
/// </summary>
internal static class AppStrings
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string?> Cache = new(StringComparer.Ordinal);
    private static ResourceMap? primaryMap;
    private static ResourceMap? runtimeMap;
    private static bool primaryUnavailable;
    private static bool runtimeUnavailable;

    public static string Get(string key, string fallback) => Find(key) ?? fallback;

    public static string? Find(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var value = Read(key.Replace('.', '/'));
            if (value is null && key.Contains('.'))
            {
                // The generator also ships a few names without separators (TrayTooltipNormal).
                value = Read(key.Replace(".", string.Empty, StringComparison.Ordinal));
            }

            Cache[key] = value;
            return value;
        }
    }

    private static string? Read(string path)
    {
        if (primaryUnavailable && runtimeUnavailable)
        {
            return null;
        }

        return ReadSubtree(ref primaryMap, ref primaryUnavailable, "Resources", path)
            ?? ReadSubtree(ref runtimeMap, ref runtimeUnavailable,
                ResourceIdentifier("RuntimeResources", "runtime resource subtree"), path);
    }

    private static string? ReadSubtree(
        ref ResourceMap? map, ref bool unavailable, string subtree, string path)
    {
        if (unavailable)
        {
            return null;
        }

        try
        {
            map ??= new ResourceManager().MainResourceMap.TryGetSubtree(subtree);
            if (map is null)
            {
                unavailable = true;
                return null;
            }

            return map.TryGetValue(path)?.ValueAsString is { Length: > 0 } value
                ? value
                : null;
        }
        catch (Exception exception)
        {
            // One broken subtree must not hide the other or stop layout.
            unavailable = true;
            StartupLog.Write("strings", exception);
            return null;
        }
    }

    private static string ResourceIdentifier(string key, string fallback) => key;
}
