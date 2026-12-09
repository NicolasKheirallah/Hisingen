using System.Globalization;
using System.Text;
using Hisingen.Domain.Trips;

namespace Hisingen.Domain;

/// <summary>One factory-passport row supplied by the caller; the builder never invents a value.</summary>
public sealed record CarHandoverField(string Title, string Value);

/// <summary>The session fields the handover CSVs carry. Location history is deliberately absent.</summary>
public sealed record CarHandoverSession(
    string Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double EnergyKwh,
    double? PeakPowerKw = null,
    double? StartSoc = null,
    double? EndSoc = null,
    double? Cost = null,
    string? CurrencySymbol = null);

/// <summary>
/// The plain values a handover pack is written from. The caller decides whether identifiers may
/// leave the machine; this builder is the only place that decision turns into bytes.
/// </summary>
public sealed record CarHandoverInput(
    string? ModelName,
    string? ModelYear,
    string Vin,
    bool IncludesIdentifiers,
    FormatPolicy Format,
    DateTimeOffset GeneratedAt,
    string? RegistrationNumber = null,
    string? InternalVehicleIdentifier = null,
    string? FactorySpecificationCode = null,
    string? BuildWeek = null,
    string? Market = null,
    string? ExteriorColour = null,
    string? Upholstery = null,
    double? OdometerKm = null,
    BatteryHealthEstimate? BatteryHealth = null,
    Service? Service = null,
    Warranty? Warranty = null,
    IReadOnlyList<CarHandoverSession>? Sessions = null,
    IReadOnlyList<DetectedTrip>? Trips = null,
    IReadOnlyList<CarHandoverField>? Passport = null,
    string? ReportText = null,
    DateTimeOffset? LastReadingAt = null);

public sealed record CarHandoverFile(string Name, string Contents);

public sealed record CarHandoverPack(string FolderName, IReadOnlyList<CarHandoverFile> Files);

/// <summary>
/// Builds the folder a seller hands to a buyer: a readable summary, the recorded charging sessions
/// and trips, a factory passport when one was reported, and the plain vehicle report. Trip
/// coordinates and charging location names never enter the pack.
/// </summary>
public static class CarHandoverPackBuilder
{
    public const string SummaryFileName = "summary.html";
    public const string SessionsFileName = "charging-sessions.csv";
    public const string TripsFileName = "trips.csv";
    public const string PassportFileName = "factory-passport.csv";
    public const string ReportFileName = "vehicle-report.txt";

    public static CarHandoverPack Build(CarHandoverInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Format is null)
        {
            throw new ArgumentException("A format policy is required.", nameof(input));
        }

        var files = new List<CarHandoverFile>
        {
            new(SummaryFileName, Summary(input)),
            new(SessionsFileName, SessionsCsv(input)),
            new(TripsFileName, TripsCsv(input))
        };
        if (PassportCsv(input) is { } passport)
        {
            files.Add(new(PassportFileName, passport));
        }

        if (!string.IsNullOrWhiteSpace(input.ReportText))
        {
            files.Add(new(ReportFileName, input.ReportText));
        }

