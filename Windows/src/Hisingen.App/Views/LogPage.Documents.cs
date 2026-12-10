using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    // ------------------------------------------------------------------- XLSX and PDF documents

    /// <summary>
    /// Turns the trip export rows into the same tabular shape the other data sets already use.
    /// Precise coordinates are only included when the reader allowed location sharing.
    /// </summary>
    private HistoryDataset? BuildTripDataset()
    {
        var source = BuildExportRows(exportScope == 1);
        if (source.Count == 0)
        {
            return null;
        }

        var columns = new List<string>
        {
            Text("Parity.LogDocTrip", "Trip"), Text("Parity.LogDocStarted", "Started"), Text("Parity.LogDocEnded", "Ended"), Text("Parity.LogDocDistanceKm", "Distance (km)"), Text("Parity.LogDocAverageConsumption", "Average consumption"),
            Text("Parity.LogDocAmbientTemperatureC", "Ambient temperature (C)")
        };
        if (context.LocationConsent)
        {
            columns.AddRange(new[]
            {
                Text("Parity.LogDocStartLatitude", "Start latitude"), Text("Parity.LogDocStartLongitude", "Start longitude"), Text("Parity.LogDocEndLatitude", "End latitude"), Text("Parity.LogDocEndLongitude", "End longitude")
            });
        }

        columns.AddRange(new[] { Text("Parity.LogDocProvenance", "Provenance"), Text("Parity.LogDocMeasurement", "Measurement") });
        var rows = source.Select(row =>
        {
            var values = new List<string>
            {
                row.Id,
                Instant(row.StartedAt),
                Instant(row.EndedAt),
                Number(row.DistanceKm),
                Number(row.AverageConsumption),
                Number(row.AmbientTemperatureCelsius)
            };
            if (context.LocationConsent)
            {
                values.AddRange(new[]
                {
                    Number(row.StartLatitude), Number(row.StartLongitude),
                    Number(row.EndLatitude), Number(row.EndLongitude)
                });
            }

            values.AddRange(new[] { row.Provenance, row.Measurement });
            return (IReadOnlyList<string>)values;
        }).ToArray();
        return new HistoryDataset("Trips", columns, rows);
    }

    private HistoryDataset? BuildDocumentDataset() =>
        exportDataset == 0 ? BuildTripDataset() : BuildDataset();

    /// <summary>Writes the current table as a real XLSX workbook or a printable PDF.</summary>
    private async Task SaveDocumentExportAsync()
    {
        var dataset = BuildDocumentDataset();
        if (dataset is null)
        {
            Notice(Text("LogExportNoDatasetRows",
                "No stored rows are available for this data set."));
            return;
        }

        var now = DateTimeOffset.Now;
        var slug = exportDataset == 0 ? "trips" : DatasetSlug(exportDataset);
        var name = "hisingen-" + slug + "-"
            + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        byte[] content;
        string label;
        string extension;
        if (exportFormat == 5)
        {
            content = HistoryDocumentExporter.Xlsx(dataset);
            label = Text("LogExportXlsxLabel", "Excel workbook");
            extension = ".xlsx";
        }
        else
        {
            content = HistoryDocumentExporter.Pdf(dataset, now);
            label = Text("LogExportPdfLabel", "PDF document");
            extension = ".pdf";
        }

        var (done, error) = await LogExportFileService.SaveAsync(
            WindowHandle, name, label, extension, content);
        Notice(error ?? (done
            ? string.Format(CultureInfo.CurrentCulture,
                Text("LogExportDatasetSaved", "Saved {0} rows of {1}."),
                dataset.Rows.Count,
                dataset.Title)
            : Text("LogExportCancelled", "No file was chosen.")));
    }

    /// <summary>
    /// Writes a full local-data backup through the host's existing backup action. Without a host
    /// path the page routes to Settings' Local data destination, which owns the same action.
    /// </summary>
    private async void OnExportBackupClick(object sender, RoutedEventArgs e)
    {
        if (Application.Current is not App app || WindowHandle == 0)
        {
            // The host contract that owns the same action: MainWindow.OnSettingsRequested
            // selects Settings → Privacy & data → Local data, where the backup buttons live.
            SettingsRequested?.Invoke(this, "localData");
            return;
        }

        var (path, error) = await LogExportFileService.PickSavePathAsync(
            WindowHandle,
            "hisingen-local-backup",
            Text("LogExportBackupFileType", "Hisingen backup"),
            ".zip");
        if (path is null)
        {
            if (!string.IsNullOrEmpty(error))
            {
                Notice(error);
            }

            return;
        }

        var result = await app.ExportLocalBackupForLogAsync(path);
        Notice(result.Message);
    }

    private static string Instant(DateTimeOffset? value) =>
        value is { } stamp
            ? stamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string Instant(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string Number(double? value) =>
        value is { } number && double.IsFinite(number)
            ? number.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string Number(double value) =>
        double.IsFinite(value) ? value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
}
