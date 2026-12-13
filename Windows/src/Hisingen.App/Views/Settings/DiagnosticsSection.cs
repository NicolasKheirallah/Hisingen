using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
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
public sealed record DiagnosticsProviderStatus(string Name, bool Connected, bool SignedIn)
{
    /// <summary>
    /// The provider line's connection truth, taken from the same account-health outcome the
    /// Accounts destination banners with (<c>ReadSettingsAccountHealth</c>): a provider is
    /// connected when any of its accounts is Connected or Connected read-only. Deriving this
    /// from fleet discovery instead read "Not connected" for an account whose banner said
    /// "Connected" whenever its cars were not (yet) in the discovered fleet.
    /// </summary>
    internal static DiagnosticsProviderStatus FromAccountHealth(
        string name, bool signedIn, IEnumerable<SettingsAccountHealthState> healths) =>
        new(name,
            healths.Any(state => state is SettingsAccountHealthState.Connected
                or SettingsAccountHealthState.ReadOnly),
            signedIn);
}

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
/// The Diagnostics destination: provider status, last refresh, rate limit, a redacted live API
/// log with a filter and clear action, and a redacted log export. Export runs off the UI thread
/// and reports failure instead of claiming a bundle exists.
/// </summary>
public sealed class DiagnosticsSection
{
    private readonly DiagnosticsSnapshot? snapshot;
    private readonly FileLog? log;
    private readonly Func<nint> windowHandle;
    private readonly Func<IReadOnlyList<string>>? apiLog;
    private readonly Action? clearApiLog;
    private readonly StackPanel entries = new() { Spacing = 4 };
    private readonly TextBlock count;
    private readonly TextBlock status;
    private readonly TextBox filter;

    public DiagnosticsSection(
        DiagnosticsSnapshot? snapshot,
        FileLog? log,
        Func<nint> windowHandle,
        Func<IReadOnlyList<string>>? apiLog = null,
        Action? clearApiLog = null)
    {
        ArgumentNullException.ThrowIfNull(windowHandle);
        this.snapshot = snapshot;
        this.log = log;
        this.windowHandle = windowHandle;
        this.apiLog = apiLog;
        this.clearApiLog = clearApiLog;

        count = SettingsUi.Label(string.Empty, "HisLabelTextStyle", muted: true);
        status = SettingsUi.Error(string.Empty);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        filter = SettingsUi.TextBox(
            SettingsUi.Loc("Settings.Diagnostics.Filter", "Filter log"), string.Empty, 260);
        filter.PlaceholderText = SettingsUi.Loc(
            "Settings.Diagnostics.FilterPlaceholder", "Endpoint, status or provider");
        filter.TextChanged += (_, _) => RebuildLog();
    }

    private UIElement? built;

    /// <summary>
    /// Built once. The filter box and the log list are single instances, so a second build would
    /// try to parent them under two panels.
    /// </summary>
    public UIElement Content => built ??= Build();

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

