using System.Text;
using Hisingen.App.Platform;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Hisingen.App.Views.History;

/// <summary>
/// The Log page's file picker and writer. Every failure keeps its own actionable reason: a denied
/// folder, a missing folder, a full disk and a cancelled picker are not one anonymous sentence.
/// </summary>
internal static class LogExportFileService
{
    public static Task<(bool Done, string? Error)> SaveTextAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        string content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return SaveAsync(windowHandle, suggestedFileName, fileTypeLabel, fileExtension,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content),
            cancellationToken);
    }

    /// <summary>
    /// Streams text to the picked file without materialising the document. The delegate runs on
    /// a thread-pool thread and writes to a hidden file beside the destination, which replaces the
    /// picked file only when the delegate has finished. An audited writer (which audits every row
    /// before writing any of it) that blocks a later row therefore leaves the picked file
    /// untouched, a cancelled picker returns before the delegate is invoked, and a cancelled
    /// token discards the partial file. Encoding matches <see cref="SaveTextAsync"/>: UTF-8
    /// without a BOM.
    /// </summary>
    public static async Task<(bool Done, string? Error)> SaveTextStreamingAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        Action<TextWriter> write,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        var (file, error) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (file is null)
        {
            return (false, error);
        }

        return await WriteAsync(file, cancellationToken, stream =>
        {
            using var writer = new StreamWriter(
                stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
            write(writer);
            writer.Flush();
        });
    }

    public static async Task<(bool Done, string? Error)> SaveAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var (file, error) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (file is null)
        {
            return (false, error);
        }

        return await WriteAsync(file, cancellationToken,
            stream => stream.Write(content, 0, content.Length));
    }

    private static async Task<(bool Done, string? Error)> WriteAsync(
        StorageFile file, CancellationToken cancellationToken, Action<Stream> write)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(file.Path))
            {
                // A picked item without a file-system path (a provider that only hands out a
                // stream) cannot take a same-folder replace; the stream is written in one pass.
                using var buffer = new MemoryStream();
                await Task.Run(() => write(buffer), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await FileIO.WriteBytesAsync(file, buffer.ToArray());
            }
            else
            {
                var path = file.Path;
                await Task.Run(() => AtomicExportFile.Write(path, write, cancellationToken), cancellationToken);
            }

            return (true, null);
        }
        catch (OperationCanceledException)
        {
            return (false, null);
        }
        catch (UnauthorizedAccessException)
        {
            return (false, DeniedMessage());
        }
        catch (DirectoryNotFoundException)
        {
            return (false, FolderMessage());
        }
        catch (FileNotFoundException)
        {
            return (false, FolderMessage());
        }
        catch (PathTooLongException)
        {
            return (false, Text("LogExportPathTooLong",
                "That file name is too long for the chosen folder. Choose a shorter name."));
        }
        catch (IOException exception)
        {
            StartupLog.Write("log-export-write", exception);
            return (false, DiskMessage());
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-export-write", exception);
            return (false, Text("LogExportFailed", "The export could not be written."));
        }
    }

    /// <summary>Chooses a path for an action another host service owns, such as a full backup.</summary>
    public static async Task<(string? Path, string? Error)> PickSavePathAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension)
    {
        var (file, error) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        return (file?.Path, error);
    }

    private static async Task<(StorageFile? File, string? Error)> PickSaveFileAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension)
    {
        if (windowHandle == 0)
        {
            return (null, Text("LogExportNoWindow", "A window is needed before a file can be chosen."));
        }

        try
        {
            var picker = new FileSavePicker { SuggestedFileName = suggestedFileName };
            picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { fileExtension });
            InitializeWithWindow.Initialize(picker, windowHandle);
            return (await picker.PickSaveFileAsync(), null);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, DeniedMessage());
        }
        catch (DirectoryNotFoundException)
        {
            return (null, FolderMessage());
        }
        catch (IOException)
        {
            return (null, DiskMessage());
        }
        catch (OperationCanceledException)
        {
            return (null, null);
        }
        catch (Exception)
        {
            return (null, Text("LogExportPickerFailed",
                "The file picker could not open. Try again."));
        }
    }

    private static string DeniedMessage() => Text("LogExportAccessDenied",
        "Hisingen is not allowed to write there. Choose a folder you can save to, or check the file's permissions.");

    private static string FolderMessage() => Text("LogExportFolderMissing",
        "That folder is no longer available. Choose another folder and try again.");

    private static string DiskMessage() => Text("LogExportWriteFailed",
        "Windows could not write the file. Check free disk space and whether the file is open in another app.");

    private static string Text(string key, string fallback) => AppStrings.Get(key, fallback);
}
