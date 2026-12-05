using Hisingen.App.Platform;
using System.ComponentModel;
using System.Globalization;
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
        ExportSection.Visibility = !isLoading && terminalState == LogPeriodStatus.HasData
            ? Visibility.Visible
            : Visibility.Collapsed;
        var rows = BuildExportRows(exportScope == 1);
        var unavailable = rows.Count == 0
            ? Text("LogExportNoRows", "No trips with a known vehicle identity are available to export.")
            : WindowHandle == 0
                ? Text("LogExportNoWindow", "A window is needed before a file can be chosen.")
                : string.Empty;
        ExportSaveButton.IsEnabled = unavailable.Length == 0;
        AutomationProperties.SetHelpText(ExportSaveButton, unavailable);
        ExportAvailability.Text = unavailable;
        ExportAvailability.Visibility = unavailable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExportLocationNote.Text = context.LocationConsent
            ? Text("LogExportLocationIncluded", "Precise coordinates will be included because location sharing is allowed.")
            : Text("LogExportLocationNote", "Precise coordinates are excluded until location sharing is allowed.");
    }

    private static string ExportLabel(int index) => index switch
    {
        1 => Text("LogExportJsonLabel", "JSON document"),
        2 => Text("LogExportGpxLabel", "GPX track"),
        3 => Text("LogExportTextLabel", "Text document"),
        _ => Text("LogExportCsvLabel", "CSV document")
    };

    private static string ExportExtension(int index) => index switch
    {
        1 => ".json",
        2 => ".gpx",
        3 => ".txt",
        _ => ".csv"
    };

    private static HistoryExportFormat ExportFormatFromIndex(int index) => index switch
    {
        1 => HistoryExportFormat.Json,
        2 => HistoryExportFormat.Gpx,
        3 => HistoryExportFormat.Text,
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

    private PeriodReportInput BuildPeriodReportInput()
    {
        var reportTrips = filteredTrips.Select(trip => new PeriodReportTrip(
            trip.EndedAt,
            trip.DistanceKm,
            TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption))).ToArray();
        var charges = filteredSessions
            .Where(session => session.HasKnownEnergy)
            .Select(session => new PeriodReportCharge(
                session.StartedAt,
                HistoryInsights.SessionEnergy(session).Kwh,
                ResolvedCost(session, format.CurrencySymbol)?.Amount))
            .ToArray();
        var reportPeriod = new ReportPeriod(
            ReportCadence.Weekly,
            currentRange.Start,
            currentRange.End);
        return new PeriodReportInput(
            VehicleName: string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim(),
            Vin: context.Vin ?? string.Empty,
            Period: reportPeriod,
            Trips: reportTrips,
            Charges: charges,
            Maintenance: Array.Empty<MaintenanceEntry>(),
            OdometerStartKm: null,
            OdometerEndKm: null,
            Depreciation: null,
            DepreciationBasis: null,
            CurrencySymbol: format.CurrencySymbol,
            DistanceUnit: format.DistanceUnit,
            GeneratedAt: DateTimeOffset.Now,
            Redacted: true);
    }

    private void Notice(string message)
    {
        ExportStatus.Text = message;
        ExportStatus.Visibility = Visibility.Visible;
    }

    private async void OnExportSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var fullHistory = exportScope == 1;
            var rows = BuildExportRows(fullHistory);
            if (rows.Count == 0)
            {
                Notice(Text("LogExportNoRows", "No trips with a known vehicle identity are available to export."));
                return;
            }

            var request = new HistoryExportRequest(
                fullHistory ? HistoryExportScope.FullHistory : HistoryExportScope.SelectedPeriod,
                fullHistory ? null : new HistoryExportPeriod(currentRange.Start, currentRange.End.AddTicks(-1)),
                context.LocationConsent,
                ExportFormatFromIndex(exportFormat),
                redactVin: true,
                generatedAt: DateTimeOffset.Now,
                string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim());
            var content = new HistoryExporter(request).Export(rows);
            var name = "hisingen-history-" + DateTimeOffset.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var (done, error) = await HistoryExportService.SaveAsync(
                WindowHandle, name, ExportLabel(exportFormat), ExportExtension(exportFormat), content);
            Notice(error ?? (done
                ? string.Format(CultureInfo.CurrentCulture,
                    Text("LogExportSaved", "Saved {0} trips."), rows.Count)
                : Text("LogExportCancelled", "No file was chosen.")));
        }
        catch (Exception)
        {
            Notice(Text("LogExportFailed", "The export could not be written."));
        }
    }

    private async void OnExportCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var (done, error) = await HistoryExportService.CopyAsync(
                VehiclePeriodReport.SummaryText(BuildPeriodReportInput()));
            Notice(error ?? (done
                ? Text("LogSummaryCopied", "Period summary copied.")
                : Text("LogSummaryCopyFailed", "The summary could not be copied.")));
        }
        catch (Exception)
        {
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
