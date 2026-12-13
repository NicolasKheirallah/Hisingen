using Hisingen.App.Platform;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Export;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    // ----------------------------------------------------------------------------- exports

    private void RefreshExportState()
    {
        ExportSection.Visibility = Composed(TabItemId.HistoryReports)
            ? Visibility.Visible
            : Visibility.Collapsed;
        var rows = exportDataset == 0 ? BuildExportRows(exportScope == 1) : null;
        var dataset = exportDataset == 0 ? null : BuildDataset();
        var unavailable = isLoading
            ? Text("LogExportLoading", "History is still loading. Try again in a moment.")
            : storeUnreadable
                ? Text("LogExportUnreadable",
                    "History could not be read. Refresh history before exporting.")
                : exportDataset == 0
                    ? rows!.Count == 0
                        ? Text("LogExportNoRows", "No trips with a known vehicle identity are available to export.")
                        : WindowHandle == 0
                            ? Text("LogExportNoWindow", "A window is needed before a file can be chosen.")
                            : string.Empty
                    : dataset is null
                        ? Text("LogExportNoDatasetRows", "No stored rows are available for this data set.")
                        : WindowHandle == 0
                            ? Text("LogExportNoWindow", "A window is needed before a file can be chosen.")
                            : string.Empty;
        // A battery car takes no fuel. Records that already exist stay editable.
        var fuelVisibility = context.Powertrain == VehiclePowertrain.BatteryElectric && context.FuelFills.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
        AddFuelButton.Visibility = fuelVisibility;
        EditFuelButton.Visibility = fuelVisibility;
        ExportSaveButton.IsEnabled = unavailable.Length == 0;
        AutomationProperties.SetHelpText(ExportSaveButton, unavailable);
        ExportAvailability.Text = unavailable;
        ExportAvailability.Visibility = unavailable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Manual records are written to the same store the pending read is about to present.
        // Hold the editors until that read finishes so the page cannot draw a pre-edit period.
        var editNote = isLoading
            ? Text("LogEditsLoading", "History is still loading. Editing is available when the read finishes.")
            : string.Empty;
        foreach (var editor in new[]
                 {
                     AddSessionButton, AddFuelButton, EditFuelButton, AddMaintenanceButton, EditMaintenanceButton
                 })
        {
            editor.IsEnabled = !isLoading;
            AutomationProperties.SetHelpText(editor, editNote);
        }
        ExportLocationNote.Text = context.LocationConsent
            ? Text("LogExportLocationIncluded", "Precise coordinates will be included because location sharing is allowed.")
            : Text("LogExportLocationNote", "Precise coordinates are excluded until location sharing is allowed.");
    }

    private static string ExportLabel(int index) => index switch
    {
        1 => Text("LogExportJsonLabel", "JSON document"),
        2 => Text("LogExportGpxLabel", "GPX track"),
        3 => Text("LogExportTextLabel", "Text document"),
        4 => Text("LogExportTsvLabel", "Tab-separated document"),
        5 => Text("LogExportXlsxLabel", "Excel workbook"),
        6 => Text("LogExportPdfLabel", "PDF document"),
        _ => Text("LogExportCsvLabel", "CSV document")
    };

    private static string ExportExtension(int index) => index switch
    {
        1 => ".json",
        2 => ".gpx",
        3 => ".txt",
        4 => ".tsv",
        5 => ".xlsx",
        6 => ".pdf",
        _ => ".csv"
    };

    private static HistoryExportFormat ExportFormatFromIndex(int index) => index switch
    {
        1 => HistoryExportFormat.Json,
        2 => HistoryExportFormat.Gpx,
        3 => HistoryExportFormat.Text,
        4 => HistoryExportFormat.TabSeparated,
        _ => HistoryExportFormat.Csv
    };

    private IReadOnlyList<HistoryExportRow> BuildExportRows(bool fullHistory)
    {
        IReadOnlyList<DetectedTrip> source = fullHistory
            ? trips.Where(trip => !hiddenTripIds.Contains(trip.Id)).OrderByDescending(trip => trip.EndedAt).ToArray()
            : filteredTrips;
        var rows = new List<HistoryExportRow>();
        foreach (var trip in source)
        {
            var vin = string.IsNullOrWhiteSpace(context.Vin) ? trip.Vin : context.Vin!;
            if (string.IsNullOrWhiteSpace(vin))
            {
                continue;
            }

            rows.Add(new HistoryExportRow(
                trip.Id,
                vin,
                trip.StartedAt,
                trip.EndedAt,
                trip.DistanceKm,
                trip.AverageConsumption,
                trip.AmbientTemperatureCelsius,
                trip.StartLatitude,
                trip.StartLongitude,
                trip.EndLatitude,
                trip.EndLongitude,
                provenance: "vehicle",
                isEstimate: true));
        }

        return rows;
    }

    /// <summary>
    /// The non-trip data sets the Log page can write. Every cell comes from a stored or decoded
    /// value; a missing reading is an empty cell, never a zero.
    /// </summary>
    private HistoryDataset? BuildDataset()
    {
        var inRange = sessions.Count > 0 || trips.Count > 0 || samples.Count > 0
            || context.Observations.Count > 0 || context.Maintenance.Count > 0
            || context.BatteryHealthReadings.Count > 0 || context.FuelFills.Count > 0
            || context.CommandAudit.Count > 0;
        if (!inRange && exportDataset is not (2 or 7))
        {
            return null;
        }

        static string Number(double? value, string format = "0.##") =>
            value is { } number && double.IsFinite(number)
                ? number.ToString(format, CultureInfo.InvariantCulture)
                : string.Empty;

        static string Instant(DateTimeOffset? value) =>
            value is { } stamp ? stamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : string.Empty;

        var datasetSessions = exportScope == 1 ? sessions : rangeSessions;
        var datasetSamples = exportScope == 1 ? samples : filteredSamples;
        var datasetHealth = context.BatteryHealthReadings
            .Where(reading => exportScope == 1 || currentRange.Contains(reading.Timestamp));
        var datasetFuel = context.FuelFills
            .Where(fill => exportScope == 1 || currentRange.Contains(fill.Date));
        var datasetObservations = context.Observations
            .Where(item => exportScope == 1 || currentRange.Contains(item.Timestamp));
        var datasetMaintenance = context.Maintenance
            .Where(entry => exportScope == 1 || currentRange.Contains(entry.Date));
        var odometerByTime = context.OdometerSamples
            .GroupBy(sample => sample.Timestamp)
            .ToDictionary(group => group.Key, group => group.Last().OdometerKm);

        return exportDataset switch
        {
            1 => Rows(Text("LogExport.ChargingSessions", "Charging sessions"),
                [Text("LogExport.SessionId", "Session ID"), "VIN", Text("LogExport.StartedAt", "Started At"), Text("LogExport.EndedAt", "Ended At"), Text("LogExport.StartSoc", "Start SoC (%)"), Text("LogExport.EndSoc", "End SoC (%)"),
                    Text("LogExport.EstimatedEnergyAddedKwh", "Estimated Energy Added (kWh)"), Text("LogExport.ObservedPeakPowerKw", "Observed Peak Power (kW)"), Text("LogExport.SampleAveragePowerKw", "Sample Average Power (kW)"),
                    Text("LogExport.Location", "Location"), Text("LogExport.Lifecycle", "Lifecycle"), Text("LogExport.CompletionReason", "Completion Reason"), Text("LogExport.EnergySource", "Energy Source"), Text("LogExport.Confidence", "Confidence"),
                    Text("LogExport.SampleCoverage", "Sample Coverage"), Text("LogExport.UsableCapacityKwh", "Usable Capacity (kWh)"), Text("LogExport.DayTariff", "Day Tariff"), Text("LogExport.NightTariffEnabled", "Night Tariff Enabled"),
                    Text("LogExport.NightTariff", "Night Tariff"), Text("LogExport.NightStartHour", "Night Start Hour"), Text("LogExport.NightEndHour", "Night End Hour"), Text("LogExport.EstimatedCost", "Estimated Cost"), Text("LogExport.Currency", "Currency"),
                    Text("LogExport.TargetSoc", "Target SoC"), Text("LogExport.SummaryVersion", "Summary Version"),
                    Text("LogExport.ChargerEnergyKwh", "Charger Energy (kWh)"), Text("LogExport.ChargerEnergySource", "Charger Energy Source"), Text("LogExport.ChargerMeasuredAt", "Charger Measured At"), Text("LogExport.ChargerId", "Charger ID"),
                    Text("LogExport.ChargerSessionKey", "Charger Session Key"), Text("LogExport.ChargerCost", "Charger Cost"), Text("LogExport.ChargerAveragePricePerKwh", "Charger Average Price (per kWh)"), Text("LogExport.CostMethod", "Cost Method"),
                    Text("LogExport.PriceSource", "Price Source"), Text("LogExport.CostAssumptions", "Cost Assumptions"), Text("LogExport.MissingPriceEnergyKwh", "Missing Price Energy (kWh)"), Text("LogExport.Attribution", "Attribution")],
                datasetSessions.Select(session =>
                {
                    var priced = ResolvedCost(session, costCurrency);
                    return new[]
                    {
                        session.Id,
                        context.Vin ?? string.Empty,
                        Instant(session.StartedAt),
                        Instant(session.EndedAt),
                        Number(session.StartSocPercent, "0.#"),
                        Number(session.EndSocPercent, "0.#"),
                        Number(HistoryInsights.SessionEnergy(session).Kwh),
                        Number(session.PeakPowerKw, "0.#"),
                        Number(session.AveragePowerKw, "0.#"),
                        session.LocationName ?? string.Empty,
                        session.IsActive ? "active" : "completed",
                        session.CompletionReason ?? string.Empty,
                        session.EnergySource ?? HistoryInsights.SessionEnergy(session).Label,
                        session.Confidence ?? string.Empty,
                        Number(session.SampleCoverage, "0.###"),
                        Number(session.UsableCapacityKwh, "0.##"),
                        Number(session.TariffPricePerKwh, "0.####"),
                        session.NightTariffEnabled is true ? "true" : "false",
                        Number(session.NightTariffPricePerKwh, "0.####"),
                        session.NightTariffStartHour?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        session.NightTariffEndHour?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        Number(priced?.Amount),
                        priced?.Currency ?? session.CurrencySymbol ?? costCurrency,
                        Number(session.TargetSocPercent, "0.#"),
                        session.SummaryVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        Number(session.WallboxEnergyKwh, "0.###"),
                        session.HasWallbox ? "charger" : string.Empty,
                        Instant(session.WallboxEndedAt),
                        session.ChargerId ?? string.Empty,
                        session.Id,
                        Number(session.WallboxCost),
                        session.WallboxEnergyKwh is > 0 && session.WallboxCost is { } wallboxCost
                            ? Number(wallboxCost / session.WallboxEnergyKwh.Value, "0.####")
                            : string.Empty,
                        session.HasWallbox ? "measured" : string.Empty,
                        session.PricingBasis ?? string.Empty,
                        string.Empty,
                        string.Empty,
                        HistoryInsights.SessionEnergy(session).Label
                    };
                })),
            2 => BuildSessionSamples(),
            3 => Rows(Text("LogExport.BatteryHealth", "Battery health"),
                [Text("LogExport.Timestamp", "Timestamp"), Text("LogExport.Value", "Value"), Text("LogExport.Unit", "Unit"), Text("LogExport.Source", "Source")],
                datasetHealth
                    .OrderBy(reading => reading.Timestamp)
                    .Select(reading => new[]
                    {
                        Instant(reading.Timestamp),
                        Number(reading.Value),
                        reading.Unit,
                        reading.Note ?? string.Empty
                    })),
            4 => Rows(Text("LogExport.Telemetry", "Telemetry"),
                [Text("LogExport.Timestamp", "Timestamp"), Text("LogExport.OdometerKm", "Odometer (km)"), Text("LogExport.AverageConsumption", "Average consumption"), Text("LogExport.Unit", "Unit"), Text("LogExport.AmbientTemperatureC", "Ambient temperature (C)")],
                datasetSamples.Select(sample => new[]
                {
                    Instant(sample.Timestamp),
                    Number(odometerByTime.GetValueOrDefault(sample.Timestamp)),
                    Number(sample.AverageConsumption),
                    sample.AverageConsumptionUnit ?? string.Empty,
                    Number(sample.AmbientTemperatureCelsius)
                })),
            5 => Rows(Text("LogExport.FuelFillUps", "Fuel fill-ups"),
                [Text("LogExport.Date", "Date"), Text("LogExport.Liters", "Liters"), Text("LogExport.PricePerLiter", "Price per liter"), Text("LogExport.OdometerKm", "Odometer (km)"), Text("LogExport.Station", "Station"), Text("LogExport.Note", "Note")],
                datasetFuel
                    .OrderByDescending(fill => fill.Date)
                    .Select(fill => new[]
                    {
                        Instant(fill.Date),
                        Number(fill.Liters, "0.0"),
                        Number(fill.PricePerLiter, "0.00"),
                        Number(fill.OdometerKm),
                        fill.Station ?? string.Empty,
                        fill.Note ?? string.Empty
                    })),
            6 => BuildObservationRows(datasetObservations, datasetMaintenance),
            7 => BuildPeriodReportDataset(),
            8 => BuildCommandAuditDataset(Number),
            9 => BuildRecentSessionsDataset(Number),
            _ => null
        };
    }

    /// <summary>
    /// The newest sessions with the fields a reader's own script needs. Exporting this data set
    /// always forces JSON, so the caller never receives a CSV header and calls it JSON.
    /// </summary>
    private HistoryDataset? BuildRecentSessionsDataset(Func<double?, string, string> number)
    {
        var recent = (exportScope == 1 ? sessions : rangeSessions)
            .OrderByDescending(session => session.StartedAt)
            .Take(50)
            .ToArray();
        if (recent.Length == 0)
        {
            return null;
        }

        return new HistoryDataset(
            Text("LogExport.RecentChargingSessions", "Recent charging sessions"),
            (string[])[Text("LogExport.Session", "Session"), Text("LogExport.Started", "Started"), Text("LogExport.Ended", "Ended"), Text("LogExport.EnergyKwh", "Energy (kWh)"), Text("LogExport.Cost", "Cost"), Text("LogExport.Currency", "Currency"), Text("LogExport.Place", "Place"), Text("LogExport.Note", "Note")],
            recent.Select(session =>
            {
                var cost = ResolvedCost(session, costCurrency);
                return new[]
                {
                    session.Id,
                    session.StartedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    session.EndedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
                    number(HistoryInsights.SessionEnergy(session).Kwh, "0.##"),
                    number(cost?.Amount, "0.00"),
                    cost?.Currency ?? costCurrency,
                    session.Place.ToString(),
                    session.Note ?? string.Empty
                };
            }).ToArray());
    }

    private HistoryDataset? BuildSessionSamples()
    {
        var session = filteredSessions.FirstOrDefault(item => item.Id == selectedSessionId);
        var detail = session is null
            ? null
            : context.FindSessionDetail(session.Id);
        if (session is null || detail?.Samples is not { Count: > 0 } samples)
        {
            return null;
        }

        return Rows(string.Format(CultureInfo.CurrentCulture,
            Text("LogExport.SessionSamples", "Session samples · {0}"),
            session.StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)),
            [Text("LogExport.Timestamp", "Timestamp"), Text("LogExport.StateOfCharge", "State of charge (%)"), Text("LogExport.PowerKw", "Power (kW)"), Text("LogExport.CurrentA", "Current (A)"), Text("LogExport.VoltageV", "Voltage (V)"), Text("LogExport.PricePerKwh", "Price per kWh"), Text("LogExport.Paused", "Paused")],
            samples.OrderBy(sample => sample.Timestamp).Select(sample => new[]
            {
                sample.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                sample.StateOfChargePercent?.ToString("0.#", CultureInfo.InvariantCulture) ?? string.Empty,
                sample.PowerKw?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty,
                sample.CurrentAmps?.ToString("0.#", CultureInfo.InvariantCulture) ?? string.Empty,
                sample.VoltageVolts?.ToString("0.#", CultureInfo.InvariantCulture) ?? string.Empty,
                sample.PricePerKwh?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty,
                sample.IsPaused ? Text("LogExport.Yes", "Yes") : Text("LogExport.No", "No")
            }));
    }

    /// <summary>
    /// The command ledger plus the same aggregate figures the audit card shows. A consumer can
    /// check the success rate and per-command totals without re-parsing every receipt.
    /// </summary>
    private HistoryDataset? BuildCommandAuditDataset(Func<double?, string, string> number)
    {
        var rows = context.CommandAudit
            .Where(item => exportScope == 1 || currentRange.Contains(item.Timestamp))
            .OrderByDescending(item => item.Timestamp)
            .ToArray();
        if (rows.Length == 0)
        {
            return null;
        }

        var summary = HistoryInsights.SummarizeCommandAudit(
            rows.Select(item => (item.Command, item.Outcome, item.LatencyMs)));
        var output = new List<string[]>
        {
            new[]
            {
                string.Empty,
                Text("LogExport.AllCommands", "All commands"),
                summary.Succeeded + " / " + summary.Total,
                number(summary.AverageLatencyMs, "0"),
                summary.SuccessRate is { } rate
                    ? (rate * 100).ToString("0.#", CultureInfo.InvariantCulture) + Text("LogExport.Success", " % success")
                    : Text("LogExport.SuccessRateUnavailable", "success rate unavailable")
            }
        };
        output.AddRange(summary.Commands.Select(command => new[]
        {
            string.Empty,
            command.Name,
            command.Succeeded + " / " + command.Total,
            string.Empty,
            "summary"
        }));
        output.AddRange(rows.Select(item => new[]
        {
            item.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            item.Command,
            item.Outcome,
            item.LatencyMs?.ToString("0", CultureInfo.InvariantCulture) ?? string.Empty,
            item.Failure ?? string.Empty
        }));
        return new HistoryDataset(
            Text("LogExport.RemoteCommands", "Remote commands"),
            (string[])[Text("LogExport.Timestamp", "Timestamp"), Text("LogExport.Command", "Command"), Text("LogExport.Outcome", "Outcome"), Text("LogExport.LatencyMs", "Latency (ms)"), Text("LogExport.Failure", "Failure")],
            output);
    }

    private HistoryDataset? BuildObservationRows(
        IEnumerable<LogObservation> observations,
        IEnumerable<MaintenanceEntry> maintenance)
    {
        var rows = new List<string[]>();
        foreach (var item in observations.OrderByDescending(item => item.Timestamp))
        {
            rows.Add([
                item.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                item.Kind.ToString(),
                item.Title,
                item.Value ?? string.Empty,
                item.Note ?? string.Empty
            ]);
        }

        foreach (var entry in maintenance.OrderByDescending(entry => entry.Date))
        {
            rows.Add([
                entry.Date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                "Maintenance",
                entry.Title,
                entry.Kind.Title()
                    + (entry.Cost is { } cost
                        ? " · " + cost.ToString("0.00", CultureInfo.InvariantCulture)
                        : string.Empty),
                entry.Note ?? string.Empty
            ]);
        }

        return Rows(Text("LogExport.ObservationsAndMaintenance", "Observations and maintenance"),
            [Text("LogExport.Timestamp", "Timestamp"), Text("LogExport.Family", "Family"), Text("LogExport.Title", "Title"), Text("LogExport.Value", "Value"), Text("LogExport.Note", "Note")], rows);
    }

    private HistoryDataset? BuildPeriodReportDataset()
    {
        var input = BuildPeriodReportInput();
        var rows = input.Trips.Select(trip => new[]
            {
                "trip",
                trip.EndedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                trip.DistanceKm.ToString("0.00", CultureInfo.InvariantCulture),
                trip.EnergyKwh?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty,
                trip.Cost?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty,
                trip.Currency ?? input.CurrencySymbol,
                string.Empty,
                string.Empty,
                string.Empty
            })
            .Concat(input.Charges.Select(charge => new[]
            {
                "charging",
                charge.StartedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                string.Empty,
                charge.EnergyKwh.ToString("0.00", CultureInfo.InvariantCulture),
                charge.Cost?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty,
                charge.Currency ?? input.CurrencySymbol,
                string.Empty,
                string.Empty,
                string.Empty
            }))
            .Concat(input.Maintenance.Select(entry => new[]
            {
                "maintenance",
                entry.Date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                string.Empty,
                string.Empty,
                entry.Cost?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty,
                input.CurrencySymbol,
                entry.Kind.ToString().ToLowerInvariant(),
                entry.Title,
                entry.OdometerKm?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            }))
            .ToList();
        if (input.Depreciation is { } depreciation)
        {
            rows.Add([
                "depreciation",
                input.Period.End.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                string.Empty,
                string.Empty,
                depreciation.PeriodLoss.ToString("0.00", CultureInfo.InvariantCulture),
                input.CurrencySymbol,
                "value-at-start: " + depreciation.ValueAtStart.ToString("0.00", CultureInfo.InvariantCulture)
                    + "; value-at-end: " + depreciation.ValueAtEnd.ToString("0.00", CultureInfo.InvariantCulture),
                input.DepreciationBasis ?? string.Empty,
                string.Empty
            ]);
        }

        return rows.Count == 0
            ? null
            : new HistoryDataset(
                Text("LogExport.PeriodReport", "Period report"),
                (string[])[
                    Text("LogExport.Type", "Type"), Text("LogExport.Date", "Date"), Text("LogExport.DistanceKm", "Distance (km)"), Text("LogExport.EnergyKwh", "Energy (kWh)"), Text("LogExport.Cost", "Cost"), Text("LogExport.Currency", "Currency"),
                    Text("LogExport.Kind", "Kind"), Text("LogExport.Title", "Title"), Text("LogExport.OdometerKm", "Odometer (km)")
                ],
                rows);
    }

    private static HistoryDataset? Rows(
        string title, string[] columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        var materialized = rows.ToArray();
        return materialized.Length == 0 ? null : new HistoryDataset(title, columns, materialized);
    }

    private PeriodReportInput BuildPeriodReportInput() => BuildReportInput(CurrentReportPeriod);

    private void Notice(string message)
    {
        ExportStatus.Text = message;
        ExportStatus.Visibility = Visibility.Visible;
    }

    private async void OnExportSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (exportFormat is 5 or 6)
            {
                await SaveDocumentExportAsync();
                return;
            }

            if (exportDataset == 0)
            {
                await SaveTripExport();
                return;
            }

            var dataset = BuildDataset();
            if (dataset is null)
            {
                Notice(Text("LogExportNoDatasetRows", "No stored rows are available for this data set."));
                return;
            }

            var reportTsv = exportDataset == 7 && exportFormat == 4;
            var recentJson = exportDataset == 9;
            var format = recentJson
                ? HistoryExportFormat.Json
                : exportDataset == 7
                    ? reportTsv ? HistoryExportFormat.TabSeparated : HistoryExportFormat.Csv
                    : ExportFormatFromIndex(exportFormat == 2 ? 3 : exportFormat);
            var request = new HistoryExportRequest(
                exportScope == 1 ? HistoryExportScope.FullHistory : HistoryExportScope.SelectedPeriod,
                exportScope == 1 ? null : new HistoryExportPeriod(currentRange.Start, currentRange.End.AddTicks(-1)),
                context.LocationConsent,
                format,
                redactVin: true,
                generatedAt: DateTimeOffset.Now,
                string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim());
            var extension = recentJson
                ? ".json"
                : exportDataset == 7 && !reportTsv
                    ? ".csv"
                    : ExportExtension(exportFormat == 2 ? 3 : exportFormat);
            var label = recentJson
                ? Text("LogExportJsonLabel", "JSON document")
                : exportDataset == 7 && !reportTsv
                    ? Text("LogExport.CsvDocument", "CSV document")
                    : ExportLabel(exportFormat == 2 ? 3 : exportFormat);
            var name = "hisingen-" + DatasetSlug(exportDataset) + "-"
                + DateTimeOffset.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            // Delimited datasets stream straight to the picked file: the audited writer checks
            // every line before writing any of it, over a UTF-8-no-BOM writer matching
            // SaveTextAsync's encoding, so neither the whole document string nor its byte[]
            // copy is ever held. Other formats stream through the file service below; only
            // the period-report dataset (7) keeps the string path.
            if (exportDataset != 7 && format is HistoryExportFormat.Csv or HistoryExportFormat.TabSeparated)
            {
                var (pickPath, pickError) = await LogExportFileService.PickSavePathAsync(
                    WindowHandle, name, label, extension);
                if (pickPath is null)
                {
                    Notice(pickError ?? Text("LogExportCancelled", "No file was chosen."));
                    return;
                }

                var streamExporter = new HistoryExporter(request);
                var separator = format == HistoryExportFormat.TabSeparated ? '\t' : ',';
                await Task.Run(() =>
                {
                    // Audit before opening the picked file, so a blocked export cannot
                    // truncate a file the reader chose to overwrite.
                    streamExporter.AuditDelimited(dataset, separator);
                    using var stream = new FileStream(pickPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                    streamExporter.WriteDelimited(writer, dataset, separator);
                });
                Notice(string.Format(CultureInfo.CurrentCulture,
                    Text("LogExportDatasetSaved", "Saved {0} rows of {1}."),
                    dataset.Rows.Count,
                    dataset.Title));
                return;
            }

            var (done, error) = exportDataset == 7
                ? await LogExportFileService.SaveTextAsync(
                    WindowHandle, name, label, extension,
                    reportTsv
                        ? new HistoryExporter(request).Export(BuildPeriodReportDataset()!)
                        : VehiclePeriodReport.Csv(BuildPeriodReportInput()))
                : await SaveStreamingDatasetExportAsync(
                    new HistoryExporter(request), dataset, name, label, extension);
            Notice(error ?? (done
                ? string.Format(CultureInfo.CurrentCulture,
                    Text("LogExportDatasetSaved", "Saved {0} rows of {1}."),
                    dataset.Rows.Count,
                    dataset.Title)
                : Text("LogExportCancelled", "No file was chosen.")));
        }
        catch (UnauthorizedAccessException)
        {
            Notice(Text("LogExportAccessDenied",
                "Hisingen is not allowed to write there. Choose a folder you can save to, or check the file's permissions."));
        }
        catch (System.Security.SecurityException)
        {
            Notice(Text("LogExportAccessDenied",
                "Hisingen is not allowed to write there. Choose a folder you can save to, or check the file's permissions."));
        }
        catch (IOException)
        {
            Notice(Text("LogExportWriteFailed",
                "Windows could not write the file. Check free disk space and whether the file is open in another app."));
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or FormatException)
        {
            Notice(Text("LogExportReadFailed",
                "The stored history could not be read for this export. Refresh history and try again."));
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-export-save", exception);
            Notice(Text("LogExportFailed", "The export could not be written."));
        }
    }

    private async Task SaveTripExport()
    {
        var fullHistory = exportScope == 1;
        var rows = BuildExportRows(fullHistory);
        if (rows.Count == 0)
        {
            Notice(Text("LogExportNoRows", "No trips with a known vehicle identity are available to export."));
            return;
        }

        var format = ExportFormatFromIndex(exportFormat);
        var request = new HistoryExportRequest(
            fullHistory ? HistoryExportScope.FullHistory : HistoryExportScope.SelectedPeriod,
            fullHistory ? null : new HistoryExportPeriod(currentRange.Start, currentRange.End.AddTicks(-1)),
            context.LocationConsent,
            format,
            redactVin: true,
            generatedAt: DateTimeOffset.Now,
            string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim());
        var tripName = "hisingen-history-" + DateTimeOffset.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        // Trip CSV/TSV takes the same streaming save as the datasets: audited line by line
        // before anything is written, over UTF-8 without a BOM, with no whole-document string.
        if (format is HistoryExportFormat.Csv or HistoryExportFormat.TabSeparated)
        {
            var (pickPath, pickError) = await LogExportFileService.PickSavePathAsync(
                WindowHandle, tripName, ExportLabel(exportFormat), ExportExtension(exportFormat));
            if (pickPath is null)
            {
                Notice(pickError ?? Text("LogExportCancelled", "No file was chosen."));
                return;
            }

            var streamExporter = new HistoryExporter(request);
            var separator = format == HistoryExportFormat.TabSeparated ? '\t' : ',';
            await Task.Run(() =>
            {
                // Audit before opening the picked file, so a blocked export cannot
                // truncate a file the reader chose to overwrite.
                streamExporter.AuditDelimited(rows, separator);
                using var stream = new FileStream(pickPath, FileMode.Create, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                streamExporter.WriteDelimited(writer, rows, separator);
            });
            Notice(string.Format(CultureInfo.CurrentCulture,
                Text("LogExportSaved", "Saved {0} trips."), rows.Count));
            return;
        }

        var (done, error) = await SaveStreamingTripExportAsync(
            new HistoryExporter(request), rows, tripName, ExportLabel(exportFormat), ExportExtension(exportFormat));
        Notice(error ?? (done
            ? string.Format(CultureInfo.CurrentCulture,
                Text("LogExportSaved", "Saved {0} trips."), rows.Count)
            : Text("LogExportCancelled", "No file was chosen.")));
    }

    private static string DatasetSlug(int index) => index switch
    {
        1 => "sessions",
        2 => "session-samples",
        3 => "battery-health",
        4 => "telemetry",
        5 => "fuel",
        6 => "observations",
        7 => "period-report",
        8 => "commands",
        9 => "recent-sessions",
        _ => "history"
    };

    private async void OnExportCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var (done, error) = await HistoryExportService.CopyAsync(BuildHistorySummaryText());
            Notice(error ?? (done
                ? Text("LogSummaryCopied", "Period summary copied.")
                : Text("LogSummaryCopyFailed", "The summary could not be copied.")));
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-export-copy", exception);
            Notice(Text("LogSummaryCopyFailed", "The summary could not be copied."));
        }
    }

    /// <summary>
    /// The share action sits beside Save and Copy. It is built here so the Log markup keeps its
    /// export row and this addition stays inside the Log page.
    /// </summary>
    private void BuildShareButton()
    {
        if (shareButton is not null || ExportCopyButton.Parent is not Panel actions)
        {
            return;
        }

        var button = new Button
        {
            Content = Text("LogExportShare", "Share…")
        };
        if (Application.Current?.Resources.TryGetValue("HisOutlinedButtonStyle", out var style) is true
            && style is Microsoft.UI.Xaml.Style outlined)
        {
            button.Style = outlined;
        }

        AutomationProperties.SetName(button, Text("LogExportShareName", "Share period report"));
        button.Click += OnShareClick;
        actions.Children.Add(button);
        shareButton = button;
    }

    /// <summary>The newest trip with a reported start position; unknown readings stay absent.</summary>
    private ShareLocation? LatestPreciseLocation()
    {
        foreach (var trip in filteredTrips.OrderByDescending(trip => trip.EndedAt))
        {
            if (trip.StartLatitude is { } latitude && trip.StartLongitude is { } longitude)
            {
                return new ShareLocation(latitude, longitude);
            }
        }

        return null;
    }

    private async void OnShareClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await OnShareClickCoreAsync(sender, e);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-share-click", exception,
                () => Notice(Text("LogActionFailed", "That did not finish. Nothing was changed. Details are in the log.")));
        }
    }

    private async Task OnShareClickCoreAsync(object sender, RoutedEventArgs e)
    {
        shareLocationCheck = null;
        if (XamlRoot is null || WindowHandle == 0)
        {
            Notice(Text("LogShareNoWindow", "A window is needed before sharing."));
            return;
        }

        // Privacy redaction wins over saved location consent; the page never raises it.
        var redacted = (Application.Current as App)?.PrivacyRedactionEnabled ?? true;
        var allowed = context.LocationConsent && !redacted;
        var location = allowed ? LatestPreciseLocation() : null;
        var canOfferLocation = allowed && location is { } place && place.IsPrecise;

        try
        {
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = canOfferLocation
                    ? Text("Log.Share.BodyLocation",
                        "The share sheet receives this period report with the VIN withheld. Precise location stays off unless you select it below.")
                    : Text("Log.Share.Body",
                        "The share sheet receives this period report with the VIN withheld. Precise location is not shared."),
                TextWrapping = TextWrapping.Wrap
            });
            if (canOfferLocation)
            {
                shareLocationCheck = new CheckBox
                {
                    Content = Text("Log.Share.IncludeLocation", "Include precise location from the newest trip"),
                    IsChecked = false
                };
                AutomationProperties.SetName(shareLocationCheck,
                    Text("Log.Share.IncludeLocation", "Include precise location from the newest recorded trip"));
                content.Children.Add(shareLocationCheck);
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = Text("Log.Share.Title", "Share period report"),
                Content = content,
                PrimaryButtonText = Text("Log.Share.Confirm", "Share"),
                CloseButtonText = Text("Log.Share.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };

            // Closing the dialog, or a dialog that cannot open, is a refusal. Nothing is shared.
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            var includeLocation = shareLocationCheck?.IsChecked == true;
            var payload = SharePayloadBuilder.BuildPeriodReport(
                BuildPeriodReportInput(), includeLocation, includeLocation ? location : null);
            var (done, error) = ShareService.Share(payload, WindowHandle);
            Notice(error ?? (done
                ? Text("Log.Share.Opened", "The share sheet is open.")
                : Text("Log.Share.Failed", "The share sheet could not be opened.")));
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-share", exception);
            Notice(Text("Log.Share.Failed", "The share sheet could not be opened."));
        }
        finally
        {
            shareLocationCheck = null;
        }
    }
}
