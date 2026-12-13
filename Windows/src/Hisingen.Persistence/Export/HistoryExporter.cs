using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hisingen.Persistence.Export;

/// <summary>Formats one export can take.</summary>
public enum HistoryExportFormat
{
    Csv = 0,
    Gpx = 1,
    Json = 2,
    Text = 3,
    TabSeparated = 4
}

/// <summary>Which part of the local history an export covers.</summary>
public enum HistoryExportScope
{
    FullHistory = 0,
    SelectedPeriod = 1
}

/// <summary>An inclusive window applied to rows before any format is written.</summary>
public readonly record struct HistoryExportPeriod(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Contains(DateTimeOffset instant) => instant >= Start && instant <= End;

    /// <summary>
    /// Closed records overlap when any part of their inclusive interval intersects this inclusive
    /// period. A record without an end is treated as a point at its start.
    /// </summary>
    public bool Overlaps(DateTimeOffset startedAt, DateTimeOffset? endedAt) =>
        startedAt <= End && (endedAt ?? startedAt) >= Start;
}

/// <summary>
/// The options that decide what leaves the machine. Precise location is opt-in; the rest of the
/// contract — provenance, measurement labels and the redacted VIN — is always present.
/// </summary>
public sealed record HistoryExportRequest
{
    public HistoryExportRequest(
        HistoryExportScope scope,
        HistoryExportPeriod? period,
        bool includePreciseLocation,
        HistoryExportFormat format,
        bool redactVin = true,
        DateTimeOffset generatedAt = default,
        string vehicleName = "Hisingen")
    {
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown export scope.");
        }

        if (!Enum.IsDefined(format))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown export format.");
        }

        if (scope == HistoryExportScope.SelectedPeriod && period is null)
        {
            throw new ArgumentException("A selected-period export needs a period.", nameof(period));
        }

        if (period is { } range && range.End < range.Start)
        {
            throw new ArgumentException("The period end must not precede its start.", nameof(period));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleName);
        Scope = scope;
        Period = period;
        IncludePreciseLocation = includePreciseLocation;
        Format = format;
        RedactVin = redactVin;
        // A fixed default keeps the document byte-for-byte reproducible; callers may supply a real time.
        GeneratedAt = generatedAt == default ? DateTimeOffset.UnixEpoch : generatedAt;
        VehicleName = vehicleName.Trim();
    }

    public HistoryExportScope Scope { get; }
    public HistoryExportPeriod? Period { get; }
    public bool IncludePreciseLocation { get; }
    public HistoryExportFormat Format { get; }
    public bool RedactVin { get; }
    public DateTimeOffset GeneratedAt { get; }
    public string VehicleName { get; }
}

/// <summary>
/// One row of in-memory history. Coordinates outside their valid range are treated as unknown,
/// the same way a missing vehicle reading is; diagnostics carry a marker so no format emits them.
/// </summary>
public sealed record HistoryExportRow
{
    public HistoryExportRow(
        string id,
        string vin,
        DateTimeOffset startedAt,
        DateTimeOffset? endedAt = null,
        double distanceKm = 0,
        double? averageConsumption = null,
        double? ambientTemperatureCelsius = null,
        double? startLatitude = null,
        double? startLongitude = null,
        double? endLatitude = null,
        double? endLongitude = null,
        string? address = null,
        string provenance = "vehicle",
        bool isEstimate = false,
        bool isDiagnostic = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        ArgumentException.ThrowIfNullOrWhiteSpace(provenance);
        if (endedAt is { } end && end < startedAt)
        {
            throw new ArgumentException("The end time must not precede the start time.", nameof(endedAt));
        }

        Id = id;
        Vin = vin.Trim();
        StartedAt = startedAt;
        EndedAt = endedAt;
        DistanceKm = double.IsFinite(distanceKm) ? distanceKm : 0;
        AverageConsumption = Finite(averageConsumption);
        AmbientTemperatureCelsius = Finite(ambientTemperatureCelsius);
        StartLatitude = Latitude(startLatitude);
        StartLongitude = Longitude(startLongitude);
        EndLatitude = Latitude(endLatitude);
        EndLongitude = Longitude(endLongitude);
        Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        Provenance = provenance.Trim();
        IsEstimate = isEstimate;
        IsDiagnostic = isDiagnostic;
    }