        return new CarHandoverPack(FolderName(input.ModelName, input.GeneratedAt), files);
    }

    /// <summary>`Hisingen Handover &lt;model&gt; &lt;yyyy-mm-dd&gt;`; never carries a VIN.</summary>
    public static string FolderName(string? model, DateTimeOffset generatedAt)
    {
        var trimmed = model?.Trim() ?? string.Empty;
        var modelPart = trimmed.Length == 0
            ? "Vehicle"
            : trimmed.Replace('/', ' ').Replace('\\', ' ').Replace(':', ' ');
        return $"Hisingen Handover {modelPart} {generatedAt.ToLocalTime():yyyy-MM-dd}";
    }

    private static string Summary(CarHandoverInput input)
    {
        var model = string.Join(" ", new[] { input.ModelName, input.ModelYear }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        var vehicle = new List<string>();
        if (model.Length > 0)
        {
            vehicle.Add(Row("Model", model));
        }

        if (input.IncludesIdentifiers)
        {
            vehicle.Add(Row("VIN", input.Vin));
            vehicle.Add(Row("Registration", input.RegistrationNumber));
            vehicle.Add(Row("Vehicle ID", input.InternalVehicleIdentifier));
        }

        vehicle.Add(Row("Factory spec (PNO34)", input.FactorySpecificationCode));
        vehicle.Add(Row("Factory build week", input.BuildWeek));
        vehicle.Add(Row("Exterior paint", input.ExteriorColour));
        vehicle.Add(Row("Interior trim", input.Upholstery));
        vehicle.Add(Row("Market delivery", input.Market));

        var identifierNote = input.IncludesIdentifiers
            ? "This pack includes the VIN and registration. Keep the folder private."
            : "The VIN, registration and vehicle ID are left out of this pack.";

        var sections = new List<string>
        {
            Section("Vehicle", new List<string> { Note(identifierNote) }.Concat(vehicle)),
            Section("Odometer", new[]
            {
                Row("Odometer", input.OdometerKm is { } odo ? input.Format.FormatDistance(odo, decimals: 0) : null),
                Row("Vehicle data as of", input.LastReadingAt?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
            }),
            BatterySection(input),
            ServiceSection(input),
            ChargingSection(input.Sessions),
            TripsSection(input.Trips, input.Format),
            ChecklistSection()
        };

        return $"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Vehicle handover summary</title>
<style>
{Stylesheet}
</style>
</head>
<body>
<h1>Vehicle handover summary</h1>
<p class="meta">Generated {Escape(input.GeneratedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))}.
Calculated values are estimates, not vehicle telemetry.</p>
{string.Join('\n', sections)}
</body>
</html>
""";
    }

    private static string BatterySection(CarHandoverInput input)
    {
        if (input.BatteryHealth is not { } estimate)
        {
            return Section("Battery health", new[]
            {
                Note("Hisingen has not calculated a state of health yet. It needs a reading at 100% charge.")
            });
        }

        var rows = new List<string>
        {
            Row("Calculated state of health", Percent(estimate.StateOfHealthPercent)),
            Row("Calculated degradation", Percent(estimate.DegradationPercent)),
            Row("Estimated usable capacity", Kwh(estimate.EstimatedUsableCapacityKwh)),
            Row("Reference capacity used", Kwh(estimate.ReferenceUsableCapacityKwh)),
            Row("Last 100% calculation", estimate.RecordedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
        };
        if (estimate.FullChargeRangeKm is { } full)
        {
            rows.Add(Row("Range at 100% charge", input.Format.FormatDistance(full)));
        }

        if (estimate.WltpReferenceRangeKm is { } wltp)
        {
            rows.Add(Row("WLTP range used", input.Format.FormatDistance(wltp)));
        }

        return Section("Battery health (Hisingen estimate)", new List<string>
        {
            Note("Calculated by Hisingen from range and charging data. It is not measured by the car's battery system, and it does not certify the battery.")
        }.Concat(rows));
    }

    private static string ServiceSection(CarHandoverInput input)
    {
        var service = input.Service;
        var rows = new List<string>
        {
            Row("Days to service", service?.DaysToService is { } days
                ? string.Format(CultureInfo.CurrentCulture, "in {0} days", days) : null),
            Row("Distance to service", service?.DistanceToServiceKm is { } km
                ? input.Format.FormatDistance(km) : null)
        };
        if (input.Warranty?.InServiceDate is { } inService)
        {
            rows.Add(Row("In-service date", inService.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)));
        }

        return Section("Service", rows);
    }

    private static string ChargingSection(IReadOnlyList<CarHandoverSession>? sessions)
    {
        if (sessions is not { Count: > 0 })
        {
            return Section("Charging", new[] { Note("No charging sessions recorded by Hisingen.") });
        }

        var energy = sessions.Sum(session => session.EnergyKwh);
        var first = sessions.Min(session => session.StartedAt);
        var last = sessions.Max(session => session.EndedAt ?? session.StartedAt);
        return Section("Charging", new[]
        {
            Row("Charging sessions recorded", sessions.Count.ToString(CultureInfo.CurrentCulture)),
            Row("Energy delivered in these sessions", $"{energy.ToString("0.00", CultureInfo.CurrentCulture)} kWh"),
            Row("Period covered", $"{first.ToLocalTime():d} to {last.ToLocalTime():d}")
        });
    }

    private static string TripsSection(IReadOnlyList<DetectedTrip>? trips, FormatPolicy format)
    {
        if (trips is not { Count: > 0 })
        {
            return Section("Trips", new[] { Note("No trips recorded by Hisingen.") });
        }

        var distance = trips.Sum(trip => trip.DistanceKm);
        return Section("Trips", new[]
        {
            Row("Trips recorded", trips.Count.ToString(CultureInfo.CurrentCulture)),
            Row("Distance in these trips", format.FormatDistance(distance, decimals: 0))
        });
    }

    private static string ChecklistSection()
    {
        (string Title, string Where)[] items =
        [
            ("Remove the car from your Polestar/Volvo app account", "In the Polestar or Volvo app."),
            ("Factory reset the car's infotainment", "In the car or the manufacturer app."),
            ("Remove digital keys and paired phones", "In the car or the manufacturer app."),
            ("End plug and charge contracts", "In the manufacturer app or with your charging provider."),
            ("Sign out of Hisingen and erase local data for this car",
                "In Hisingen: Settings, Privacy & Data, Erase This Vehicle's Local Data. Do this last.")
        ];
        var list = new StringBuilder();
        foreach (var (title, where) in items)
        {
            list.Append("<li>").Append(Escape(title))
                .Append("<span class=\"where\">").Append(Escape(where)).Append("</span></li>\n");
        }

        return Section("Checklist", new[]
        {
            Note("Hisingen cannot do these steps for you. Each one happens in the manufacturer app or in the car, except the last, which is in Hisingen."),
            "<ol class=\"checklist\">\n" + list + "</ol>"
        });
    }

    private static string SessionsCsv(CarHandoverInput input)
    {
        var header = new List<string>
        {
            "Session ID", "Started At", "Ended At", "Duration (min)", "Start SoC (%)", "End SoC (%)",
            "Energy Added (kWh)", "Peak Power (kW)", "Estimated Cost", "Currency"
        };
        if (input.IncludesIdentifiers)
        {
            header.Insert(0, "VIN");
        }

        var builder = new StringBuilder();
        builder.Append(string.Join(",", header.Select(Cell))).Append('\n');
        foreach (var session in input.Sessions ?? [])
        {
            var fields = new List<string>
            {
                session.Id,
                session.StartedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                session.EndedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
                session.EndedAt is { } end
                    ? (end - session.StartedAt).TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture)
                    : string.Empty,
                Number(session.StartSoc),
                Number(session.EndSoc),
                session.EnergyKwh.ToString("0.00", CultureInfo.InvariantCulture),
                Number(session.PeakPowerKw),
                Number(session.Cost),
                session.CurrencySymbol ?? string.Empty
            };
            if (input.IncludesIdentifiers)
            {
                fields.Insert(0, input.Vin);
            }

            builder.Append(string.Join(",", fields.Select(Cell))).Append('\n');
        }

        return builder.ToString();
    }

    private static string TripsCsv(CarHandoverInput input)
    {
        var header = new List<string>
        {
            "Trip ID", "Started At", "Ended At", "Duration (min)", "Distance (km)",
            "Average Consumption", "Ambient Temperature (C)"
        };
        if (input.IncludesIdentifiers)
        {
            header.Insert(1, "VIN");
        }

        var builder = new StringBuilder();
        builder.Append(string.Join(",", header.Select(Cell))).Append('\n');
        foreach (var trip in input.Trips ?? [])
        {
            var fields = new List<string>
            {
                trip.Id,
                trip.StartedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                trip.EndedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                (trip.EndedAt - trip.StartedAt).TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture),
                trip.DistanceKm.ToString("0.00", CultureInfo.InvariantCulture),
                Number(trip.AverageConsumption),
                Number(trip.AmbientTemperatureCelsius)
            };
            if (input.IncludesIdentifiers)
            {
                fields.Insert(1, trip.Vin);
            }

            builder.Append(string.Join(",", fields.Select(Cell))).Append('\n');
        }

        return builder.ToString();
    }

    private static string? PassportCsv(CarHandoverInput input)
    {
        var rows = new List<(string Field, string Value)>();
        if (input.IncludesIdentifiers)
        {
            rows.Add(("VIN", input.Vin));
            rows.Add(("Registration No", input.RegistrationNumber ?? string.Empty));
            rows.Add(("Internal Vehicle ID", input.InternalVehicleIdentifier ?? string.Empty));
        }

        rows.Add(("Model", string.Join(" ", new[] { input.ModelName, input.ModelYear }
            .Where(part => !string.IsNullOrWhiteSpace(part)))));
        rows.Add(("Factory Spec (PNO34)", input.FactorySpecificationCode ?? string.Empty));
        rows.Add(("Factory Build Week", input.BuildWeek ?? string.Empty));
        rows.Add(("Market", input.Market ?? string.Empty));
        rows.Add(("Exterior Paint", input.ExteriorColour ?? string.Empty));
        rows.Add(("Upholstery", input.Upholstery ?? string.Empty));
        foreach (var field in input.Passport ?? [])
        {
            rows.Add((field.Title, field.Value));
        }

        if (rows.All(row => string.IsNullOrWhiteSpace(row.Value)))
        {
            return null;
        }

        var builder = new StringBuilder("Field,Value\n");
        foreach (var (field, value) in rows)
        {
            builder.Append(Cell(field)).Append(',').Append(Cell(value)).Append('\n');
        }

        builder.Append("Exported,")
            .Append(Cell(input.GeneratedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)))
            .Append('\n');
        return builder.ToString();
    }

    private static string Section(string title, IEnumerable<string> body) =>
        "<section>\n<h2>" + Escape(title) + "</h2>\n" + string.Join('\n', body) + "\n</section>";

    private static string Note(string text) => "<p class=\"note\">" + Escape(text) + "</p>";

    private static string Row(string label, string? value) =>
        "<div class=\"row\"><dt>" + Escape(label) + "</dt><dd>" +
        Escape(string.IsNullOrWhiteSpace(value) ? "Not reported" : value) + "</dd></div>";

    private static string Percent(double value) =>
        value.ToString("0.0", CultureInfo.CurrentCulture) + "%";

    private static string Kwh(double value) =>
        value.ToString("0.0", CultureInfo.CurrentCulture) + " kWh";

    private static string Number(double? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Cell(string? text)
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

        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    private static string Escape(string text) => text
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    private const string Stylesheet = """
        :root { color-scheme: light; }
        body { font: 14px/1.5 -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; color: #000; background: #fff; max-width: 680px; margin: 32px auto; padding: 0 16px; }
        h1 { font-size: 22px; margin: 0 0 4px; }
        h2 { font-size: 15px; margin: 28px 0 8px; padding-bottom: 4px; border-bottom: 1px solid #999; }
        p { margin: 0 0 8px; }
        .meta, .note { color: #555; }
        .row { display: grid; grid-template-columns: 200px 1fr; gap: 2px 16px; padding: 3px 0; border-bottom: 1px solid #e0e0e0; }
        .row dt { color: #555; margin: 0; }
        .row dd { margin: 0; }
        ol.checklist { list-style: none; margin: 8px 0 0; padding: 0; }
        ol.checklist li { position: relative; padding: 0 0 12px 26px; }
        ol.checklist li::before { content: "\2610"; position: absolute; left: 0; top: 0; }
        ol.checklist .where { display: block; color: #555; font-size: 13px; }
        @page { margin: 18mm; }
        @media (max-width: 480px) { .row { grid-template-columns: 1fr; } }
        @media print { body { margin: 0; max-width: none; } h2 { break-after: avoid; } .row, ol.checklist li { break-inside: avoid; } }
        """;
}
