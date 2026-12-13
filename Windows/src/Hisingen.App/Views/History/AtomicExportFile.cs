using Hisingen.App.Platform;

namespace Hisingen.App.Views.History;

/// <summary>
/// Writes an export so the file the reader chose is either the old file or the complete new one.
/// The bytes go to a hidden file beside the destination and replace it only after the writer has
/// finished and the caller has not cancelled. A failed or cancelled write deletes the partial
/// file and leaves the destination untouched.
/// </summary>
internal static class AtomicExportFile
{
    public static void Write(
        string destinationPath,
        Action<Stream> write,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(write);
        cancellationToken.ThrowIfCancellationRequested();

        var destination = Path.GetFullPath(destinationPath);
        var folder = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException(message: null, nameof(destinationPath));
        var temporary = Path.Combine(
            folder,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    public static void WriteAllBytes(
        string destinationPath, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        Write(destinationPath, stream => stream.Write(content, 0, content.Length), cancellationToken);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write("export-partial-delete", exception);
        }
    }
}
