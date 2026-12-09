using System;
using System.Collections.Generic;
using System.Linq;

namespace Hisingen.Domain;

/// <summary>
/// The three feature sets offered by the post-sign-in pass. The safe set never includes a remote
/// command, and the remote set is additive: it never takes away a data feature the reader already
/// had. Remote consent remains a separate preference; the returned IDs can therefore exclude the
/// remote cases while the projection re-adds them from that consent.
/// </summary>
public static class SetupPresets
{
    public const string None = "none";
    public const string Recommended = "recommended";
    public const string Safe = "safe";
    public const string Remote = "remote";

    public static IReadOnlySet<AppFeature> Features(
        string? preset, IEnumerable<AppFeature> current, bool remoteConsent)
    {
        ArgumentNullException.ThrowIfNull(current);
        var existing = current.ToHashSet();
        switch (preset)
        {
            case Recommended:
                return new HashSet<AppFeature>(AppFeatures.DefaultEnabled);
            case Safe:
                return AppFeatures.All
                    .Where(feature => !AppFeatures.IsRemoteControl(feature))
                    .ToHashSet();
            case Remote when remoteConsent:
                existing.UnionWith(AppFeatures.Remote);
                return existing;
            default:
                return existing;
        }
    }

    /// <summary>Stable IDs in the order the preference descriptor expects.</summary>
    public static string[] FeatureIds(
        string? preset, IEnumerable<string> currentIds, bool remoteConsent)
    {
        ArgumentNullException.ThrowIfNull(currentIds);
        var current = currentIds
            .Select(AppFeatures.Resolve)
            .OfType<AppFeature>()
            .ToArray();
        return Features(preset, current, remoteConsent)
            .Select(AppFeatures.Id)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
