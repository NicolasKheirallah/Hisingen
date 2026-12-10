using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Hisingen.Domain;

using Hisingen.App.Platform;
namespace Hisingen.App.Views.Car;

/// <summary>
/// The plain values the macOS-style report summary is built from. Every field is supplied by the
/// host; a missing value omits its row and is never replaced by a zero.
/// </summary>
public sealed record CarReportContext(
    string? ModelName,
    string? ModelYear,
    string? RegistrationNumber,
    string? InternalVehicleIdentifier,
    string? PowertrainName,
    FormatPolicy Format,
    DateTimeOffset DataTimestamp,
    string? Source = null,
    string? DataAge = null,
    string? ChargingStateName = null,
    int? ChargeTargetPercent = null,
    double? OdometerKm = null,
    double? BatteryPercent = null,
    double? RangeKm = null,
    string? ExteriorPaint = null,
    string? Upholstery = null,
    string? BuildWeek = null,
    string? FactorySpecificationCode = null,
    string? Market = null,
    string? SoftwareVersion = null,
    int? ServiceDueDays = null,
    DateTimeOffset? InServiceDate = null,
    DateTimeOffset? FactoryWarrantyUntil = null,
    BatteryHealthEstimate? BatteryHealth = null,
    string? ParkingAddress = null,
    double? Latitude = null,
    double? Longitude = null);

