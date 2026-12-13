using System.Text;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Settings;

internal enum CapabilitySupport { Reported, Advertised, Discovered, Unknown, NotAvailable, Unsupported }

internal sealed record CapabilityRow(string Id, string Title, CapabilitySupport Support);

internal sealed record VehicleCapabilityMatrix(bool Cached, IReadOnlyList<CapabilityRow> Rows);

internal sealed class VehicleCapabilitySection : IDisposable
{
    private readonly SettingsServiceContext context;
    private readonly Func<nint> windowHandle;
    private readonly StackPanel rows = new() { Spacing = 6 };
    private readonly TextBlock notice = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
    private readonly TextBlock status = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
    private readonly ComboBox filter;
    private readonly Button export;

    internal VehicleCapabilitySection(SettingsServiceContext context, Func<nint> windowHandle)
    {
        this.context = context;
        this.windowHandle = windowHandle;
        var all = SettingsUi.Loc("Settings.Capability.All", "All capabilities");
        var label = SettingsUi.Loc("Settings.Capability.Filter", "Capability filter");
        (string Label, int Value)[] choices = [(all, -1), .. Enum.GetValues<CapabilitySupport>()
            .Select(support => (SupportText(support), (int)support))];
        filter = SettingsUi.Choice(label, choices, -1);
        filter.SelectionChanged += (_, _) => Render();
        export = SettingsUi.Button(SettingsUi.Loc("Settings.Capability.Export", "Export matrix…"),
            SettingsUi.Loc("Settings.Capability.ExportHelp", "Export all capabilities to CSV without vehicle or account identifiers."));
        export.Click += (_, _) => AsyncFaults.FireAndForget("capability-export", ExportAsync);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Content = SettingsUi.Rows(SettingsUi.Row(label, filter), export, status, notice, rows);
        context.RemoteStatusChanged += Render;
        Render();
    }

    internal UIElement Content { get; }

    public void Dispose() => context.RemoteStatusChanged -= Render;

    private static string SupportText(CapabilitySupport support) => support switch
    {
        CapabilitySupport.Reported => SettingsUi.Loc("Settings.Capability.Reported", "Reading reported"),
        CapabilitySupport.Advertised => SettingsUi.Loc("Settings.Capability.Advertised", "Support advertised"),
        CapabilitySupport.Discovered => SettingsUi.Loc("Settings.Capability.Discovered", "Command discovered"),
        CapabilitySupport.NotAvailable => SettingsUi.Loc("Settings.Capability.NotAvailable", "Unavailable for this account"),
        CapabilitySupport.Unsupported => SettingsUi.Loc("Settings.Capability.Unsupported", "Vehicle reports no support"),
        _ => SettingsUi.Loc("Settings.Capability.Unknown", "Unknown")
    };

    private void Render()
    {
        rows.Children.Clear();
        var matrix = context.ReadVehicleCapabilities?.Invoke();
        export.IsEnabled = filter.IsEnabled = matrix is not null;
        if (matrix is null)
        {
            notice.Text = SettingsUi.Loc("Settings.Capability.NoCar", "Select a car to see its capabilities.");
            return;
        }

        notice.Text = matrix.Cached
            ? SettingsUi.Loc("Settings.Capability.Cached", "Reading evidence comes from the last saved snapshot.")
            : SettingsUi.Loc("Settings.Capability.Evidence", "Unknown means Windows has no reading or command discovery result for this capability.");
        var selected = SettingsUi.Selected<int>(filter);
        foreach (var row in matrix.Rows.Where(row => selected < 0 || (int)row.Support == selected))
        {
            rows.Children.Add(SettingsUi.Row(row.Title, SettingsUi.Label(SupportText(row.Support))));
        }
        if (rows.Children.Count == 0)
        {
            rows.Children.Add(SettingsUi.Label(SettingsUi.Loc("Settings.Capability.NoMatches", "No capabilities match this filter.")));
        }
    }

    private async Task ExportAsync()
    {
        if (context.ReadVehicleCapabilities?.Invoke() is not { } matrix)
        {
            return;
        }

        // One export at a time, and the file replaces the picked one only when it is complete.
        export.IsEnabled = false;
        try
        {
            var csv = new StringBuilder(VehicleCapabilityCatalog.CsvHeader).Append("\r\n");
            foreach (var row in matrix.Rows)
            {
                csv.Append(Cell(row.Id)).Append(',').Append(Cell(row.Title)).Append(',')
                    .Append(Cell(row.Support.ToString())).Append("\r\n");
            }

            var (done, error) = await LogExportFileService.SaveTextAsync(
                windowHandle(),
                SettingsUi.Loc("Settings.Capability.ExportName", "hisingen-capabilities"),
                "CSV", ".csv", csv.ToString());
            if (error is not null)
            {
                status.Text = error;
            }
            else if (done)
            {
                status.Text = SettingsUi.Loc("Settings.Capability.Exported", "Capability matrix exported.");
            }
        }
        catch (Exception exception)
        {
            Platform.StartupLog.Write("settings-capability-export", exception);
            status.Text = SettingsUi.Loc("Settings.Capability.ExportFailed", "Could not export the capability matrix.");
        }
        finally
        {
            export.IsEnabled = context.ReadVehicleCapabilities?.Invoke() is not null;
        }
    }

    private static string Cell(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
