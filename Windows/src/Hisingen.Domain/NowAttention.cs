namespace Hisingen.Domain;

/// <summary>The facts that earn a row in the Now attention notice.</summary>
public enum NowAttentionKind
{
    Alarm = 1,
    LowBattery,
    Tyres,
    Software,
    Freshness
}

/// <summary>One attention row and the Car card it opens.</summary>
public readonly record struct NowAttentionFinding(NowAttentionKind Kind)
{
    public string CarAnchorId => Kind switch
    {
        NowAttentionKind.Alarm => "openings",
        NowAttentionKind.LowBattery => "battery-health",
        NowAttentionKind.Tyres => "tyres",
        NowAttentionKind.Software => "ota",
        _ => "timestamp-details"
    };
}

/// <summary>
/// Builds the attention rows in the order they are read: a triggered alarm leads, then the low
/// battery, then the tyre, software and freshness findings that used to stay out of the notice.
/// </summary>
public static class NowAttentionDecision
{
    public static IReadOnlyList<NowAttentionFinding> Findings(
        bool alarmTriggered,
        bool lowBattery,
        bool tyresNeedAttention,
        bool softwareNeedsAttention,
        bool readingIsStale)
    {
        var findings = new List<NowAttentionFinding>(5);
        if (alarmTriggered)
        {
            findings.Add(new(NowAttentionKind.Alarm));
        }

        if (lowBattery)
        {
            findings.Add(new(NowAttentionKind.LowBattery));
        }

        if (tyresNeedAttention)
        {
            findings.Add(new(NowAttentionKind.Tyres));
        }

        if (softwareNeedsAttention)
        {
            findings.Add(new(NowAttentionKind.Software));
        }

        if (readingIsStale)
        {
            findings.Add(new(NowAttentionKind.Freshness));
        }

        return findings;
    }
}
