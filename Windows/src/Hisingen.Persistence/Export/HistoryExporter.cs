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
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        WriteDelimited(writer, dataset, separator);
        return writer.ToString();
    }

    /// <summary>
    /// Streams one table to a writer row by row. The caller can hand this a file stream, so a
    /// full-history export does not need a second complete copy of the document in memory.
    /// </summary>
    public void WriteDelimited(TextWriter writer, HistoryDataset dataset, char separator = ',')
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(dataset);
        writer.Write(string.Join(separator,
            dataset.Columns.Select(column => HistoryDataset.Escape(column, separator))));
        writer.Write('\n');
        foreach (var row in dataset.Rows)
        {
            writer.Write(string.Join(separator, row.Select(cell =>
                HistoryDataset.Escape(Neutralize(cell ?? string.Empty), separator))));
            writer.Write('\n');
        }
    }

    private string DatasetJson(HistoryDataset dataset)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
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
            foreach (var row in dataset.Rows)
            {
                writer.WriteStartArray();
                foreach (var cell in row)
                {
                    writer.WriteStringValue(cell ?? string.Empty);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private string DatasetText(HistoryDataset dataset)
    {
        var lines = new List<string>
        {
            dataset.Title,
            "Scope: " + ScopeLabel(Request.Scope),
            "Vehicle: " + Request.VehicleName,
            $"Rows: {dataset.Rows.Count}",
            string.Join(" | ", dataset.Columns)
        };
        if (Request.Period is { } period)
        {
            lines.Insert(3, $"Period: {Timestamp(period.Start)} to {Timestamp(period.End)}");
        }

        lines.AddRange(dataset.Rows.Select(row => string.Join(" | ", row.Select(cell => cell ?? string.Empty))));
        return string.Join('\n', lines) + "\n";
    }

    public string Csv(IEnumerable<HistoryExportRow> rows) => Delimited(Select(rows), ',');

    /// <summary>Header and rows separated by tabs, ready for a spreadsheet paste or a .tsv file.</summary>
    public string TabSeparated(IEnumerable<HistoryExportRow> rows) => Delimited(Select(rows), '\t');

    public string Json(IEnumerable<HistoryExportRow> rows)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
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
            foreach (var row in Select(rows))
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
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>
    /// GPX 1.1. Without location consent there are no tracks at all — never a placeholder point at
    /// zero, zero. Rows without a valid coordinate pair contribute no track.
    /// </summary>
    public string Gpx(IEnumerable<HistoryExportRow> rows)
    {
        var selected = Select(rows);
        var (sources, measurements) = Labels(selected);
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        xml.Append("<gpx version=\"1.1\" creator=\"Hisingen\" xmlns=\"http://www.topografix.com/GPX/1/1\">\n");
        xml.Append("<metadata>\n");
        xml.Append("<name>").Append(EscapeXml(Request.VehicleName + " trip tracks")).Append("</name>\n");
        xml.Append("<time>").Append(Timestamp(Request.GeneratedAt)).Append("</time>\n");
        xml.Append("<desc>Scope: ").Append(EscapeXml(ScopeLabel(Request.Scope)))
            .Append("; Source: ").Append(EscapeXml(sources)).Append("; Measurement: ")
            .Append(EscapeXml(measurements));
        if (Request.Period is { } period)
        {
            xml.Append("; Period: ").Append(Timestamp(period.Start)).Append(" to ")
                .Append(Timestamp(period.End));
        }

        xml.Append("</desc>\n");
        xml.Append("</metadata>\n");
        if (Request.IncludePreciseLocation)
        {
            foreach (var row in selected)
            {
                var points = TrackPoints(row);
                if (points.Count == 0)
                {
                    continue;
                }

                xml.Append("<trk>\n<name>").Append(EscapeXml("Trip " + Timestamp(row.StartedAt))).Append("</name>\n");
                xml.Append("<desc>Source: ").Append(EscapeXml(row.Provenance)).Append("; Measurement: ")
                    .Append(EscapeXml(row.Measurement)).Append("</desc>\n<trkseg>\n");
                foreach (var (latitude, longitude, time) in points)
                {
                    xml.Append("<trkpt lat=\"").Append(Fixed(latitude, 7)).Append("\" lon=\"")
                        .Append(Fixed(longitude, 7)).Append("\"><time>").Append(Timestamp(time))
                        .Append("</time></trkpt>\n");
                }

                xml.Append("</trkseg>\n</trk>\n");
            }
        }

        return xml.Append("</gpx>\n").ToString();
    }

    /// <summary>A monospaced, printable summary whose labels are stable across locales.</summary>
    public string Text(IEnumerable<HistoryExportRow> rows)
    {
        var selected = Select(rows);
        var (sources, measurements) = Labels(selected);
        var lines = new List<string>
        {
            "Hisingen history export",
            "Scope: " + ScopeLabel(Request.Scope),
            "Vehicle: " + Request.VehicleName,
            "Source: " + sources,
            "Measurement: " + measurements,
            $"Rows: {selected.Count}"
        };
        if (Request.Period is { } period)
        {
            lines.Insert(3, $"Period: {Timestamp(period.Start)} to {Timestamp(period.End)}");
        }

        foreach (var row in selected)
        {
            lines.Add($"{Timestamp(row.StartedAt)} | {Redact(row.Vin)} | {Fixed(row.DistanceKm, 2)} km | "
                + $"{row.Provenance} | {row.Measurement}");
            if (Request.IncludePreciseLocation)
            {
                lines.Add($"  Coordinates: {Coordinate(row.StartLatitude)}, {Coordinate(row.StartLongitude)} -> "
                    + $"{Coordinate(row.EndLatitude)}, {Coordinate(row.EndLongitude)}"
                    + (row.Address is null ? string.Empty : "; Address: " + row.Address));
            }
        }

        return string.Join('\n', lines) + "\n";
    }

    private IReadOnlyList<HistoryExportRow> Select(IEnumerable<HistoryExportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows
            .Where(row => !row.IsDiagnostic
                && (Request.Period is null || Request.Period.Value.Overlaps(row.StartedAt, row.EndedAt)))
            .OrderByDescending(row => row.StartedAt)
            .ThenBy(row => row.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private string Delimited(IReadOnlyList<HistoryExportRow> rows, char separator)
    {
        var columns = Header.AsEnumerable();
        if (Request.Period is not null)
        {
            columns = columns.Concat(["Selected Period Start", "Selected Period End"]);
        }

        if (Request.IncludePreciseLocation)
        {
            columns = columns.Concat(LocationHeader);
        }

        var renderedColumns = columns.ToArray();
        var lines = new List<string>
        {
            string.Join(separator, renderedColumns.Select(column => Escape(column, separator)))
        };
        foreach (var row in rows)
        {
            var cells = new List<string>
            {
                row.Id,
                Redact(row.Vin),
                Timestamp(row.StartedAt),
                row.EndedAt is { } end ? Timestamp(end) : string.Empty,
                Fixed(row.EndedAt is { } finish ? (finish - row.StartedAt).TotalMinutes : 0, 1),
                Fixed(row.DistanceKm, 2),
                row.AverageConsumption is { } average ? Fixed(average, 2) : string.Empty,
                row.AmbientTemperatureCelsius is { } temperature ? Fixed(temperature, 1) : string.Empty,
                row.Provenance,
                row.Measurement
            };
            if (Request.Period is { } period)
            {
                cells.Add(Timestamp(period.Start));
                cells.Add(Timestamp(period.End));
            }

            if (Request.IncludePreciseLocation)
            {
                cells.Add(Coordinate(row.StartLatitude));
                cells.Add(Coordinate(row.StartLongitude));
                cells.Add(Coordinate(row.EndLatitude));
                cells.Add(Coordinate(row.EndLongitude));
                cells.Add(row.Address ?? string.Empty);
            }

            lines.Add(string.Join(separator, cells.Select(cell => Escape(Neutralize(cell), separator))));
        }

        return string.Join('\n', lines) + "\n";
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

    private static List<(double Latitude, double Longitude, DateTimeOffset Time)> TrackPoints(HistoryExportRow row)
    {
        var points = new List<(double, double, DateTimeOffset)>(2);
        if (row.StartLatitude is { } startLat && row.StartLongitude is { } startLon)
        {
            points.Add((startLat, startLon, row.StartedAt));
        }

        if (row.EndLatitude is { } endLat && row.EndLongitude is { } endLon)
        {
            points.Add((endLat, endLon, row.EndedAt ?? row.StartedAt));
        }

        return points;
    }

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
