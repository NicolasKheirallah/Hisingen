using Hisingen.Domain;

namespace Hisingen.App.Views;

/// <summary>One attention line and the Car section it opens; a null anchor is the Car page itself.</summary>
internal readonly record struct NowAttentionRow(string Text, string? AnchorId);

/// <summary>
/// The localized labels behind the attention notice. The producer in the host and the page that
/// draws the rows share this table, so a label can never drift from the destination it opens.
/// </summary>
internal static class NowAttentionPresentation
{
    public static string Label(NowAttentionKind kind) => kind switch
    {
        NowAttentionKind.Alarm => Text("NowAttentionAlarm", "Alarm triggered"),
        NowAttentionKind.LowBattery => Text("NowAttentionBattery", "Battery is low"),
        NowAttentionKind.Tyres => Text("NowAttentionTyres", "Tyre pressure needs attention"),
        NowAttentionKind.Software => Text("NowAttentionSoftware", "Software update needs attention"),
        _ => Text("NowAttentionFreshness", "Readings may be out of date")
    };

    /// <summary>The notice text: one finding per line, in reading order.</summary>
    public static string Compose(IEnumerable<NowAttentionKind> kinds) =>
        string.Join("\n", kinds.Select(Label));

    /// <summary>
    /// Turns the notice text back into rows. An unrecognised line stays visible as a plain Car
    /// row rather than disappearing, so a future finding still gets the reader somewhere.
    /// </summary>
    public static IReadOnlyList<NowAttentionRow> Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var rows = new List<NowAttentionRow>();
        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var kind = KindFor(text);
            rows.Add(new(text, kind is { } found ? new NowAttentionFinding(found).CarAnchorId : null));
        }

        return rows;
    }

    private static NowAttentionKind? KindFor(string text)
    {
        foreach (var kind in Enum.GetValues<NowAttentionKind>())
        {
            if (string.Equals(Label(kind), text, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);
}
