using System.Text.RegularExpressions;

namespace Hisingen.Domain;

/// <summary>
/// Masks identifiers that must never reach a diagnostic line. A 17-character VIN uses the ISO 3779
/// alphabet (no I, O or Q), so the match is bounded on both sides to avoid masking longer tokens.
/// </summary>
public static class DiagnosticRedactor
{
    public const string VinMask = "[vin]";

    private static readonly Regex VinPattern = new(
        @"(?<![A-HJ-NPR-Z0-9])[A-HJ-NPR-Z0-9]{17}(?![A-HJ-NPR-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Replaces every VIN-shaped token in <paramref name="text"/> with <see cref="VinMask"/>.</summary>
    public static string RedactVins(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : VinPattern.Replace(text, VinMask);
}
