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

    // The audit's fixed-point check uses FileLog's keyed/bearer mask only, without its
    // bare-token pass: producer documents legitimately carry schema names and URLs that pass
    // would flag. This ≥32 rule is the audit's bare-token authority for producer content.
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

    /// <summary>
    /// The streaming form of <see cref="Inspect"/>. Each element is one rendered line as it will
    /// be written before its '\n' terminator; an element that itself contains '\n' is audited as
    /// the physical lines the joined document would split into, exactly as <see cref="Lines"/>
    /// splits a whole document. The VIN, coordinate and token rules already run per physical
    /// line with no cross-line state, so auditing the same segments in the same order reproduces
    /// the whole-document findings — first finding per rule, assembled VIN, location, token —
    /// without ever holding the document or its line array. The JSON allowlist rule is the one
    /// whole-document check: when an allowlist is supplied the segments are joined once for that
    /// parse (history exports never set one, so their audit stays fully streaming).
    /// </summary>
    public static ExportAuditResult InspectLines(
        string documentName,
        IEnumerable<string> lines,
        ExportAuditOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        options ??= new ExportAuditOptions();
        var name = documentName ?? string.Empty;

        ExportAuditFinding? vinFinding = null;
        ExportAuditFinding? locationFinding = null;
        ExportAuditFinding? tokenFinding = null;
        List<string>? segmentsForAllowlist = options.AllowedFields.Count > 0 ? [] : null;
        var lineNumber = 0;
        var complete = false;
        foreach (var chunk in lines)
        {
            if (complete)
            {
                break;
            }

            var text = chunk ?? string.Empty;
            var start = 0;
            while (!complete)
            {
                var newline = text.IndexOf('\n', start);
                var end = newline < 0 ? text.Length : newline;
                var line = text[start..end].TrimEnd('\r');
                lineNumber++;
                segmentsForAllowlist?.Add(line);
                vinFinding ??= VinFinding(name, line, lineNumber);
                if (!options.AllowPreciseLocation)
                {
                    locationFinding ??= LocationFinding(name, line, lineNumber);
                }

                tokenFinding ??= TokenFinding(name, line, lineNumber);
                // Every applicable rule has reported; the remaining lines cannot change the result.
                complete = segmentsForAllowlist is null
                    && vinFinding is not null && tokenFinding is not null
                    && (options.AllowPreciseLocation || locationFinding is not null);
                if (newline < 0)
                {
                    break;
                }

                start = newline + 1;
            }
        }

        var findings = new List<ExportAuditFinding>();
        if (vinFinding is not null)
        {
            findings.Add(vinFinding);
        }

        if (locationFinding is not null)
        {
            findings.Add(locationFinding);
        }

        if (tokenFinding is not null)
        {
            findings.Add(tokenFinding);
        }

        if (segmentsForAllowlist is not null)
        {
            AuditJsonAllowlist(name, string.Join("\n", segmentsForAllowlist), options, findings);
        }

        return new ExportAuditResult(findings);
    }

    /// <summary>
    /// The streaming production gate: audits rendered lines and refuses on any finding, with the
    /// same rule-only message as <see cref="InspectOrThrow(string, string, bool, string)"/>.
    /// </summary>
    public static ExportAuditResult InspectLinesOrThrow(
        string documentName,
        IEnumerable<string> lines,
        bool allowPreciseLocation = false,
        string context = "data")
    {
        var result = InspectLines(documentName, lines, new ExportAuditOptions(allowPreciseLocation));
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
            if (VinFinding(name, lines[index], index + 1) is { } finding)
            {
                findings.Add(finding);
                return;
            }
        }
    }

    private static ExportAuditFinding? VinFinding(string name, string line, int lineNumber) =>
        string.Equals(DiagnosticRedactor.RedactVins(line), line, StringComparison.Ordinal)
            ? null
            : new ExportAuditFinding(
                name, VinRule, $"Line {lineNumber} carries a VIN-shaped token outside {DiagnosticRedactor.VinMask}.");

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
            if (LocationFinding(name, lines[index], index + 1) is { } finding)
            {
                findings.Add(finding);
                return;
            }
        }
    }

    private static ExportAuditFinding? LocationFinding(string name, string line, int lineNumber)
    {
        foreach (Match match in CoordinateField.Matches(line))
        {
            var field = match.Groups["field"].Value;
            if (string.IsNullOrWhiteSpace(match.Groups["value"].Value))
            {
                continue;
            }

            return new ExportAuditFinding(
                name, LocationRule, $"Line {lineNumber} carries coordinate field '{field}' without location consent.");
        }

        foreach (Match match in CoordinatePair.Matches(line))
        {
            if (double.TryParse(match.Groups["lat"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var latitude)
                && double.TryParse(match.Groups["lon"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var longitude)
                && Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180)
            {
                return new ExportAuditFinding(
                    name, LocationRule, $"Line {lineNumber} carries a coordinate pair without location consent.");
            }
        }

        return null;
    }

    private static void AuditTokens(string name, string content, List<ExportAuditFinding> findings)
    {
        var lines = Lines(content);
        for (var index = 0; index < lines.Length; index++)
        {
            if (TokenFinding(name, lines[index], index + 1) is { } finding)
            {
                findings.Add(finding);
                return;
            }
        }
    }

    private static ExportAuditFinding? TokenFinding(string name, string line, int lineNumber)
    {
        if (!TryTokenEvidence(line, out var evidence))
        {
            return null;
        }

        var excerpt = DiagnosticRedaction.SingleLine(line);
        return new ExportAuditFinding(name, TokenRule, $"Line {lineNumber}: {evidence} {excerpt}");
    }

    private static bool TryTokenEvidence(string line, out string evidence)
    {
        evidence = string.Empty;

        // A safe line is a fixed point of the log sanitizer: masking it again changes nothing.
        // Normalize DiagnosticRedaction's own marker first so already-masked lines stay clean.
        var normalized = line.Replace(DiagnosticMarker, RedactedMarker, StringComparison.Ordinal);
        var sanitized = FileLog.SanitizeLine(normalized, maskBareTokens: false);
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
