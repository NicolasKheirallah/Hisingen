using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;

namespace Hisingen.Persistence.Export;

/// <summary>One named, in-memory document offered for export.</summary>
public sealed record ExportDocument(string Name, string Content);

/// <summary>Privacy boundaries applied to every document in one audit.</summary>
public sealed record ExportAuditOptions
{
    public ExportAuditOptions(bool allowPreciseLocation = false, IReadOnlySet<string>? allowedFields = null)
    {
        AllowPreciseLocation = allowPreciseLocation;
        AllowedFields = allowedFields ?? new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>Whether a coordinate field or pair may leave the machine.</summary>
    public bool AllowPreciseLocation { get; }

    /// <summary>JSON properties permitted in a document. Empty disables the allowlist rule.</summary>
    public IReadOnlySet<string> AllowedFields { get; }
}

/// <summary>One privacy rule a document violates.</summary>
public sealed record ExportAuditFinding(string Document, string Rule, string Evidence);

/// <summary>Findings from one audit; no findings means every document passed.</summary>
public sealed record ExportAuditResult(IReadOnlyList<ExportAuditFinding> Findings)
{
    public bool IsClean => Findings.Count == 0;
}

/// <summary>A production writer refused its document because the privacy audit found a leak.</summary>
public sealed class ExportAuditException : Exception
{
    public ExportAuditException(string context, IReadOnlyList<ExportAuditFinding> findings)
        : base("The " + context + " export was blocked by the privacy audit ("
            + string.Join(", ", findings.Select(finding => finding.Rule).Distinct(StringComparer.Ordinal))
            + ").")
    {
        Findings = findings;
    }

    public IReadOnlyList<ExportAuditFinding> Findings { get; }
}

/// <summary>
/// Static, I/O-free check that an export bundle carries no raw VIN, no unconsented coordinates,
/// no token or keyed secret and no JSON property outside the caller's allowlist.
/// </summary>
public static class ExportAudit
{
    public const string VinRule = "vin";
    public const string LocationRule = "location";
    public const string TokenRule = "token";
    public const string AllowlistRule = "json-allowlist";

    private const string RedactedMarker = "<redacted>";
    private const string DiagnosticMarker = "[redacted]";

