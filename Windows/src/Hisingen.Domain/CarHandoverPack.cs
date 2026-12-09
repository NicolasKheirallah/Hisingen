using System.Globalization;
using System.Text;
using Hisingen.Domain.Trips;

namespace Hisingen.Domain;

/// <summary>One factory-passport row supplied by the caller; the builder never invents a value.</summary>
public sealed record CarHandoverField(string Title, string Value, string? Source = null);

/// <summary>Optional localized labels for the handover pack; the fallback stays English.</summary>
public delegate string CarHandoverText(string key, string fallback);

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
    string? CurrencySymbol = null,
    string? EnergySource = null,
    string? Confidence = null,
    string? WallboxName = null,
    double? WallboxEnergyKwh = null);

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
    DateTimeOffset? LastReadingAt = null,
    string? Nickname = null,
    string? BatterySerial = null,
    IReadOnlyList<CarHandoverField>? Equipment = null,
    IReadOnlyList<CarHandoverMaintenance>? Maintenance = null,
    CarHandoverText? Text = null);

/// <summary>One maintenance record in the handover folder; a missing field stays blank.</summary>
public sealed record CarHandoverMaintenance(
    string Title,
    DateTimeOffset? PerformedAt = null,
    double? OdometerKm = null,
    string? Source = null);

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
    public const string MaintenanceFileName = "maintenance.csv";
    public const string PassportFileName = "factory-passport.csv";
    public const string ReportFileName = "vehicle-report.txt";

    private static string T(CarHandoverInput input, string key, string fallback) =>
        input.Text?.Invoke(key, fallback) ?? fallback;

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
            new(TripsFileName, TripsCsv(input)),
            new(MaintenanceFileName, MaintenanceCsv(input))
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
        if (!string.IsNullOrWhiteSpace(input.Nickname))
        {
            vehicle.Add(Row(T(input, "Car.Handover.Nickname", "Nickname"), input.Nickname));
        }

        if (model.Length > 0)
        {
            vehicle.Add(Row(T(input, "Car.Handover.Model", "Model"), model));
        }

        if (input.IncludesIdentifiers)
        {
            vehicle.Add(Row(T(input, "Car.Handover.Vin", "VIN"), input.Vin));
            vehicle.Add(Row(T(input, "Car.Handover.Registration", "Registration"),
                input.RegistrationNumber));
            vehicle.Add(Row(T(input, "Car.Handover.VehicleId", "Vehicle ID"),
                input.InternalVehicleIdentifier));
        }

        vehicle.Add(Row(T(input, "Car.Handover.FactorySpec", "Factory spec (PNO34)"),
            input.FactorySpecificationCode));
        vehicle.Add(Row(T(input, "Car.Handover.BuildWeek", "Factory build week"), input.BuildWeek));
        vehicle.Add(Row(T(input, "Car.Handover.Exterior", "Exterior paint"), input.ExteriorColour));
        vehicle.Add(Row(T(input, "Car.Handover.Interior", "Interior trim"), input.Upholstery));
        vehicle.Add(Row(T(input, "Car.Handover.Market", "Market delivery"), input.Market));
        vehicle.Add(Row(T(input, "Car.Handover.BatterySerial", "Battery pack serial"),
            input.BatterySerial));
        foreach (var detail in input.Equipment ?? [])
        {
            vehicle.Add(Row(detail.Title, detail.Value));
        }

        var identifierNote = input.IncludesIdentifiers
            ? T(input, "Car.Handover.IdentifiersIncluded",
                "This pack includes the VIN and registration. Keep the folder private.")
            : T(input, "Car.Handover.IdentifiersLeftOut",
                "The VIN, registration and vehicle ID are left out of this pack.");

        var sections = new List<string>
        {
            Section(T(input, "Car.Handover.VehicleSection", "Vehicle"),
                new List<string> { Note(identifierNote) }.Concat(vehicle)),
            Section(T(input, "Car.Handover.OdometerSection", "Odometer"), new[]
            {
                Row(T(input, "Car.Handover.Odometer", "Odometer"),
                    input.OdometerKm is { } odo ? input.Format.FormatDistance(odo, decimals: 0) : null),
                Row(T(input, "Car.Handover.DataAsOf", "Vehicle data as of"),
                    input.LastReadingAt?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
            }),
            BatterySection(input),
            ServiceSection(input),
            MaintenanceSection(input),
            ChargingSection(input),
            TripsSection(input),
            ChecklistSection(input)
        };

        return $"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{Escape(T(input, "Car.Handover.SummaryTitle", "Vehicle handover summary"))}</title>
<style>
{Stylesheet}
</style>
</head>
<body>
<h1>{Escape(T(input, "Car.Handover.SummaryTitle", "Vehicle handover summary"))}</h1>
<p class="meta">{Escape(string.Format(CultureInfo.CurrentCulture,
    T(input, "Car.Handover.Generated", "Generated {0}. Calculated values are estimates, not vehicle telemetry."),
    input.GeneratedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)))}</p>
{string.Join('\n', sections)}
</body>
</html>
""";
    }

    private static string BatterySection(CarHandoverInput input)
    {
        if (input.BatteryHealth is not { } estimate)
        {
            return Section(T(input, "Car.Handover.BatterySection", "Battery health"), new[]
            {
                Note(T(input, "Car.Handover.BatteryMissing",
                    "Hisingen has not calculated a state of health yet. It needs a reading at 100% charge."))
            });
        }

        var rows = new List<string>
        {
            Row(T(input, "Car.Handover.Soh", "Calculated state of health"),
                Percent(estimate.StateOfHealthPercent)),
            Row(T(input, "Car.Handover.Degradation", "Calculated degradation"),
                Percent(estimate.DegradationPercent)),
            Row(T(input, "Car.Handover.UsableCapacity", "Estimated usable capacity"),
                Kwh(estimate.EstimatedUsableCapacityKwh)),
            Row(T(input, "Car.Handover.ReferenceCapacity", "Reference capacity used"),
                Kwh(estimate.ReferenceUsableCapacityKwh)),
            Row(T(input, "Car.Handover.LastCalculation", "Last 100% calculation"),
                estimate.RecordedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
        };
        if (estimate.FullChargeRangeKm is { } full)
        {
            rows.Add(Row(T(input, "Car.Handover.FullChargeRange", "Range at 100% charge"),
                input.Format.FormatDistance(full)));
        }

        if (estimate.WltpReferenceRangeKm is { } wltp)
        {
            rows.Add(Row(T(input, "Car.Handover.Wltp", "WLTP range used"),
                input.Format.FormatDistance(wltp)));
        }

        return Section(T(input, "Car.Handover.BatteryEstimateSection", "Battery health (Hisingen estimate)"),
            new List<string>
            {
                Note(T(input, "Car.Handover.BatteryDisclaimer",
                    "Calculated by Hisingen from range and charging data. It is not measured by the car's battery system, and it does not certify the battery."))
            }.Concat(rows));
    }

    private static string ServiceSection(CarHandoverInput input)
    {
        var service = input.Service;
        var rows = new List<string>
        {
            Row(T(input, "Car.Handover.DaysToService", "Days to service"),
                service?.DaysToService is { } days
                    ? string.Format(CultureInfo.CurrentCulture,
                        T(input, "Car.Handover.InDays", "in {0} days"), days) : null),
            Row(T(input, "Car.Handover.DistanceToService", "Distance to service"),
                service?.DistanceToServiceKm is { } km ? input.Format.FormatDistance(km) : null)
        };
        if (input.Warranty?.InServiceDate is { } inService)
        {
            rows.Add(Row(T(input, "Car.Handover.InServiceDate", "In-service date"),
                inService.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)));
        }

        return Section(T(input, "Car.Handover.ServiceSection", "Service"), rows);
    }

    private static string MaintenanceSection(CarHandoverInput input)
    {
        if (input.Maintenance is not { Count: > 0 })
        {
            return Section(T(input, "Car.Handover.MaintenanceSection", "Maintenance"), new[]
            {
                Note(T(input, "Car.Handover.MaintenanceMissing", "No maintenance record was supplied."))
            });
        }

        return Section(T(input, "Car.Handover.MaintenanceSection", "Maintenance"),
            input.Maintenance.Select(item => Row(item.Title, string.Join(" · ", new[]
            {
                item.PerformedAt?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture),
                item.OdometerKm is { } km ? input.Format.FormatDistance(km, decimals: 0) : null,
                item.Source
            }.OfType<string>()))));
    }

    private static string ChargingSection(CarHandoverInput input)
    {
        var sessions = input.Sessions;
        if (sessions is not { Count: > 0 })
        {
            return Section(T(input, "Car.Handover.ChargingSection", "Charging"), new[]
            {
                Note(T(input, "Car.Handover.ChargingMissing", "No charging sessions recorded by Hisingen."))
            });
        }

        var energy = sessions.Sum(session => session.EnergyKwh);
        var first = sessions.Min(session => session.StartedAt);
        var last = sessions.Max(session => session.EndedAt ?? session.StartedAt);
        var rows = new List<string>
        {
            Row(T(input, "Car.Handover.SessionCount", "Charging sessions recorded"),
                sessions.Count.ToString(CultureInfo.CurrentCulture)),
            Row(T(input, "Car.Handover.EnergyDelivered", "Energy delivered in these sessions"),
                $"{energy.ToString("0.00", CultureInfo.CurrentCulture)} kWh"),
            Row(T(input, "Car.Handover.PeriodCovered", "Period covered"),
                $"{first.ToLocalTime():d} to {last.ToLocalTime():d}")
        };
        var sources = sessions
            .Select(session => session.EnergySource)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .GroupBy(value => value!, StringComparer.CurrentCulture)
            .Select(group => $"{group.Key} ×{group.Count()}")
            .ToArray();
        if (sources.Length > 0)
        {
            rows.Add(Row(T(input, "Car.Handover.EnergySources", "Energy sources"),
                string.Join(" · ", sources)));
        }

        var wallboxes = sessions
            .Select(session => session.WallboxName)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.CurrentCulture)
            .ToArray();
        if (wallboxes.Length > 0)
        {
            rows.Add(Row(T(input, "Car.Handover.Wallboxes", "Wallboxes"), string.Join(" · ", wallboxes)));
        }

        return Section(T(input, "Car.Handover.ChargingSection", "Charging"), rows);
    }

    private static string TripsSection(CarHandoverInput input)
    {
        var trips = input.Trips;
        if (trips is not { Count: > 0 })
        {
            return Section(T(input, "Car.Handover.TripsSection", "Trips"), new[]
            {
                Note(T(input, "Car.Handover.TripsMissing", "No trips recorded by Hisingen."))
            });
        }

        var distance = trips.Sum(trip => trip.DistanceKm);
        return Section(T(input, "Car.Handover.TripsSection", "Trips"), new[]
        {
            Row(T(input, "Car.Handover.TripsRecorded", "Trips recorded"),
                trips.Count.ToString(CultureInfo.CurrentCulture)),
            Row(T(input, "Car.Handover.TripDistance", "Distance in these trips"),
                input.Format.FormatDistance(distance, decimals: 0))
        });
    }

    private static string ChecklistSection(CarHandoverInput input)
    {
        (string Title, string Where)[] items =
        [
            (T(input, "Car.Handover.Checklist.RemoveAccount",
                    "Remove the car from your Polestar/Volvo app account"),
                T(input, "Car.Handover.Checklist.AppWhere", "In the Polestar or Volvo app.")),
            (T(input, "Car.Handover.Checklist.FactoryReset",
                    "Factory reset the car's infotainment"),
                T(input, "Car.Handover.Checklist.CarWhere", "In the car or the manufacturer app.")),
            (T(input, "Car.Handover.Checklist.RemoveKeys",
                    "Remove digital keys and paired phones"),
                T(input, "Car.Handover.Checklist.CarWhere", "In the car or the manufacturer app.")),
            (T(input, "Car.Handover.Checklist.EndContracts", "End plug and charge contracts"),
                T(input, "Car.Handover.Checklist.AppWhere", "In the Polestar or Volvo app.")),
            (T(input, "Car.Handover.Checklist.SignOut",
                    "Sign out of Hisingen and erase local data for this car"),
                T(input, "Car.Handover.Checklist.HisingenWhere",
                    "In Hisingen: Settings, Privacy & Data, Erase This Vehicle's Local Data. Do this last."))
        ];
        var list = new StringBuilder();
        foreach (var (title, where) in items)
        {
            list.Append("<li>").Append(Escape(title))
                .Append("<span class=\"where\">").Append(Escape(where)).Append("</span></li>\n");
        }

        return Section(T(input, "Car.Handover.ChecklistSection", "Checklist"), new[]
        {
            Note(T(input, "Car.Handover.ChecklistNote",
                "Hisingen cannot do these steps for you. Each one happens in the manufacturer app or in the car, except the last, which is in Hisingen.")),
            "<ol class=\"checklist\">\n" + list + "</ol>"
        });
    }

    private static string SessionsCsv(CarHandoverInput input)
    {
        var header = new List<string>
        {
            T(input, "Car.Handover.SessionId", "Session ID"),
            T(input, "Car.Handover.StartedAt", "Started At"),
            T(input, "Car.Handover.EndedAt", "Ended At"),
            T(input, "Car.Handover.Duration", "Duration (min)"),
            T(input, "Car.Handover.StartSoc", "Start SoC (%)"),
            T(input, "Car.Handover.EndSoc", "End SoC (%)"),
            T(input, "Car.Handover.EnergyAdded", "Energy Added (kWh)"),
            T(input, "Car.Handover.PeakPower", "Peak Power (kW)"),
            T(input, "Car.Handover.EstimatedCost", "Estimated Cost"),
            T(input, "Car.Handover.Currency", "Currency"),
            T(input, "Car.Handover.EnergySource", "Energy Source"),
            T(input, "Car.Handover.Confidence", "Confidence"),
            T(input, "Car.Handover.Wallbox", "Wallbox"),
            T(input, "Car.Handover.WallboxEnergy", "Wallbox Energy (kWh)")
        };
        if (input.IncludesIdentifiers)
        {
            header.Insert(0, T(input, "Car.Handover.Vin", "VIN"));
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
                session.CurrencySymbol ?? string.Empty,
                session.EnergySource ?? string.Empty,
                session.Confidence ?? string.Empty,
                session.WallboxName ?? string.Empty,
                Number(session.WallboxEnergyKwh)
            };
            if (input.IncludesIdentifiers)
            {
                fields.Insert(0, input.Vin);
            }

            builder.Append(string.Join(",", fields.Select(Cell))).Append('\n');
        }

        return builder.ToString();
    }

    private static string MaintenanceCsv(CarHandoverInput input)
    {
        var header = new List<string>
        {
            T(input, "Car.Handover.MaintenanceTitle", "Maintenance"),
            T(input, "Car.Handover.MaintenanceDate", "Performed At"),
            T(input, "Car.Handover.MaintenanceOdometer", "Odometer (km)"),
            T(input, "Car.Handover.MaintenanceSource", "Source")
        };
        if (input.IncludesIdentifiers)
        {
            header.Insert(0, T(input, "Car.Handover.Vin", "VIN"));
        }

        var builder = new StringBuilder();
        builder.Append(string.Join(",", header.Select(Cell))).Append('\n');
        foreach (var item in input.Maintenance ?? [])
        {
            var fields = new List<string>
            {
                item.Title,
                item.PerformedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
                Number(item.OdometerKm),
                item.Source ?? string.Empty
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
            T(input, "Car.Handover.TripId", "Trip ID"),
            T(input, "Car.Handover.StartedAt", "Started At"),
            T(input, "Car.Handover.EndedAt", "Ended At"),
            T(input, "Car.Handover.Duration", "Duration (min)"),
            T(input, "Car.Handover.DistanceKm", "Distance (km)"),
            T(input, "Car.Handover.Consumption", "Average Consumption"),
            T(input, "Car.Handover.AmbientTemperature", "Ambient Temperature (C)")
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
        if (!string.IsNullOrWhiteSpace(input.Nickname))
        {
            rows.Add(("Nickname", input.Nickname));
        }

        rows.Add(("Factory Spec (PNO34)", input.FactorySpecificationCode ?? string.Empty));
        rows.Add(("Factory Build Week", input.BuildWeek ?? string.Empty));
        rows.Add(("Market", input.Market ?? string.Empty));
        rows.Add(("Exterior Paint", input.ExteriorColour ?? string.Empty));
        rows.Add(("Upholstery", input.Upholstery ?? string.Empty));
        rows.Add(("Battery Pack Serial", input.BatterySerial ?? string.Empty));
        foreach (var field in input.Passport ?? [])
        {
            rows.Add((field.Title, field.Value));
        }

        foreach (var detail in input.Equipment ?? [])
        {
            rows.Add((detail.Title, detail.Value));
        }

        if (rows.All(row => string.IsNullOrWhiteSpace(row.Value)))
        {
            return null;
        }

        var builder = new StringBuilder("Field,Value,Source\n");
        foreach (var (field, value) in rows)
        {
            var source = (input.Equipment ?? [])
                .FirstOrDefault(detail => string.Equals(detail.Title, field, StringComparison.Ordinal))
                ?.Source ?? "GetMyCars";
            builder.Append(Cell(field)).Append(',').Append(Cell(value)).Append(',')
                .Append(Cell(source)).Append('\n');
        }

        builder.Append("Exported,")
            .Append(Cell(input.GeneratedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)))
            .Append(",\n");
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
