using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Persistence.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Hisingen.App.Views.Settings;

/// <summary>Why the host cannot supply provider diagnostics. Kept as a code, not a sentence, so
/// the panel can localize the reason instead of displaying host-authored text.</summary>
public enum DiagnosticsAvailability
{
    Available,
    NoSnapshot,
    NoServices
}

/// <summary>One provider as the host knows it. No token, account id or VIN crosses this boundary.</summary>
public sealed record DiagnosticsProviderStatus(string Name, bool Connected, bool SignedIn);

/// <summary>
/// Read-only diagnostics the host fills from its own services. Empty collections and null times
/// stay unknown; the panel never infers a successful refresh or a connected provider from them.
/// </summary>
public sealed record DiagnosticsSnapshot(
    IReadOnlyList<DiagnosticsProviderStatus> Providers,
    DateTimeOffset? LastRefreshAt,
    int? RetryAfterSeconds,
    DiagnosticsAvailability Availability = DiagnosticsAvailability.Available)
{
    public static DiagnosticsSnapshot Unavailable(DiagnosticsAvailability reason) =>
        new([], null, null, reason);
}

/// <summary>
/// The Diagnostics destination: provider status, last refresh, rate limit and a redacted log
/// export. Export runs off the UI thread and reports failure instead of claiming a bundle exists.
/// </summary>
public sealed class DiagnosticsSection
{
    private readonly DiagnosticsSnapshot? snapshot;
    private readonly FileLog? log;
    private readonly Func<nint> windowHandle;

    public DiagnosticsSection(
        DiagnosticsSnapshot? snapshot, FileLog? log, Func<nint> windowHandle)
    {
        ArgumentNullException.ThrowIfNull(windowHandle);
        this.snapshot = snapshot;
        this.log = log;
        this.windowHandle = windowHandle;
    }

    public UIElement Content => Build();

    private UIElement Build()
    {
        var rows = new List<UIElement>
        {
            SettingsUi.Label(
                Loc("Settings.Diagnostics.Intro",
                    "Status from this PC. No readings are sent anywhere by this page."),
                "HisLabelTextStyle", muted: true)
        };

        if (snapshot is null || snapshot.Availability != DiagnosticsAvailability.Available)
        {
            rows.Add(Value(Loc("Settings.Diagnostics.StatusName", "Diagnostics status"), UnavailableText()));
        }
        else
        {
            rows.Add(Value(Loc("Settings.Diagnostics.Providers", "Providers"), ProviderText()));
            rows.Add(Value(Loc("Settings.Diagnostics.LastRefresh", "Last refresh"), RefreshText()));
            rows.Add(Value(Loc("Settings.Diagnostics.RateLimit", "Rate limit"), RateLimitText()));
        }

        rows.Add(ExportRow());
        return SettingsUi.Rows([.. rows]);
    }

    private string UnavailableText() => snapshot?.Availability switch
    {
        DiagnosticsAvailability.NoSnapshot =>
            Loc("Settings.Diagnostics.NoSnapshot", "Provider status is not available yet."),
        DiagnosticsAvailability.NoServices =>
            Loc("Settings.Diagnostics.NoServices", "Diagnostic services are not available in this build."),
        _ => Loc("Settings.Diagnostics.NoData", "No diagnostic data is available.")
    };

    private string ProviderText()
    {
        if (snapshot!.Providers.Count == 0)
        {
            return Loc("Settings.Diagnostics.NoProviders", "No providers are connected on this PC.");
        }

        return string.Join(
            "\n",
            snapshot.Providers.Select(provider => string.Format(
                CultureInfo.CurrentCulture,
                Loc("Settings.Diagnostics.ProviderLine", "{0}: {1}, {2}"),
                provider.Name,
                provider.Connected
                    ? Loc("Settings.Diagnostics.Connected", "Connected")
                    : Loc("Settings.Diagnostics.NotConnected", "Not connected"),
                provider.SignedIn
                    ? Loc("Settings.Diagnostics.SignedIn", "Signed in")
                    : Loc("Settings.Diagnostics.NotSignedIn", "Not signed in"))));
    }

    private string RefreshText() => snapshot!.LastRefreshAt is { } at
        ? at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : Loc("Settings.Diagnostics.NeverRefreshed", "Not yet");

    private string RateLimitText() => snapshot!.RetryAfterSeconds is { } seconds && seconds > 0
        ? string.Format(
            CultureInfo.CurrentCulture,
            Loc("Settings.Diagnostics.RetryAfter", "Wait {0} s before retrying"),
            seconds)
        : Loc("Settings.Diagnostics.NoRateLimit", "No limit reported");

    private UIElement ExportRow()
    {
        var caption = Loc("Settings.Diagnostics.Export", "Export diagnostics…");
        var button = SettingsUi.Button(
            caption, Loc("Settings.Diagnostics.ExportHelp", "Save a redacted support bundle."));
        var status = SettingsUi.Error(string.Empty);
        AutomationProperties.SetName(status, Loc("Settings.Diagnostics.StatusName", "Diagnostics status"));

        var currentLog = log;
        if (currentLog is null)
        {
            button.IsEnabled = false;
            status.Text = Loc("Settings.Diagnostics.NoLog", "No diagnostic log is available in this build.");
            status.Visibility = Visibility.Visible;
        }

        button.Click += async (_, _) =>
        {
            if (currentLog is null)
            {
                return;
            }

            var handle = windowHandle();
            if (handle == 0)
            {
                status.Text = Loc("Settings.Diagnostics.NoWindow", "A window is needed before a file can be chosen.");
                status.Visibility = Visibility.Visible;
                return;
            }

            var picker = new FileSavePicker { SuggestedFileName = "hisingen-diagnostics" };
            picker.FileTypeChoices.Add(
                Loc("Settings.Diagnostics.FileType", "Zip"), new List<string> { ".zip" });
            InitializeWithWindow.Initialize(picker, handle);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            try
            {
                await Task.Run(() => DiagnosticExporter.Export(
                    file.Path, DiagnosticExportFormat.Zip, currentLog));
                status.Text = Loc("Settings.Diagnostics.Exported", "Diagnostics exported.");
            }
            catch (Exception exception)
            {
                StartupLog.Write("diagnostics-export", exception);
                status.Text = Loc("Settings.Diagnostics.Failed", "Diagnostics could not be exported.");
            }

            status.Visibility = Visibility.Visible;
        };

        return SettingsUi.Rows(
            SettingsUi.Row(
                caption, button,
                Loc("Settings.Diagnostics.ExportNote", "App log files, with identifiers and tokens removed.")),
            status);
    }

    private static TextBlock Value(string name, string text)
    {
        var block = SettingsUi.Label(text, "HisBodyTextStyle");
        AutomationProperties.SetName(block, name);
        return block;
    }

    private static string Loc(string key, string fallback) => SettingsUi.Loc(key, fallback);
}