    private static readonly Regex CoordinateField = new(
        @"(?i)(?<field>(?:start|end)?(?:latitude|longitude|lat|lon|lng)|coordinates?|precise\s+location)\b[""']?\s*[:=]\s*[""']?\s*(?<value>-?\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CoordinatePair = new(
        @"(?<![\d.])(?<lat>-?\d{1,2}\.\d{3,}),\s*(?<lon>-?\d{1,3}\.\d{2,})(?![\d.])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Mirrors DiagnosticRedaction's sensitive-assignment vocabulary plus the keyed names
    // FileLog.SanitizeLine masks; both layers are the authorities for what counts as a secret.
    private static readonly Regex SensitiveAssignment = new(
        @"(?i)\b(?:password|passwd|secret|client[_-]?secret|access[_-]?token|refresh[_-]?token|id[_-]?token|token|api[_-]?key|(?:oauth|authorization|device)[_-]?code|oauth[_-]?code|code[_-]?verifier|authorization)\b\s*[""']?\s*[:=]\s*[""']?(?:\\(?![rn])|[^\s""',;}\]]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // FileLog.SanitizeLine masks keyed and bearer secrets but not a bare opaque token.
    private static readonly Regex OpaqueToken = new(
        @"(?<![A-Za-z0-9])[A-Za-z0-9_+./=-]{32,}(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ExportAuditResult Inspect(
        IEnumerable<ExportDocument> documents, ExportAuditOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        options ??= new ExportAuditOptions();

        var findings = new List<ExportAuditFinding>();
        foreach (var document in documents)
        {
            if (document is null)
            {
                continue;
            }

            var name = document.Name ?? string.Empty;
            var content = document.Content ?? string.Empty;
            AuditVins(name, content, findings);
            AuditCoordinates(name, content, options, findings);
            AuditTokens(name, content, findings);
            AuditJsonAllowlist(name, content, options, findings);
        }

        return new ExportAuditResult(findings);
    }

    /// <summary>
    /// The production gate: audits one document and refuses the write on any finding. The thrown
    /// message names rules only, so a blocked export never repeats the value that caused the block.
    /// </summary>
    public static ExportAuditResult InspectOrThrow(
        string documentName,
        string content,
        bool allowPreciseLocation = false,
        string context = "data")
    {
        var result = Inspect(
            [new ExportDocument(documentName, content)],
            new ExportAuditOptions(allowPreciseLocation));
        if (!result.IsClean)
        {
            throw new ExportAuditException(context, result.Findings);
        }

        return result;
    }

    /// <summary>Audits a multi-document bundle before any file or archive is committed.</summary>
    public static ExportAuditResult InspectOrThrow(
        IEnumerable<ExportDocument> documents,
        ExportAuditOptions? options = null,
        string context = "data")
    {
        var result = Inspect(documents, options);
        if (!result.IsClean)
        {
            throw new ExportAuditException(context, result.Findings);
        }

        return result;
    }

    private static void AuditVins(string name, string content, List<ExportAuditFinding> findings)
    {
        var lines = Lines(content);
        for (var index = 0; index < lines.Length; index++)
        {
            if (!string.Equals(DiagnosticRedactor.RedactVins(lines[index]), lines[index], StringComparison.Ordinal))
            {
                findings.Add(new ExportAuditFinding(
                    name, VinRule, $"Line {index + 1} carries a VIN-shaped token outside {DiagnosticRedactor.VinMask}."));
                return;
            }
        }
    }

    private static void AuditCoordinates(
        string name, string content, ExportAuditOptions options, List<ExportAuditFinding> findings)
    {
        if (options.AllowPreciseLocation)
        {
            return;
        }

        var lines = Lines(content);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            foreach (Match match in CoordinateField.Matches(line))
            {
                var field = match.Groups["field"].Value;
                if (string.IsNullOrWhiteSpace(match.Groups["value"].Value))
                {
                    continue;
                }

                findings.Add(new ExportAuditFinding(
                    name, LocationRule, $"Line {index + 1} carries coordinate field '{field}' without location consent."));
                return;
            }

            foreach (Match match in CoordinatePair.Matches(line))
            {
                if (double.TryParse(match.Groups["lat"].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var latitude)
                    && double.TryParse(match.Groups["lon"].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var longitude)
                    && Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180)
                {
                    findings.Add(new ExportAuditFinding(
                        name, LocationRule, $"Line {index + 1} carries a coordinate pair without location consent."));
                    return;
                }
            }
        }
    }

    private static void AuditTokens(string name, string content, List<ExportAuditFinding> findings)
    {
        var lines = Lines(content);
        for (var index = 0; index < lines.Length; index++)
        {
            if (!TryTokenEvidence(lines[index], out var evidence))
            {
                continue;
            }

            var excerpt = DiagnosticRedaction.SingleLine(lines[index]);
            findings.Add(new ExportAuditFinding(name, TokenRule, $"Line {index + 1}: {evidence} {excerpt}"));
            return;
        }
    }

    private static bool TryTokenEvidence(string line, out string evidence)
    {
        evidence = string.Empty;

        // A safe line is a fixed point of the log sanitizer: masking it again changes nothing.
        // Normalize DiagnosticRedaction's own marker first so already-masked lines stay clean.
        var normalized = line.Replace(DiagnosticMarker, RedactedMarker, StringComparison.Ordinal);
        var sanitized = FileLog.SanitizeLine(normalized);
        if (!string.Equals(sanitized, normalized, StringComparison.Ordinal)
            && sanitized.Contains(RedactedMarker, StringComparison.Ordinal))
        {
            evidence = "Keyed secret or bearer token reached the document.";
            return true;
        }

        foreach (Match match in SensitiveAssignment.Matches(normalized))
        {
            var assignment = match.Value;
            if (assignment.Contains(RedactedMarker, StringComparison.Ordinal))
            {
                continue;
            }

            if (DiagnosticRedaction.SingleLine(assignment).Contains(DiagnosticMarker, StringComparison.Ordinal))
            {
                evidence = "Sensitive assignment reached the document.";
                return true;
            }
        }

        if (!line.Contains("://", StringComparison.Ordinal))
        {
            foreach (Match candidate in OpaqueToken.Matches(line))
            {
                // Report rules and separators are decoration, not credentials.
                if (candidate.Value.All(character => character is '=' or '-'))
                {
                    continue;
                }

                evidence = "An unkeyed opaque token reached the document.";
                return true;
            }
        }

        return false;
    }

    private static void AuditJsonAllowlist(
        string name, string content, ExportAuditOptions options, List<ExportAuditFinding> findings)
    {
        if (options.AllowedFields.Count == 0 || !content.TrimStart().StartsWith('{'))
        {
            return;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            var properties = new SortedSet<string>(StringComparer.Ordinal);
            CollectProperties(document.RootElement, properties);
            foreach (var property in properties.Where(property => !options.AllowedFields.Contains(property)))
            {
                findings.Add(new ExportAuditFinding(
                    name, AllowlistRule, $"JSON property '{property}' is outside the allowlist."));
            }
        }
    }

    private static void CollectProperties(JsonElement element, SortedSet<string> properties)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    properties.Add(property.Name);
                    CollectProperties(property.Value, properties);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectProperties(item, properties);
                }

                break;
        }
    }

    private static string[] Lines(string content) =>
        content.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
}
