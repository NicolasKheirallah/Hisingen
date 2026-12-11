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
        string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return SaveAsync(windowHandle, suggestedFileName, fileTypeLabel, fileExtension,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
    }

    /// <summary>
    /// Streams text straight to the picked file without materialising the document. The picked
    /// file is not opened until the delegate writes its first bytes, and the delegate runs on a
    /// thread-pool thread, so an audited writer (which audits every row before writing any of
    /// it) leaves the picked file untouched when a later row is blocked, and a cancelled picker
    /// returns before the delegate is invoked or any file is opened. Encoding matches
    /// <see cref="SaveTextAsync"/>: UTF-8 without a BOM.
    /// </summary>
    public static async Task<(bool Done, string? Error)> SaveTextStreamingAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        Action<TextWriter> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var (file, error) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (file is null)
        {
            return (false, error);
        }

        try
        {
            var deferred = new DeferredStorageFileStream(file);
            await Task.Run(() =>
            {
                using var writer = new StreamWriter(deferred, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                write(writer);
                writer.Flush();
            });
            return (true, null);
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
        catch (IOException)
        {
            return (false, DiskMessage());
        }
        catch (Exception)
        {
            return (false, Text("LogExportFailed", "The export could not be written."));
        }
    }

    // Opens the picked StorageFile only when the first bytes are written. An audited delegate
    // produces nothing until its audit has passed, so a blocked export never truncates the
    // file the reader chose. The delegate runs under Task.Run, so blocking here on the WinRT
    // open cannot deadlock a UI synchronization context.
    private sealed class DeferredStorageFileStream(StorageFile file) : Stream
    {
        private Stream? inner;

        private Stream Inner => inner ??= file.OpenStreamForWriteAsync().GetAwaiter().GetResult();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner?.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => Inner.Write(buffer);

        public override void WriteByte(byte value) => Inner.WriteByte(value);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner?.Dispose();
                inner = null;
            }

            base.Dispose(disposing);
        }
    }

    public static async Task<(bool Done, string? Error)> SaveAsync(
        nint windowHandle,
        string suggestedFileName,
        string fileTypeLabel,
        string fileExtension,
        byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var (file, error) = await PickSaveFileAsync(
            windowHandle, suggestedFileName, fileTypeLabel, fileExtension);
        if (file is null)
        {
            return (false, error);
        }

        try
        {
            await FileIO.WriteBytesAsync(file, content);
            return (true, null);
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
        catch (IOException)
        {
            return (false, DiskMessage());
        }
        catch (Exception)
        {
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
