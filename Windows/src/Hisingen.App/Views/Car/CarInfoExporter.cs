using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Hisingen.Domain;

namespace Hisingen.App.Views.Car;

/// <summary>
/// Plain text and CSV writers for the Car surface. Following the history exporter's pattern, these
/// are pure formatters: no file, clipboard or network access lives here, and a redacted export never
/// contains a VIN-shaped token.
/// </summary>
public static class CarInfoExporter
{
    private static readonly string[] NewLines = ["\r\n", "\n", "\r"];

    /// <summary>
    /// CSV quoting: a separator, quote or newline always puts the cell in quotes. A leading
    /// spreadsheet formula marker is neutralised before quoting, since quoting alone does not
    /// stop Excel from evaluating the cell.
    /// </summary>
    public static string Cell(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var value = text!;
        if (value[0] is '=' or '+' or '-' or '@')
        {
            value = "'" + value;
        }

        if (value.IndexOfAny([',', '"']) < 0 && !ContainsNewLine(value))
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static bool ContainsNewLine(string value)
    {
        foreach (var marker in NewLines)
        {
            if (value.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string Redact(string? text, bool redact) =>
        redact ? DiagnosticRedactor.RedactVins(text ?? string.Empty) : text ?? string.Empty;

    /// <summary>Factory and award passport as a two-column CSV: label, value, source, age.</summary>
    public static string PassportCsv(
        string title,
        IReadOnlyList<CarInfoReading> rows,
        DateTimeOffset now,
        Func<DateTimeOffset, DateTimeOffset, string> age,
        bool redact)
    {
        var builder = new StringBuilder();
        builder.Append(CarPage.Text(
            "Car.Info.ExportHeaders",
            "Section,Reading,Value,Source,Age or reason")).Append('\n');
        builder.Append(Cell(title)).Append(',', 4).Append('\n');
        foreach (var row in rows)
        {
            if (redact && row.IsPrivate)
            {
                continue;
            }

            builder.Append(Cell(title)).Append(',')
                .Append(Cell(Redact(row.Label, redact))).Append(',')
                .Append(Cell(row.HasValue ? Redact(row.ValueText, redact) : string.Empty)).Append(',')
                .Append(Cell(Redact(row.Source, redact))).Append(',')
                .Append(Cell(Redact(row.DetailText(now, age), redact))).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>A readable, shareable copy of every drawn section; private rows are omitted when redacted.</summary>
    public static string VehicleReport(
        string vehicleTitle,
        string vin,
        IReadOnlyList<CarInfoSection> sections,
        DateTimeOffset now,
        Func<DateTimeOffset, DateTimeOffset, string> age,
        bool redact)
    {
        var builder = new StringBuilder();
        builder.Append(Redact(vehicleTitle, redact)).Append('\n');
        builder.Append(CarPage.Text("Car.Info.ExportVin", "VIN: "))
            .Append(DisplayVin(vin, redact)).Append('\n');
        builder.Append(CarPage.Text("Car.Info.ExportGenerated", "Generated: "))
            .Append(now.ToString("u", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append(CarPage.Text("Car.Info.ExportRedaction", "Privacy redaction: "))
            .Append(CarPage.Text(redact ? "Car.Info.On" : "Car.Info.Off", redact ? "on" : "off"))
            .Append('\n');

        foreach (var section in sections)
        {
            builder.Append('\n').Append(section.Group.ToUpperInvariant()).Append(" — ").Append(section.Title).Append('\n');
            foreach (var row in section.Rows)
            {
                if (redact && row.IsPrivate)
                {
                    continue;
                }

                builder.Append("  ").Append(Redact(row.Label, redact)).Append(": ")
                    .Append(Redact(row.ValueText, redact)).Append('\n');
                builder.Append("      ").Append(Redact(row.DetailText(now, age), redact)).Append('\n');
            }
        }

        return builder.ToString();
    }

    /// <summary>Handover pack adds the identity and warranty sections the report already contains.</summary>
    public static string HandoverPack(
        string vehicleTitle,
        string vin,
        IReadOnlyList<CarInfoSection> sections,
        DateTimeOffset now,
        Func<DateTimeOffset, DateTimeOffset, string> age,
        bool redact) =>
        CarPage.Text("Car.Info.ExportHandoverHeading", "HANDOVER PACK") + "\n"
        + VehicleReport(vehicleTitle, vin, sections, now, age, redact);

    /// <summary>Redaction never reveals part of the VIN; a fixed marker is safer than a suffix.</summary>
    public static string DisplayVin(string? vin, bool redact) => redact
        ? CarInfoText.Redacted
        : string.IsNullOrWhiteSpace(vin) ? CarInfoText.NotReported : vin!.Trim();
}
