using System.Text.RegularExpressions;

namespace Hisingen.Domain;

/// <summary>
/// Masks identifiers that must never reach a diagnostic line. A 17-character VIN uses the ISO 3779
/// alphabet (no I, O or Q), so the match is bounded on both sides to avoid masking longer tokens.
/// The boundary is every letter or digit, not just the VIN alphabet: a following I, O or Q is still
/// part of the surrounding word, so CamelCase identifiers such as "RefusedFutureVersion" must not
/// lose their first 17 characters to the mask. Case is irrelevant (a VIN echoed in any mixture
/// of cases is still a VIN), but the token must contain at least one digit: a 17-letter
/// identifier such as "DeleteSavedStates" is a label, not a VIN, while the same shape carrying
/// a digit is masked whatever its casing.
/// </summary>
public static class DiagnosticRedactor
{
    public const string VinMask = "[vin]";

    private static readonly Regex VinPattern = new(
        @"(?<![A-Za-z0-9])(?=[A-HJ-NPR-Za-hj-npr-z0-9]{0,16}\d)[A-HJ-NPR-Za-hj-npr-z0-9]{17}(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Replaces every VIN-shaped token in <paramref name="text"/> with <see cref="VinMask"/>.</summary>
    public static string RedactVins(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : VinPattern.Replace(text, VinMask);
}
