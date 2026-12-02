using System.Globalization;

namespace Hisingen.Domain;

public enum LimitStep
{
    Five = 5,
    Ten = 10
}

public readonly record struct IntegerRange
{
    public IntegerRange(int lower, int upper)
    {
        if (lower > upper)
        {
            throw new ArgumentException("The lower bound cannot exceed the upper bound.");
        }

        Lower = lower;
        Upper = upper;
    }

    public int Lower { get; }
    public int Upper { get; }
}

/// <summary>
/// The single card behavior used by charge targets and current limits. Step sizes are a share
/// of the vehicle's ceiling, never less than one unit, and a pressed card restarts from 40 %.
/// </summary>
public static class LimitStepping
{
    public static int Size(int upperBound, LimitStep step) =>
        Math.Max(1, (int)Math.Round((double)upperBound * (int)step / 100.0, MidpointRounding.AwayFromZero));

    public static int? Raised(int current, IntegerRange range, LimitStep step)
    {
        if (current >= range.Upper)
        {
            return null;
        }

        return Math.Min(range.Upper, Math.Max(range.Lower, current + Size(range.Upper, step)));
    }

    public static int? Lowered(int current, IntegerRange range, LimitStep step)
    {
        if (current <= range.Lower)
        {
            return null;
        }

        return Math.Max(range.Lower, current - Size(range.Upper, step));
    }

    public static int RestartValue(IntegerRange range) =>
        Math.Min(range.Upper, Math.Max(range.Lower,
            (int)Math.Round(range.Upper * 0.4, MidpointRounding.AwayFromZero)));

    public static (int Value, bool Restarts) Pressed(int current, IntegerRange range, LimitStep step) =>
        Raised(current, range, step) is { } raised ? (raised, false) : (RestartValue(range), true);

    public static int? Adjusted(int current, IntegerRange range, LimitStep step, bool up) =>
        up ? Pressed(current, range, step).Value : Lowered(current, range, step);

    public static int? Entry(string text, IntegerRange range)
    {
        // Swift trims .whitespaces (space separators plus tab), not all .NET whitespace:
        // a trailing newline must stay and make the entry invalid.
        var start = 0;
        var end = text.Length;
        while (start < end && IsSwiftWhitespace(text[start]))
        {
            start++;
        }

        while (end > start && IsSwiftWhitespace(text[end - 1]))
        {
            end--;
        }

        var trimmed = text[start..end];
        if (trimmed.Length == 0 || !trimmed.All(character => character is >= '0' and <= '9'))
        {
            return null;
        }

        return int.TryParse(trimmed, out var value) && value >= range.Lower && value <= range.Upper
            ? value
            : null;
    }

    private static bool IsSwiftWhitespace(char character) =>
        character == '\t' || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.SpaceSeparator;
}

public static class ClimateCountdown
{
    /// <summary>
    /// Whole minutes left from the moment the car reported them. The count rounds up and
    /// disappears at zero rather than claiming the car gives second-level precision.
    /// </summary>
    public static int? MinutesRemaining(int minutes, DateTimeOffset reportedAt, DateTimeOffset now)
    {
        if (minutes <= 0)
        {
            return null;
        }

        var elapsed = Math.Max(0, (now - reportedAt).TotalSeconds);
        var left = (int)Math.Ceiling(((double)minutes * 60 - elapsed) / 60);
        return left > 0 ? left : null;
    }
}
