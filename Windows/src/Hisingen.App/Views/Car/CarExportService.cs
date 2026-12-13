using System.Text;
using Hisingen.App.Platform;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Hisingen.App.Views.Car;

/// <summary>The three terminal outcomes of a save or folder export. A cancel is not a failure.</summary>
public enum CarExportOutcome
{
    Saved,
    Cancelled,
    Failed
}

/// <summary>What the export did, and why when it failed. Every failure carries a readable error.</summary>
public readonly record struct CarExportResult(CarExportOutcome Outcome, string? Error = null)
{
    public static CarExportResult Saved => new(CarExportOutcome.Saved);
    public static CarExportResult Cancelled => new(CarExportOutcome.Cancelled);
    public static CarExportResult Failed(string error) => new(CarExportOutcome.Failed, error);
    public bool Done => Outcome == CarExportOutcome.Saved;
}

/// <summary>
/// The only place the Car page touches the file system or share sheet. Formatting and file
/// contents stay in the tested Domain builders; this service asks the reader where they go.
/// </summary>
internal static class CarExportService
{
    public static async Task<CarExportResult> SaveTextAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        string content)
    {
        if (windowHandle == 0)
        {
            return CarExportResult.Failed(AppStrings.Get("Parity.CarExportWindowFile", "A window is needed before a file can be chosen."));
        }

        var (file, pickerError) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (pickerError is not null)
        {
            return CarExportResult.Failed(pickerError);
        }

        if (file is null)
        {
            return CarExportResult.Cancelled;
        }

        try
        {
            await WriteAtomicAsync(file, new UTF8Encoding(false).GetBytes(content));
            return CarExportResult.Saved;
        }
        catch (Exception)
        {
            return CarExportResult.Failed(AppStrings.Get("Parity.CarExportWriteFailed", "The file could not be written."));
        }
    }

    public static async Task<CarExportResult> SaveBytesAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        byte[] content)
    {
        if (windowHandle == 0)
        {
            return CarExportResult.Failed(AppStrings.Get("Parity.CarExportWindowFile", "A window is needed before a file can be chosen."));
        }

        var (file, pickerError) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (pickerError is not null)
        {
            return CarExportResult.Failed(pickerError);
        }

        if (file is null)
        {
            return CarExportResult.Cancelled;
        }

        try
        {
            await WriteAtomicAsync(file, content);
            return CarExportResult.Saved;
        }
        catch (Exception)
        {
            return CarExportResult.Failed(AppStrings.Get("Parity.CarExportWriteFailed", "The file could not be written."));
        }
    }

    /// <summary>Creates the handover folder inside the chosen destination; an existing name gets a suffix.</summary>
    public static async Task<CarExportResult> ExportFolderAsync(
        nint windowHandle,
        CarHandoverPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (windowHandle == 0)
        {
            return CarExportResult.Failed(AppStrings.Get("Parity.CarExportWindowFolder", "A window is needed before a folder can be chosen."));
        }

        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, windowHandle);
            var destination = await picker.PickSingleFolderAsync();
            if (destination is null)
            {
                return CarExportResult.Cancelled;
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

            return CarExportResult.Saved;
        }
        catch (Exception)
        {
            return CarExportResult.Failed(AppStrings.Get("Parity.CarExportHandoverFailed", "The handover folder could not be written."));
        }
    }

    public static (bool Done, string? Error) Share(string title, string text, nint windowHandle)
    {
        var payload = new Hisingen.Persistence.Export.SharePayload(title, text, IncludesPreciseLocation: false);
        return ShareService.Share(payload, windowHandle);
    }

    /// <summary>
    /// Replaces the chosen file only once the new bytes are complete. A picked file with no
    /// file-system path falls back to the storage API.
    /// </summary>
    private static async Task WriteAtomicAsync(StorageFile file, byte[] content)
    {
        if (string.IsNullOrWhiteSpace(file.Path))
        {
            await FileIO.WriteBytesAsync(file, content);
            return;
        }

        await Task.Run(() => AtomicExportFile.WriteAllBytes(file.Path, content));
    }

    private static async Task<(StorageFile? File, string? Error)> PickSaveFileAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension)
    {
        if (windowHandle == 0)
        {
            return (null, AppStrings.Get("Parity.CarExportWindowFile", "A window is needed before a file can be chosen."));
        }

        try
        {
            var picker = new FileSavePicker { SuggestedFileName = suggestedFileName };
            picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { fileExtension });
            InitializeWithWindow.Initialize(picker, windowHandle);
            return (await picker.PickSaveFileAsync(), null);
        }
        catch (Exception)
        {
            return (null, AppStrings.Get("Parity.CarExportPickerFailed", "The file picker could not be opened."));
        }
    }
}
