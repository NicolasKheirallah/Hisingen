using Hisingen.App.Platform;
using Hisingen.Domain;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Hisingen.App.Views.Car;

/// <summary>
/// The only place the Car page touches the file system or share sheet. Formatting and file
/// contents stay in the tested Domain builders; this service asks the reader where they go.
/// </summary>
internal static class CarExportService
{
    public static async Task<(bool Done, string? Error)> SaveTextAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        string content)
    {
        var file = await PickSaveFileAsync(windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (file is null)
        {
            return (false, null);
        }

        try
        {
            await FileIO.WriteTextAsync(file, content);
            return (true, null);
        }
        catch (Exception)
        {
            return (false, "The file could not be written.");
        }
    }

    public static async Task<(bool Done, string? Error)> SaveBytesAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        byte[] content)
    {
        var file = await PickSaveFileAsync(windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (file is null)
        {
            return (false, null);
        }

        try
        {
            await FileIO.WriteBytesAsync(file, content);
            return (true, null);
        }
        catch (Exception)
        {
            return (false, "The file could not be written.");
        }
    }

    /// <summary>Creates the handover folder inside the chosen destination; an existing name gets a suffix.</summary>
    public static async Task<(bool Done, string? Error)> ExportFolderAsync(
        nint windowHandle,
        CarHandoverPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (windowHandle == 0)
        {
            return (false, "A window is needed before a folder can be chosen.");
        }

        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, windowHandle);
            var destination = await picker.PickSingleFolderAsync();
            if (destination is null)
            {
                return (false, null);
            }

            var folder = await destination.CreateFolderAsync(
                pack.FolderName, CreationCollisionOption.GenerateUniqueName);
            try
            {
                foreach (var file in pack.Files)
                {
                    var target = await folder.CreateFileAsync(
                        file.Name, CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(target, file.Contents);
                }
            }
            catch (Exception)
            {
                // A half-written folder would look like a complete handover. Remove it.
                try
                {
                    await folder.DeleteAsync();
                }
                catch (Exception)
                {
                    // The failure is already reported; a cleanup failure must not hide it.
                }

                throw;
            }

            return (true, null);
        }
        catch (Exception)
        {
            return (false, "The handover folder could not be written.");
        }
    }

    public static (bool Done, string? Error) Share(string title, string text, nint windowHandle)
    {
        var payload = new Hisingen.Persistence.Export.SharePayload(title, text, IncludesPreciseLocation: false);
        return ShareService.Share(payload, windowHandle);
    }

    private static async Task<StorageFile?> PickSaveFileAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension)
    {
        if (windowHandle == 0)
        {
            return null;
        }

        try
        {
            var picker = new FileSavePicker { SuggestedFileName = suggestedFileName };
            picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { fileExtension });
            InitializeWithWindow.Initialize(picker, windowHandle);
            return await picker.PickSaveFileAsync();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