    public string Id { get; }
    public string Vin { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset? EndedAt { get; }
    public double DistanceKm { get; }
    public double? AverageConsumption { get; }
    public double? AmbientTemperatureCelsius { get; }
    public double? StartLatitude { get; }
    public double? StartLongitude { get; }
    public double? EndLatitude { get; }
    public double? EndLongitude { get; }
    public string? Address { get; }
    public string Provenance { get; }
    public bool IsEstimate { get; }
    public bool IsDiagnostic { get; }

    /// <summary>The measurement label carried by every format rather than inferred by the reader.</summary>
    public string Measurement => IsEstimate ? "estimate" : "measured";

    internal static double? Finite(double? value) => value.HasValue && double.IsFinite(value.Value) ? value.Value : null;

    internal static double? Latitude(double? value) => Finite(value) is { } finite && finite is >= -90 and <= 90 ? finite : null;

    internal static double? Longitude(double? value) => Finite(value) is { } finite && finite is >= -180 and <= 180 ? finite : null;
}

/// <summary>One non-trip dataset: the columns and cell text a Log export can write.</summary>
public sealed record HistoryDataset(
    string Title,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public string CsvHeader => string.Join(",", Columns.Select(column => Escape(column, ',')));

    internal static string Escape(string value, char separator)
    {
        if (value.Length == 0)
        {
            return value;
        }

        var quoted = value.IndexOf('"') >= 0 || value.IndexOf(separator) >= 0
            || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0;
        return quoted ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}

/// <summary>
/// Pure formatters for history rows. No file, clipboard or database access: the caller owns what
/// happens to the returned string. Every format applies the same period, diagnostic and location
/// rules, and orders rows newest first with a stable tie-break so repeat calls are identical.
/// </summary>
public sealed class HistoryExporter
{
    private const string JsonSchema = "hisingen-history-export-v1";
    private const int JsonVersion = 1;

    private static readonly string[] Header =
    [
        "Trip ID", "VIN", "Started At", "Ended At", "Duration (min)", "Distance (km)",
        "Average Consumption", "Ambient Temperature (C)", "Source", "Measurement"
    ];

    private static readonly string[] LocationHeader =
        ["Start Latitude", "Start Longitude", "End Latitude", "End Longitude", "Address"];

    public HistoryExporter(HistoryExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Request = request;
    }

    public HistoryExportRequest Request { get; }

    public string Export(IEnumerable<HistoryExportRow> rows)
    {
        var content = Request.Format switch
        {
            HistoryExportFormat.Csv => Csv(rows),
            HistoryExportFormat.Gpx => Gpx(rows),
            HistoryExportFormat.Json => Json(rows),
            HistoryExportFormat.Text => Text(rows),
            HistoryExportFormat.TabSeparated => TabSeparated(rows),
            _ => throw new InvalidOperationException("Unknown export format.")
        };
        return Audited(ExportExtension(), content);
    }

    /// <summary>
    /// Writes a non-trip dataset. GPX cannot describe a table, so it falls back to the printable
    /// text form rather than pretending to be a track file.
    /// </summary>
    public string Export(HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var content = Request.Format switch
        {
            HistoryExportFormat.Csv => DatasetDelimited(dataset, ','),
            HistoryExportFormat.TabSeparated => DatasetDelimited(dataset, '\t'),
            HistoryExportFormat.Json => DatasetJson(dataset),
            _ => DatasetText(dataset)
        };
        return Audited(ExportExtension(), content);
    }

    /// <summary>
    /// Final privacy gate for every formatted document. A raw VIN, an unconsented coordinate or a
    /// token-shaped string blocks the write instead of reaching a file or a share payload.
    /// </summary>
    private string Audited(string extension, string content)
    {
        ExportAudit.InspectOrThrow(
            "history" + extension, content, Request.IncludePreciseLocation, "history");
        return content;
    }

    private string ExportExtension() => Request.Format switch
    {
        HistoryExportFormat.Csv => ".csv",
        HistoryExportFormat.Gpx => ".gpx",
        HistoryExportFormat.Json => ".json",
        HistoryExportFormat.Text => ".txt",
        HistoryExportFormat.TabSeparated => ".tsv",
        _ => ".txt"
    };

    private string DatasetDelimited(HistoryDataset dataset, char separator)
    {
        var builder = new StringBuilder();
        WriteDelimited(new StringBuilderTextWriter(builder), dataset, separator);
        return builder.ToString();
    }

    /// <summary>
    /// Streams one table to a writer line by line. The caller can hand this a file stream, so a
    /// full-history export does not need a second complete copy of the document in memory. This
    /// overload performs no privacy audit; use <see cref="WriteDelimitedAudited(TextWriter, HistoryDataset, char)"/>
    /// when the rows have not already been audited as a whole document.
    /// </summary>
    public void WriteDelimited(TextWriter writer, HistoryDataset dataset, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        foreach (var line in DatasetDelimitedLines(dataset, separator))
        {
            writer.Write(line);
            writer.Write('\n');
        }
    }

    /// <summary>
    /// Audits every rendered dataset line, then streams the same lines to a writer. The audit runs
    /// to completion before the first character is written, so a blocked export leaves the writer
    /// untouched instead of leaving a partial, leaking file behind. Two passes render each line
    /// twice, but only one line is ever held at a time.
    /// </summary>
    public void WriteDelimitedAudited(TextWriter writer, HistoryDataset dataset, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(writer);
        AuditDelimited(dataset, separator);
        WriteDelimited(writer, dataset, separator);
    }

    /// <summary>
    /// Audits every rendered dataset line without writing anything. A caller that opens its
    /// destination file itself (creating or truncating it on open) can run this first, so a
    /// blocked export leaves that file untouched, and then stream with
    /// <see cref="WriteDelimited(TextWriter, HistoryDataset, char)"/>.
    /// </summary>
    public void AuditDelimited(HistoryDataset dataset, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(dataset);
        AuditLines(DatasetDelimitedLines(dataset, separator), separator);
    }

    /// <summary>
    /// Streams trip rows to a writer in the same delimited shape as <see cref="Csv"/>. The rows
    /// are selected and ordered once, then written line by line; no whole document is built.
    /// </summary>
    public void WriteDelimited(TextWriter writer, IEnumerable<HistoryExportRow> rows, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(writer);
        foreach (var line in TripDelimitedLines(SelectOrdered(rows), separator))
        {
            writer.Write(line);
            writer.Write('\n');
        }
    }

    /// <summary>
    /// The audited form of <see cref="WriteDelimited(TextWriter, IEnumerable{HistoryExportRow}, char)"/>:
    /// every rendered line is audited before anything reaches the writer. The selected rows are
    /// materialised once so both passes see the same one-shot-safe sequence.
    /// </summary>
    public void WriteDelimitedAudited(TextWriter writer, IEnumerable<HistoryExportRow> rows, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(writer);
        var selected = Select(rows);
        AuditLines(TripDelimitedLines(selected, separator), separator);
        foreach (var line in TripDelimitedLines(selected, separator))
        {
            writer.Write(line);
            writer.Write('\n');
        }
    }

    /// <summary>
    /// Audits every rendered trip line without writing anything; see
    /// <see cref="AuditDelimited(HistoryDataset, char)"/> for why a caller may want the audit
    /// separated from the write.
    /// </summary>
    public void AuditDelimited(IEnumerable<HistoryExportRow> rows, char separator = ',') =>
        AuditLines(TripDelimitedLines(Select(rows), separator), separator);

    /// <summary>
    /// Streams trip rows to a writer in the format <see cref="Request"/> selects. The audited
    /// form runs the streaming audit to completion before the first character is written, so a
    /// blocked export leaves the writer untouched; the plain form is for a caller that already
    /// ran <see cref="Audit(IEnumerable{HistoryExportRow})"/> before opening its destination.
    /// </summary>
    public void Write(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (Request.Format)
        {
            case HistoryExportFormat.Csv:
                WriteDelimited(writer, rows, ',');
                break;
            case HistoryExportFormat.TabSeparated:
                WriteDelimited(writer, rows, '\t');
                break;
            case HistoryExportFormat.Json:
                WriteJson(writer, rows);
                break;
            case HistoryExportFormat.Text:
                WriteText(writer, rows);
                break;
            case HistoryExportFormat.Gpx:
                WriteGpx(writer, rows);
                break;
            default:
                throw new InvalidOperationException("Unknown export format.");
        }
    }

    /// <summary>The audited form of <see cref="Write(TextWriter, IEnumerable{HistoryExportRow})"/>.</summary>
    public void WriteAudited(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (Request.Format)
        {
            case HistoryExportFormat.Csv:
                WriteDelimitedAudited(writer, rows, ',');
                break;
            case HistoryExportFormat.TabSeparated:
                WriteDelimitedAudited(writer, rows, '\t');
                break;
            case HistoryExportFormat.Json:
                WriteJsonAudited(writer, rows);
                break;
            case HistoryExportFormat.Text:
                WriteTextAudited(writer, rows);
                break;
            case HistoryExportFormat.Gpx:
                WriteGpxAudited(writer, rows);
                break;
            default:
                throw new InvalidOperationException("Unknown export format.");
        }
    }

    /// <summary>
    /// Audits every rendered trip line in the format <see cref="Request"/> selects without
    /// writing anything; see <see cref="AuditDelimited(HistoryDataset, char)"/> for why a caller
    /// may want the audit separated from the write.
    /// </summary>
    public void Audit(IEnumerable<HistoryExportRow> rows)
    {
        switch (Request.Format)
        {
            case HistoryExportFormat.Csv:
                AuditDelimited(rows, ',');
                break;
            case HistoryExportFormat.TabSeparated:
                AuditDelimited(rows, '\t');
                break;
            case HistoryExportFormat.Json:
                AuditJson(rows);
                break;
            case HistoryExportFormat.Text:
                AuditText(rows);
                break;
            case HistoryExportFormat.Gpx:
                AuditGpx(rows);
                break;
            default:
                throw new InvalidOperationException("Unknown export format.");
        }
    }

    /// <summary>Streams trip rows as JSON; see <see cref="WriteJsonAudited(TextWriter, IEnumerable{HistoryExportRow})"/> for the audited form.</summary>
    public void WriteJson(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteLines(writer, TripJsonLines(Select(rows)));
    }

    /// <summary>
    /// Audits every rendered JSON line, then streams the same lines to a writer. The audit runs
    /// to completion before the first character is written, so a blocked export leaves the writer
    /// untouched. The JSON is rendered row by row through the same indented
    /// <see cref="System.Text.Json.Utf8JsonWriter"/> the string form uses, so the bytes match
    /// <see cref="Json(IEnumerable{HistoryExportRow})"/> exactly.
    /// </summary>
    public void WriteJsonAudited(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var selected = Select(rows);
        AuditRenderedLines(TripJsonLines(selected), ".json");
        WriteLines(writer, TripJsonLines(selected));
    }

    /// <summary>Audits every rendered trip JSON line without writing anything.</summary>
    public void AuditJson(IEnumerable<HistoryExportRow> rows) =>
        AuditRenderedLines(TripJsonLines(Select(rows)), ".json");

    /// <summary>Streams trip rows as text; see <see cref="WriteTextAudited(TextWriter, IEnumerable{HistoryExportRow})"/> for the audited form.</summary>
    public void WriteText(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteLines(writer, TripTextLines(Select(rows)));
    }

    /// <summary>The audited form of <see cref="WriteText(TextWriter, IEnumerable{HistoryExportRow})"/>.</summary>
    public void WriteTextAudited(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var selected = Select(rows);
        AuditRenderedLines(TripTextLines(selected), ".txt");
        WriteLines(writer, TripTextLines(selected));
    }

    /// <summary>Audits every rendered trip text line without writing anything.</summary>
    public void AuditText(IEnumerable<HistoryExportRow> rows) =>
        AuditRenderedLines(TripTextLines(Select(rows)), ".txt");

    /// <summary>Streams trip rows as GPX; see <see cref="WriteGpxAudited(TextWriter, IEnumerable{HistoryExportRow})"/> for the audited form.</summary>
    public void WriteGpx(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteLines(writer, GpxLines(Select(rows)));
    }

    /// <summary>The audited form of <see cref="WriteGpx(TextWriter, IEnumerable{HistoryExportRow})"/>.</summary>
    public void WriteGpxAudited(TextWriter writer, IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var selected = Select(rows);
        AuditRenderedLines(GpxLines(selected), ".gpx");
        WriteLines(writer, GpxLines(selected));
    }

    /// <summary>Audits every rendered trip GPX line without writing anything.</summary>
    public void AuditGpx(IEnumerable<HistoryExportRow> rows) =>
        AuditRenderedLines(GpxLines(Select(rows)), ".gpx");

    /// <summary>Streams a dataset in the format <see cref="Request"/> selects; GPX falls back to the text form, as in <see cref="Export(HistoryDataset)"/>.</summary>
    public void Write(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (Request.Format)
        {
            case HistoryExportFormat.Csv:
                WriteDelimited(writer, dataset, ',');
                break;
            case HistoryExportFormat.TabSeparated:
                WriteDelimited(writer, dataset, '\t');
                break;
            case HistoryExportFormat.Json:
                WriteDatasetJson(writer, dataset);
                break;
            default:
                WriteDatasetText(writer, dataset);
                break;
        }
    }

    /// <summary>The audited form of <see cref="Write(TextWriter, HistoryDataset)"/>.</summary>
    public void WriteAudited(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (Request.Format)
        {
            case HistoryExportFormat.Csv:
                WriteDelimitedAudited(writer, dataset, ',');
                break;
            case HistoryExportFormat.TabSeparated:
                WriteDelimitedAudited(writer, dataset, '\t');
                break;
            case HistoryExportFormat.Json:
                WriteDatasetJsonAudited(writer, dataset);
                break;
            default:
                WriteDatasetTextAudited(writer, dataset);
                break;
        }
    }

    /// <summary>Audits every rendered dataset line in the format <see cref="Request"/> selects without writing anything.</summary>
    public void Audit(HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        switch (Request.Format)
        {
            case HistoryExportFormat.Csv:
            case HistoryExportFormat.TabSeparated:
                AuditDelimited(dataset, Request.Format == HistoryExportFormat.TabSeparated ? '\t' : ',');
                break;
            case HistoryExportFormat.Json:
                AuditDatasetJson(dataset);
                break;
            default:
                AuditDatasetText(dataset);
                break;
        }
    }

    /// <summary>Streams a dataset as JSON; see <see cref="WriteDatasetJsonAudited(TextWriter, HistoryDataset)"/> for the audited form.</summary>
    public void WriteDatasetJson(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        WriteLines(writer, DatasetJsonLines(dataset));
    }

    /// <summary>The audited form of <see cref="WriteDatasetJson(TextWriter, HistoryDataset)"/>.</summary>
    public void WriteDatasetJsonAudited(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        AuditDatasetJson(dataset);
        WriteLines(writer, DatasetJsonLines(dataset));
    }

    /// <summary>Audits every rendered dataset JSON line without writing anything.</summary>
    public void AuditDatasetJson(HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        AuditRenderedLines(DatasetJsonLines(dataset), ".json");
    }

    /// <summary>Streams a dataset as text; see <see cref="WriteDatasetTextAudited(TextWriter, HistoryDataset)"/> for the audited form.</summary>
    public void WriteDatasetText(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        WriteLines(writer, DatasetTextLines(dataset));
    }

    /// <summary>The audited form of <see cref="WriteDatasetText(TextWriter, HistoryDataset)"/>.</summary>
    public void WriteDatasetTextAudited(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        AuditDatasetText(dataset);
        WriteLines(writer, DatasetTextLines(dataset));
    }

    /// <summary>Audits every rendered dataset text line without writing anything.</summary>
    public void AuditDatasetText(HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        AuditRenderedLines(DatasetTextLines(dataset), ".txt");
    }

    /// <summary>
    /// Streams a dataset as GPX. GPX cannot describe a table, so this is the printable text
    /// form, exactly as <see cref="Export(HistoryDataset)"/> falls back.
    /// </summary>
    public void WriteDatasetGpx(TextWriter writer, HistoryDataset dataset) =>
        WriteDatasetText(writer, dataset);

    /// <summary>The audited form of <see cref="WriteDatasetGpx(TextWriter, HistoryDataset)"/>.</summary>
    public void WriteDatasetGpxAudited(TextWriter writer, HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        AuditRenderedLines(DatasetTextLines(dataset), ".gpx");
        WriteDatasetText(writer, dataset);
    }

    /// <summary>Audits every rendered dataset GPX (text fallback) line without writing anything.</summary>
    public void AuditDatasetGpx(HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        AuditRenderedLines(DatasetTextLines(dataset), ".gpx");
    }

    private void AuditRenderedLines(IEnumerable<string> lines, string extension) =>
        ExportAudit.InspectLinesOrThrow(
            "history" + extension, lines, Request.IncludePreciseLocation, "history");

    private static void WriteLines(TextWriter writer, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            writer.Write(line);
            writer.Write('\n');
        }
    }

    private void AuditLines(IEnumerable<string> lines, char separator)
    {
        var extension = separator == '\t' ? ".tsv" : ".csv";
        AuditRenderedLines(lines, extension);
    }

    private static IEnumerable<string> DatasetDelimitedLines(HistoryDataset dataset, char separator)
    {
        var builder = new StringBuilder();
        AppendDelimitedCells(builder, dataset.Columns, separator, neutralize: false);
        yield return builder.ToString();
        foreach (var row in dataset.Rows)
        {
            builder.Clear();
            AppendDelimitedCells(builder, row, separator, neutralize: true);
            yield return builder.ToString();
        }
    }

    private static void AppendDelimitedCells(
        StringBuilder builder, IReadOnlyList<string> cells, char separator, bool neutralize)
    {
        for (var index = 0; index < cells.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(separator);
            }

            var cell = cells[index];
            builder.Append(neutralize
                ? HistoryDataset.Escape(Neutralize(cell ?? string.Empty), separator)
                : HistoryDataset.Escape(cell, separator));
        }
    }

