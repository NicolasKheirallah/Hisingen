using Hisingen.App.Platform;
using Windows.ApplicationModel.DataTransfer;

namespace Hisingen.App.Views.History;

/// <summary>
/// The Log page's clipboard hand-off. Formatting stays in the tested HistoryExporter. File saves
/// live in <see cref="LogExportFileService"/>, which names the reason a write failed and replaces
/// the picked file only after the whole export has been written.
/// </summary>
internal static class HistoryExportService
{
    public static Task<(bool Done, string? Error)> CopyAsync(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            var package = new DataPackage();
            package.SetText(content);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            return Task.FromResult<(bool, string?)>((true, null));
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-clipboard-copy", exception);
            return Task.FromResult<(bool, string?)>(
                (false, AppStrings.Get("LogSummaryCopyFailed", "The summary could not be copied.")));
        }
    }
}
