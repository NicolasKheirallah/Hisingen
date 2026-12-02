using Hisingen.App.Platform;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Hisingen.App.Views.History;

/// <summary>
/// The only place the Log page touches the file system or clipboard for an export. Formatting stays
/// in the tested HistoryExporter; this service only asks the reader where the bytes should go.
/// </summary>
internal static class HistoryExportService
{
    public static async Task<(bool Done, string? Error)> SaveAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        string content)
    {
        if (windowHandle == 0)
        {
            return (false, AppStrings.Get(
                "LogExportNoWindow", "A window is needed before a file can be chosen."));
        }

        try
        {
            var picker = new FileSavePicker { SuggestedFileName = suggestedFileName };
            picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { fileExtension });
            InitializeWithWindow.Initialize(picker, windowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return (false, null);
            }

            await FileIO.WriteTextAsync(file, content);
            return (true, null);
        }
        catch (Exception)
        {
            // An async void caller cannot recover; every failure becomes a reported notice.
            return (false, AppStrings.Get("LogExportFailed", "The file could not be written."));
        }
    }

    public static Task<(bool Done, string? Error)> CopyAsync(string content)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(content);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            return Task.FromResult<(bool, string?)>((true, null));
        }
        catch (Exception)
        {
            return Task.FromResult<(bool, string?)>(
                (false, AppStrings.Get("LogSummaryCopyFailed", "The summary could not be copied.")));
        }
    }
}