/// <summary>Window-sticker values for the factory passport CSV.</summary>
public sealed record CarPassportInput(
    string Vin,
    DateTimeOffset ExportedAt,
    bool Redact,
    string? ModelName = null,
    string? ModelYear = null,
    string? Nickname = null,
    string? RegistrationNumber = null,
    string? InternalVehicleIdentifier = null,
    string? FactorySpecificationCode = null,
    string? BuildWeek = null,
    DateTimeOffset? BuildDate = null,
    string? Market = null,
    string? ExteriorColour = null,
    string? Upholstery = null,
    string? DriveType = null,
    double? EnginePowerKw = null,
    string? Gearbox = null,
    double? GrossWeightKg = null,
    string? FuelType = null,
    string? BatterySerial = null,
    string? SoftwareVersion = null,
    IReadOnlyList<string>? ContentCodes = null,
    IReadOnlyList<CarHandoverField>? Equipment = null,
    string Source = "GetMyCars");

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

    /// <summary>
    /// The factory passport as a window-sticker CSV. It carries the equipment list, its source,
    /// the battery serial and the exact export time; identifiers follow the caller's redaction gate.
    /// </summary>
    public static string PassportCsv(CarPassportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var rows = new List<(string Field, string Value, string Source)>
        {
            ("Model", Join(input.ModelName, input.ModelYear), AppStrings.Get("CarExport.FactoryBuild", AppStrings.Get("Parity.FactoryBuild", "Factory build"))),
            (AppStrings.Get("CarExport.Nickname", "Nickname"), input.Nickname ?? string.Empty, AppStrings.Get("CarExport.Reader", "Reader")),
            ("VIN", input.Redact ? string.Empty : input.Vin, AppStrings.Get("CarExport.FactoryBuild", AppStrings.Get("Parity.FactoryBuild", "Factory build"))),
            (AppStrings.Get("CarExport.RegistrationNo", "Registration No"), input.Redact ? string.Empty : input.RegistrationNumber ?? string.Empty,
                AppStrings.Get("CarExport.FactoryBuild", AppStrings.Get("Parity.FactoryBuild", "Factory build"))),
            (AppStrings.Get("CarExport.InternalVehicleId", "Internal Vehicle ID"),
                input.Redact ? string.Empty : input.InternalVehicleIdentifier ?? string.Empty,
                AppStrings.Get("CarExport.FactoryBuild", AppStrings.Get("Parity.FactoryBuild", "Factory build"))),
            (AppStrings.Get("CarExport.FactorySpecPno34", "Factory Spec (PNO34)"), input.FactorySpecificationCode ?? string.Empty, AppStrings.Get("CarExport.FactoryBuild", AppStrings.Get("Parity.FactoryBuild", "Factory build"))),
            (AppStrings.Get("CarExport.FactoryBuildWeek", "Factory Build Week"), input.BuildWeek ?? string.Empty, AppStrings.Get("CarExport.FactoryBuild", AppStrings.Get("Parity.FactoryBuild", "Factory build"))),
            (AppStrings.Get("CarExport.FactoryBuildDate", "Factory Build Date"),
                input.BuildDate?.ToString("d", CultureInfo.CurrentCulture) ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            ("Market", input.Market ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.ExteriorPaint", "Exterior Paint"), input.ExteriorColour ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            ("Upholstery", input.Upholstery ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.DriveType", "Drive Type"), input.DriveType ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.EnginePower", "Engine Power"),
                input.EnginePowerKw is { } power
                    ? power.ToString("0.#", CultureInfo.CurrentCulture) + " kW" : string.Empty,
                AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.Transmission", "Transmission"), input.Gearbox ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.GrossWeight", "Gross Weight"),
                input.GrossWeightKg is { } weight
                    ? weight.ToString("N0", CultureInfo.CurrentCulture) + " kg" : string.Empty,
                AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.FuelType", "Fuel Type"), input.FuelType ?? string.Empty, AppStrings.Get("Parity.FactoryBuild", "Factory build")),
            (AppStrings.Get("CarExport.BatteryPackSerial", "Battery Pack Serial"), input.BatterySerial ?? string.Empty, "GetMyCars"),
            (AppStrings.Get("CarExport.InstalledSoftware", "Installed Software"), input.SoftwareVersion ?? string.Empty, "GetMyCars"),
            (AppStrings.Get("CarExport.FactoryContentCodes", "Factory Content Codes"), input.ContentCodes is { Count: > 0 } codes
                ? string.Join(" · ", codes) : string.Empty, "GetMyCars")
        };
        foreach (var detail in input.Equipment ?? [])
        {
            rows.Add((detail.Title, detail.Value, detail.Source ?? "GetMyCars"));
        }

        var builder = new StringBuilder();
        builder.Append(CarPage.Text("Car.Info.PassportHeaders", "Field,Value,Source")).Append('\n');
        foreach (var (field, value, source) in rows)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            builder.Append(Cell(Redact(field, input.Redact))).Append(',')
                .Append(Cell(Redact(value, input.Redact))).Append(',')
                .Append(Cell(Redact(source, input.Redact))).Append('\n');
        }

        builder.Append(CarPage.Text("Car.Info.PassportExported", "Exported")).Append(',')
            .Append(Cell(input.ExportedAt.ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture))).Append(',')
            .Append(Cell(input.Source)).Append('\n');
        return builder.ToString();
    }

    private static string Join(string? first, string? second) =>
        string.Join(" ", new[] { first, second }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>
    /// A readable, shareable copy of every drawn section; private rows are omitted when redacted.
    /// A supplied context adds the macOS summary rows and the estimate disclaimer above them.
    /// </summary>
    public static string VehicleReport(
        string vehicleTitle,
        string vin,
        IReadOnlyList<CarInfoSection> sections,
        DateTimeOffset now,
        Func<DateTimeOffset, DateTimeOffset, string> age,
        bool redact,
        CarReportContext? context = null)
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

        if (context is not null)
        {
            AppendSummary(builder, context, redact);
        }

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

        builder.Append('\n').Append(CarPage.Text(
            "Car.Info.ReportDisclaimer",
            "Generated by Hisingen. Calculated values are estimates, not vehicle telemetry.")).Append('\n');
        return builder.ToString();
    }

    /// <summary>The macOS report summary: data source, identity, architecture, energy, service and SoH.</summary>
    private static void AppendSummary(
        StringBuilder builder, CarReportContext context, bool redact)
    {
        void Row(string key, string fallback, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                builder.Append(CarPage.Text(key, fallback)).Append(": ").Append(Redact(value, redact)).Append('\n');
            }
        }

        builder.Append('\n');
        Row("Car.Info.ReportDataFrom", "Data From",
            context.Source is null ? context.DataAge : $"{context.Source} · {context.DataAge}");
        Row("Car.Info.ReportModel", "Model",
            string.Join(" ", new[] { context.ModelName, context.ModelYear }
                .Where(part => !string.IsNullOrWhiteSpace(part))));
        if (!redact)
        {
            Row("Car.Info.ReportRegistration", "Registration", context.RegistrationNumber);
        }

        Row("Car.Info.ReportVehicleId", "Vehicle ID", context.InternalVehicleIdentifier);
        Row("Car.Info.ReportArchitecture", "Architecture", context.PowertrainName);
        Row("Car.Info.ReportOdometer", "Odometer",
            context.OdometerKm is { } odometer
                ? context.Format.FormatDistance(odometer, decimals: 0) : null);
        Row("Car.Info.ReportBattery", "Battery",
            context.BatteryPercent is { } battery
                ? battery.ToString("0.#", CultureInfo.CurrentCulture) + " %" : null);
        Row("Car.Info.ReportRange", "Range",
            context.RangeKm is { } range ? context.Format.FormatDistance(range, decimals: 0) : null);
        if (context.ChargingStateName is { } charging)
        {
            Row("Car.Info.ReportCharging", "Charging", charging);
            Row("Car.Info.ReportChargeTarget", "Charge Target",
                context.ChargeTargetPercent is { } target
                    ? target.ToString(CultureInfo.CurrentCulture) + " %" : null);
        }

        Row("Car.Info.ReportExterior", "Exterior Paint", context.ExteriorPaint);
        Row("Car.Info.ReportInterior", "Interior Trim", context.Upholstery);
        Row("Car.Info.ReportBuildWeek", "Factory Build Week", context.BuildWeek);
        Row("Car.Info.ReportFactorySpec", "Factory Spec (PNO34)", context.FactorySpecificationCode);
        Row("Car.Info.ReportMarket", "Market Delivery", context.Market);
        Row("Car.Info.ReportSoftware", "Backend-Reported Software", context.SoftwareVersion);
        Row("Car.Info.ReportServiceDue", "Service Due",
            context.ServiceDueDays is { } days
                ? CarPage.Text("Car.Info.ServiceIn", "in {0}", days.ToString(CultureInfo.CurrentCulture))
                : null);
        Row("Car.Info.ReportInService", "In-Service Date",
            context.InServiceDate?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
        Row("Car.Info.ReportWarranty", "Manufacturer Warranty",
            context.FactoryWarrantyUntil?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));

        if (context.BatteryHealth is { } estimate)
        {
            builder.Append('\n');
            Row("Car.Info.ReportSoh", "Calculated SoH",
                estimate.StateOfHealthPercent.ToString("0.#", CultureInfo.CurrentCulture) + " %");
            Row("Car.Info.ReportMethod", "Calculation Method", estimate.Method);
            Row("Car.Info.ReportLastCalculation", "Last 100% calculation",
                estimate.RecordedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
            Row("Car.Info.ReportDegradation", "Calculated Degradation",
                estimate.DegradationPercent.ToString("0.#", CultureInfo.CurrentCulture) + " %");
        }

        if (!redact)
        {
            builder.Append('\n');
            Row("Car.Info.ReportParking", "Parking Address", context.ParkingAddress);
            if (context.Latitude is { } latitude && context.Longitude is { } longitude)
            {
                Row("Car.Info.ReportCoordinates", "Coordinates", string.Format(
                    CultureInfo.InvariantCulture, "{0:0.00000}, {1:0.00000}", latitude, longitude));
            }
        }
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