    private sealed class StringBuilderTextWriter(StringBuilder builder) : TextWriter
    {
        public override Encoding Encoding => Encoding.Unicode;

        public override void Write(char value) => builder.Append(value);

        public override void Write(string? value)
        {
            if (value is not null)
            {
                builder.Append(value);
            }
        }

        public override void Write(ReadOnlySpan<char> buffer) => builder.Append(buffer);
    }

    private string DatasetJson(HistoryDataset dataset) => JoinLines(DatasetJsonLines(dataset));

    // Renders the dataset JSON through the same Utf8JsonWriter sequence the string form used,
    // flushing after the header and after each row so only one row's segment is ever decoded.
    // A flush never changes the emitted bytes, and the line assembler only re-splits them on
    // the writer's "\n" separators, so joining the yielded lines reproduces the old document.
    private IEnumerable<string> DatasetJsonLines(HistoryDataset dataset)
    {
        using var stream = new MemoryStream();
        var current = new StringBuilder();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" });
        writer.WriteStartObject();
        writer.WriteString("schema", "hisingen-history-dataset-v1");
        writer.WriteNumber("version", 1);
        writer.WriteString("title", dataset.Title);
        writer.WriteString("scope", ScopeValue(Request.Scope));
        writer.WriteString("generatedAt", Timestamp(Request.GeneratedAt));
        if (Request.Period is { } period)
        {
            writer.WriteStartObject("period");
            writer.WriteString("start", Timestamp(period.Start));
            writer.WriteString("end", Timestamp(period.End));
            writer.WriteEndObject();
        }

        writer.WriteStartArray("columns");
        foreach (var column in dataset.Columns)
        {
            writer.WriteStringValue(column);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("rows");
        foreach (var line in FlushJsonLines(writer, stream, current))
        {
            yield return line;
        }

        foreach (var row in dataset.Rows)
        {
            writer.WriteStartArray();
            foreach (var cell in row)
            {
                writer.WriteStringValue(cell ?? string.Empty);
            }

            writer.WriteEndArray();
            foreach (var line in FlushJsonLines(writer, stream, current))
            {
                yield return line;
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        foreach (var line in FlushJsonLines(writer, stream, current))
        {
            yield return line;
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    // Flushes the JSON writer into the reusable segment buffer and returns the physical lines
    // that the segment completed. The writer's default encoder escapes every non-ASCII
    // character, so a segment is ASCII and decodes line by line without holding a partial
    // multi-byte sequence. The final "}" has no trailing newline in the writer output; the
    // caller yields it as the last line and the writer adds the document's final '\n'.
    private static List<string> FlushJsonLines(
        Utf8JsonWriter writer, MemoryStream stream, StringBuilder current)
    {
        writer.Flush();
        var lines = new List<string>();
        if (stream.Length == 0)
        {
            return lines;
        }

        var segment = Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        stream.Position = 0;
        stream.SetLength(0);
        foreach (var character in segment)
        {
            if (character == '\n')
            {
                lines.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(character);
            }
        }

        return lines;
    }

    private static string JoinLines(IEnumerable<string> lines)
    {
        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    private string DatasetText(HistoryDataset dataset) => JoinLines(DatasetTextLines(dataset));

    private IEnumerable<string> DatasetTextLines(HistoryDataset dataset)
    {
        yield return dataset.Title;
        yield return "Scope: " + ScopeLabel(Request.Scope);
        yield return "Vehicle: " + Request.VehicleName;
        if (Request.Period is { } period)
        {
            yield return $"Period: {Timestamp(period.Start)} to {Timestamp(period.End)}";
        }

        yield return $"Rows: {dataset.Rows.Count}";
        yield return JoinedCells(dataset.Columns, " | ");
        foreach (var row in dataset.Rows)
        {
            yield return JoinedCells(row, " | ");
        }
    }

    private static string JoinedCells(IReadOnlyList<string> cells, string separator)
    {
        var builder = new StringBuilder();
        AppendJoined(builder, cells, separator);
        return builder.ToString();
    }

    private static void AppendJoined(StringBuilder builder, IReadOnlyList<string> cells, string separator)
    {
        for (var index = 0; index < cells.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(separator);
            }

            builder.Append(cells[index] ?? string.Empty);
        }
    }

    public string Csv(IEnumerable<HistoryExportRow> rows) => Delimited(SelectOrdered(rows), ',');

    /// <summary>Header and rows separated by tabs, ready for a spreadsheet paste or a .tsv file.</summary>
    public string TabSeparated(IEnumerable<HistoryExportRow> rows) => Delimited(SelectOrdered(rows), '\t');

    public string Json(IEnumerable<HistoryExportRow> rows) => JoinLines(TripJsonLines(Select(rows)));

    // The trip counterpart of DatasetJsonLines: the same Utf8JsonWriter calls in the same
    // order, flushed after the header and after each row so a streamed export never holds
    // more than one row's JSON segment (plus that row's selected copy).
    private IEnumerable<string> TripJsonLines(IReadOnlyList<HistoryExportRow> selected)
    {
        using var stream = new MemoryStream();
        var current = new StringBuilder();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" });
        writer.WriteStartObject();
        writer.WriteString("schema", JsonSchema);
        writer.WriteNumber("version", JsonVersion);
        writer.WriteString("scope", ScopeValue(Request.Scope));
        if (Request.Period is { } period)
        {
            writer.WriteStartObject("period");
            writer.WriteString("start", Timestamp(period.Start));
            writer.WriteString("end", Timestamp(period.End));
            writer.WriteEndObject();
        }

        writer.WriteBoolean("includePreciseLocation", Request.IncludePreciseLocation);
        writer.WriteString("generatedAt", Timestamp(Request.GeneratedAt));
        writer.WriteStartArray("rows");
        foreach (var line in FlushJsonLines(writer, stream, current))
        {
            yield return line;
        }

        foreach (var row in selected)
        {
            writer.WriteStartObject();
            writer.WriteString("id", row.Id);
            writer.WriteString("vin", Redact(row.Vin));
            writer.WriteString("startedAt", Timestamp(row.StartedAt));
            WriteNullableString(writer, "endedAt", row.EndedAt is { } end ? Timestamp(end) : null);
            writer.WriteNumber("distanceKm", row.DistanceKm);
            WriteNullableNumber(writer, "averageConsumption", row.AverageConsumption);
            WriteNullableNumber(writer, "ambientTemperatureCelsius", row.AmbientTemperatureCelsius);
            writer.WriteString("source", row.Provenance);
            writer.WriteString("measurement", row.Measurement);
            if (Request.IncludePreciseLocation)
            {
                WriteNullableNumber(writer, "startLatitude", row.StartLatitude);
                WriteNullableNumber(writer, "startLongitude", row.StartLongitude);
                WriteNullableNumber(writer, "endLatitude", row.EndLatitude);
                WriteNullableNumber(writer, "endLongitude", row.EndLongitude);
                WriteNullableString(writer, "address", row.Address);
            }

            writer.WriteEndObject();
            foreach (var line in FlushJsonLines(writer, stream, current))
            {
                yield return line;
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        foreach (var line in FlushJsonLines(writer, stream, current))
        {
            yield return line;
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    /// <summary>
    /// GPX 1.1. Without location consent there are no tracks at all — never a placeholder point at
    /// zero, zero. Rows without a valid coordinate pair contribute no track.
    /// </summary>
    public string Gpx(IEnumerable<HistoryExportRow> rows) => JoinLines(GpxLines(Select(rows)));

    // The GPX chunks below are the old StringBuilder appends verbatim, including the ones
    // that end mid-line; PhysicalLines reassembles them into physical lines, so joining the
    // lines with '\n' reproduces the old document byte for byte.
    private IEnumerable<string> GpxLines(IReadOnlyList<HistoryExportRow> selected) =>
        PhysicalLines(GpxChunks(selected));

    private IEnumerable<string> GpxChunks(IReadOnlyList<HistoryExportRow> selected)
    {
        var (sources, measurements) = Labels(selected);
        yield return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n";
        yield return "<gpx version=\"1.1\" creator=\"Hisingen\" xmlns=\"http://www.topografix.com/GPX/1/1\">\n";
        yield return "<metadata>\n";
        yield return "<name>" + EscapeXml(Request.VehicleName + " trip tracks") + "</name>\n";
        yield return "<time>" + Timestamp(Request.GeneratedAt) + "</time>\n";
        yield return "<desc>Scope: " + EscapeXml(ScopeLabel(Request.Scope))
            + "; Source: " + EscapeXml(sources) + "; Measurement: "
            + EscapeXml(measurements);
        if (Request.Period is { } period)
        {
            yield return "; Period: " + Timestamp(period.Start) + " to " + Timestamp(period.End);
        }

        yield return "</desc>\n";
        yield return "</metadata>\n";
        if (Request.IncludePreciseLocation)
        {
            foreach (var row in selected)
            {
                var hasStartPoint = row.StartLatitude.HasValue && row.StartLongitude.HasValue;
                var hasEndPoint = row.EndLatitude.HasValue && row.EndLongitude.HasValue;
                if (!hasStartPoint && !hasEndPoint)
                {
                    continue;
                }

                yield return "<trk>\n<name>" + EscapeXml("Trip " + Timestamp(row.StartedAt)) + "</name>\n";
                yield return "<desc>Source: " + EscapeXml(row.Provenance) + "; Measurement: "
                    + EscapeXml(row.Measurement) + "</desc>\n<trkseg>\n";
                if (hasStartPoint)
                {
                    yield return TrackPoint(row.StartLatitude!.Value, row.StartLongitude!.Value, row.StartedAt);
                }

                if (hasEndPoint)
                {
                    yield return TrackPoint(row.EndLatitude!.Value, row.EndLongitude!.Value, row.EndedAt ?? row.StartedAt);
                }

                yield return "</trkseg>\n</trk>\n";
            }
        }

        yield return "</gpx>\n";
    }

    private static IEnumerable<string> PhysicalLines(IEnumerable<string> chunks)
    {
        var current = new StringBuilder();
        foreach (var chunk in chunks)
        {
            foreach (var character in chunk)
            {
                if (character == '\n')
                {
                    yield return current.ToString();
                    current.Clear();
                }
                else
                {
                    current.Append(character);
                }
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    /// <summary>A monospaced, printable summary whose labels are stable across locales.</summary>
    public string Text(IEnumerable<HistoryExportRow> rows) => JoinLines(TripTextLines(Select(rows)));

    private IEnumerable<string> TripTextLines(IReadOnlyList<HistoryExportRow> selected)
    {
        var (sources, measurements) = Labels(selected);
        yield return "Hisingen history export";
        yield return "Scope: " + ScopeLabel(Request.Scope);
        yield return "Vehicle: " + Request.VehicleName;
        if (Request.Period is { } period)
        {
            yield return $"Period: {Timestamp(period.Start)} to {Timestamp(period.End)}";
        }

        yield return "Source: " + sources;
        yield return "Measurement: " + measurements;
        yield return $"Rows: {selected.Count}";
        foreach (var row in selected)
        {
            yield return $"{Timestamp(row.StartedAt)} | {Redact(row.Vin)} | {Fixed(row.DistanceKm, 2)} km | "
                + $"{row.Provenance} | {row.Measurement}";
            if (Request.IncludePreciseLocation)
            {
                yield return $"  Coordinates: {Coordinate(row.StartLatitude)}, {Coordinate(row.StartLongitude)} -> "
                    + $"{Coordinate(row.EndLatitude)}, {Coordinate(row.EndLongitude)}"
                    + (row.Address is null ? string.Empty : "; Address: " + row.Address);
            }
        }
    }

    // The materialised selection is kept only for the formats that walk the rows more than once
    // (labels plus count plus rows). Single-pass formats enumerate SelectOrdered directly and
    // never pay for the extra array copy.
    private IReadOnlyList<HistoryExportRow> Select(IEnumerable<HistoryExportRow> rows) =>
        SelectOrdered(rows).ToArray();

    private IEnumerable<HistoryExportRow> SelectOrdered(IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows
            .Where(row => !row.IsDiagnostic
                && (Request.Period is null || Request.Period.Value.Overlaps(row.StartedAt, row.EndedAt)))
            .OrderByDescending(row => row.StartedAt)
            .ThenBy(row => row.Id, StringComparer.Ordinal);
    }

    private string Delimited(IEnumerable<HistoryExportRow> rows, char separator)
    {
        var builder = new StringBuilder();
        foreach (var line in TripDelimitedLines(rows, separator))
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    private IEnumerable<string> TripDelimitedLines(IEnumerable<HistoryExportRow> rows, char separator)
    {
        var builder = new StringBuilder();
        AppendTripHeader(builder, separator);
        yield return builder.ToString();
        foreach (var row in rows)
        {
            builder.Clear();
            AppendTripRow(builder, row, separator);
            yield return builder.ToString();
        }
    }

    private void AppendTripHeader(StringBuilder builder, char separator)
    {
        var first = true;
        foreach (var column in Header)
        {
            AppendDelimitedText(builder, separator, ref first, Escape(column, separator));
        }

        if (Request.Period is not null)
        {
            AppendDelimitedText(builder, separator, ref first, Escape("Selected Period Start", separator));
            AppendDelimitedText(builder, separator, ref first, Escape("Selected Period End", separator));
        }

        if (Request.IncludePreciseLocation)
        {
            foreach (var column in LocationHeader)
            {
                AppendDelimitedText(builder, separator, ref first, Escape(column, separator));
            }
        }
    }

    private void AppendTripRow(StringBuilder builder, HistoryExportRow row, char separator)
    {
        var first = true;
        AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(row.Id), separator));
        AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Redact(row.Vin)), separator));
        AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Timestamp(row.StartedAt)), separator));
        AppendDelimitedText(builder, separator, ref first,
            Escape(Neutralize(row.EndedAt is { } end ? Timestamp(end) : string.Empty), separator));
        AppendDelimitedText(builder, separator, ref first,
            Escape(Neutralize(Fixed(row.EndedAt is { } finish ? (finish - row.StartedAt).TotalMinutes : 0, 1)), separator));
        AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Fixed(row.DistanceKm, 2)), separator));
        AppendDelimitedText(builder, separator, ref first,
            Escape(Neutralize(row.AverageConsumption is { } average ? Fixed(average, 2) : string.Empty), separator));
        AppendDelimitedText(builder, separator, ref first,
            Escape(Neutralize(row.AmbientTemperatureCelsius is { } temperature ? Fixed(temperature, 1) : string.Empty), separator));
        AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(row.Provenance), separator));
        AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(row.Measurement), separator));
        if (Request.Period is { } period)
        {
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Timestamp(period.Start)), separator));
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Timestamp(period.End)), separator));
        }

        if (Request.IncludePreciseLocation)
        {
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Coordinate(row.StartLatitude)), separator));
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Coordinate(row.StartLongitude)), separator));
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Coordinate(row.EndLatitude)), separator));
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(Coordinate(row.EndLongitude)), separator));
            AppendDelimitedText(builder, separator, ref first, Escape(Neutralize(row.Address ?? string.Empty), separator));
        }
    }

    private static void AppendDelimitedText(
        StringBuilder builder, char separator, ref bool first, string text)
    {
        if (!first)
        {
            builder.Append(separator);
        }

        builder.Append(text);
        first = false;
    }

    private string Redact(string vin)
    {
        if (!Request.RedactVin || vin.Length <= 4)
        {
            return vin;
        }

        return new string('•', vin.Length - 4) + vin[^4..];
    }

    /// <summary>
    /// Stops a spreadsheet from running a cell as a formula. A leading = + - @ tab or CR gets a single
    /// quote, except for plain signed numbers such as a negative temperature, which stay numeric.
    /// </summary>
    private static string Neutralize(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        var first = value[0];
        if (first is not ('=' or '+' or '-' or '@' or '\t' or '\r'))
        {
            return value;
        }

        if (first is '+' or '-'
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return value;
        }

        return "'" + value;
    }

    private static string Escape(string value, char separator)
    {
        if (value.Length == 0)
        {
            return value;
        }

        var quoted = value.IndexOf('"') >= 0 || value.IndexOf(separator) >= 0
            || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0;
        return quoted ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static string EscapeXml(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("'", "&apos;", StringComparison.Ordinal);

    private static string TrackPoint(double latitude, double longitude, DateTimeOffset time) =>
        "<trkpt lat=\"" + Fixed(latitude, 7) + "\" lon=\""
        + Fixed(longitude, 7) + "\"><time>" + Timestamp(time) + "</time></trkpt>\n";

    private static (string Sources, string Measurements) Labels(IReadOnlyList<HistoryExportRow> rows)
    {
        if (rows.Count == 0)
        {
            return ("none", "none");
        }

        var sources = rows.Select(row => row.Provenance).Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal);
        var measurements = rows.Select(row => row.Measurement).Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal);
        return (string.Join('|', sources), string.Join('|', measurements));
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumber(name, value.Value);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static string ScopeValue(HistoryExportScope scope) => scope switch
    {
        HistoryExportScope.FullHistory => "fullHistory",
        HistoryExportScope.SelectedPeriod => "selectedPeriod",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown export scope.")
    };

    private static string ScopeLabel(HistoryExportScope scope) => scope switch
    {
        HistoryExportScope.FullHistory => "Full history",
        HistoryExportScope.SelectedPeriod => "Selected period",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown export scope.")
    };

    private static string Timestamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static string Coordinate(double? value) =>
        value is { } number ? number.ToString("R", CultureInfo.InvariantCulture) : string.Empty;

    private static string Fixed(double value, int decimals) =>
        value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