        rows.Add(SettingsUi.Label(
            Loc("Settings.Diagnostics.ApiLog", "API log"), "HisBodyTextStyle"));
        rows.Add(SettingsUi.Label(
            Loc("Settings.Diagnostics.ApiLogNote",
                "Read-only and redacted. Tokens, addresses, coordinates and request bodies never appear here."),
            "HisLabelTextStyle", muted: true));
        rows.Add(SettingsUi.Row(
            Loc("Settings.Diagnostics.Filter", "Filter log"), filter));
        rows.Add(LogPanel());
        rows.Add(ClearRow());
        rows.Add(ExportRow());
        RebuildLog();
        return SettingsUi.Rows([.. rows]);
    }

    private UIElement LogPanel()
    {
        var scroll = new ScrollViewer
        {
            MaxHeight = 260,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = entries
        };
        AutomationProperties.SetName(scroll, Loc("Settings.Diagnostics.ApiLog", "API log"));
        return SettingsUi.Stack(scroll, count);
    }

    private UIElement ClearRow()
    {
        var caption = Loc("Settings.Diagnostics.Clear", "Clear log");
        var button = SettingsUi.Button(
            caption,
            Loc("Settings.Diagnostics.ClearHelp",
                "Ask the host to remove the current API log entries. Nothing else is erased."));
        if (clearApiLog is null)
        {
            button.IsEnabled = false;
        }

        button.Click += (_, _) =>
        {
            if (clearApiLog is null)
            {
                status.Text = Loc("Settings.Diagnostics.ClearUnavailable",
                    "Clearing the host API log is not available in this build.");
                status.Visibility = Visibility.Visible;
                return;
            }

            try
            {
                clearApiLog();
                status.Text = Loc("Settings.Diagnostics.Cleared", "The API log was cleared.");
                RebuildLog();
            }
            catch (Exception exception)
            {
                StartupLog.Write("diagnostics-api-log-clear", exception);
                status.Text = Loc("Settings.Diagnostics.ClearFailed",
                    "The API log could not be cleared.");
            }

            status.Visibility = Visibility.Visible;
        };

        return SettingsUi.Row(caption, button,
            Loc("Settings.Diagnostics.ClearNote",
                "Removes redacted request lines only. Cached readings and history are untouched."));
    }

    private void RebuildLog()
    {
        entries.Children.Clear();
        // The live redacted ring is authoritative: the host-supplied list is a snapshot
        // taken when services were attached, so preferring it can freeze this inspector
        // on stale lines. Fall back to the supplied lines only when no ring is installed.
        var lines = ApiRequestLog.Current?.Lines ?? apiLog?.Invoke() ?? Array.Empty<string>();

        var filtered = VisibleLines(lines, filter.Text);
        if (filtered.Length == 0)
        {
            entries.Children.Add(SettingsUi.Label(
                lines.Count == 0
                    ? Loc("Settings.Diagnostics.NoApiLog", "No API log entries are available.")
                    : Loc("Settings.Diagnostics.NoMatchingLog", "No log entries match that filter."),
                "HisLabelTextStyle", muted: true));
        }
        else
        {
            foreach (var line in filtered)
            {
                entries.Children.Add(SettingsUi.Label(line, "HisLabelTextStyle"));
            }
        }

        count.Text = string.Format(
            CultureInfo.CurrentCulture,
            Loc("Settings.Diagnostics.LogCount", "{0} of {1} log entries"),
            filtered.Length,
            lines.Count);
    }

    /// <summary>
    /// The lines the inspector shows. Each passes through the VIN redactor even when its source
    /// claims to be redacted already, because a host-supplied list is not under this page's
    /// control, and the filter matches the redacted text so a search cannot confirm a hidden VIN.
    /// </summary>
    internal static string[] VisibleLines(IEnumerable<string> lines, string? query)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var needle = query?.Trim() ?? string.Empty;
        return lines
            .Select(line => DiagnosticRedactor.RedactVins(line))
            .Where(line => needle.Length == 0
                || line.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
            .TakeLast(200)
            .ToArray();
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
        var rowStatus = SettingsUi.Error(string.Empty);
        AutomationProperties.SetName(rowStatus, Loc("Settings.Diagnostics.StatusName", "Diagnostics status"));

        var currentLog = log;
        if (currentLog is null)
        {
            button.IsEnabled = false;
            rowStatus.Text = Loc("Settings.Diagnostics.NoLog", "No diagnostic log is available in this build.");
            rowStatus.Visibility = Visibility.Visible;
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
                rowStatus.Text = Loc("Settings.Diagnostics.NoWindow", "A window is needed before a file can be chosen.");
                rowStatus.Visibility = Visibility.Visible;
                return;
            }

            // The picker, the export and the status all run under one guard: a second press while
            // the first is open would otherwise open a second picker, and a picker fault would
            // escape this async handler.
            button.IsEnabled = false;
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "hisingen-diagnostics" };
                picker.FileTypeChoices.Add(
                    Loc("Settings.Diagnostics.FileType", "Zip"), new List<string> { ".zip" });
                InitializeWithWindow.Initialize(picker, handle);
                var file = await picker.PickSaveFileAsync();
                if (file is null)
                {
                    return;
                }

                var path = file.Path;
                await Task.Run(() => DiagnosticExporter.Export(path, DiagnosticExportFormat.Zip, currentLog));
                rowStatus.Text = Loc("Settings.Diagnostics.Exported", "Diagnostics exported.");
            }
            catch (Exception exception)
            {
                StartupLog.Write("diagnostics-export", exception);
                rowStatus.Text = Loc("Settings.Diagnostics.Failed", "Diagnostics could not be exported.");
            }
            finally
            {
                button.IsEnabled = true;
            }

            rowStatus.Visibility = Visibility.Visible;
        };

        return SettingsUi.Rows(
            SettingsUi.Row(
                caption, button,
                Loc("Settings.Diagnostics.ExportNote", "App log files, with identifiers and tokens removed.")),
            rowStatus);
    }

    private static TextBlock Value(string name, string text)
    {
        var block = SettingsUi.Label(text, "HisBodyTextStyle");
        AutomationProperties.SetName(block, name);
        return block;
    }

    private static string Loc(string key, string fallback) => SettingsUi.Loc(key, fallback);
}
