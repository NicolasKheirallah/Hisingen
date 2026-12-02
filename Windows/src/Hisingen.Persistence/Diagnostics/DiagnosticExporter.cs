using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Hisingen.Persistence.Diagnostics;

/// <summary>Container a diagnostic bundle is written in.</summary>
public enum DiagnosticExportFormat
{
    /// <summary>A zip archive: <c>diagnostics.txt</c> plus one entry per log file under <c>logs/</c>.</summary>
    Zip = 0,

    /// <summary>One plain text file with the report followed by each log file.</summary>
    Text = 1
}

/// <summary>
/// Writes a redacted support bundle to a user-chosen location. Every line, including the
/// metadata, passes through <see cref="FileLog.SanitizeLine"/>, which uses
/// <c>DiagnosticRedactor</c>. The bundle is written to a temporary file in the destination
/// folder and moved into place only when complete.
/// </summary>
public static class DiagnosticExporter
{
    public const string ReportEntryName = "diagnostics.txt";
    public const string LogFolderName = "logs";

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Exports the log and metadata to <paramref name="destinationPath"/> and returns its full path.
    /// Unlike logging, export reports failure: it throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when the bundle cannot be written, and the
    /// caller shows the error. Run it off the UI thread.
    /// </summary>
    /// <param name="destinationPath">Full path of the bundle, including its extension.</param>
    /// <param name="format">Zip or plain text.</param>
    /// <param name="log">The log whose files are exported.</param>
    /// <param name="metadata">Extra key and value pairs for the report, such as app version. Written sorted by key.</param>
    public static string Export(
        string destinationPath,
        DiagnosticExportFormat format,
        FileLog log,
        IReadOnlyDictionary<string, string>? metadata = null,
        DateTimeOffset? exportedAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(log);

        var destination = Path.GetFullPath(destinationPath);
        var folder = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("The destination needs a folder.", nameof(destinationPath));
        Directory.CreateDirectory(folder);

        var logFiles = log.LogFiles();
        var report = BuildReport(logFiles.Count, metadata, exportedAt ?? DateTimeOffset.UtcNow);
        var temporary = Path.Combine(
            folder,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".partial");

        try
        {
            if (format == DiagnosticExportFormat.Zip)
            {
                WriteZip(temporary, report, logFiles);
            }
            else
            {
                WriteText(temporary, report, logFiles);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }

        return destination;
    }

    private static List<string> BuildReport(
        int logFileCount,
        IReadOnlyDictionary<string, string>? metadata,
        DateTimeOffset exportedAt)
    {
        var lines = new List<string>
        {
            "Hisingen for Windows diagnostic export",
            "exportedAt: " + exportedAt.ToString("O", CultureInfo.InvariantCulture),
            "logFiles: " + logFileCount.ToString(CultureInfo.InvariantCulture),
            "redactionNote: VIN-shaped identifiers are replaced with [vin]. Bearer tokens, passwords, and token or key values are replaced with <redacted>.",
        };

        if (metadata is not null)
        {
            foreach (var pair in metadata.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                lines.Add(FileLog.SanitizeLine(pair.Key) + ": " + FileLog.SanitizeLine(pair.Value));
            }
        }

        return lines;
    }

    private static void WriteZip(string path, IReadOnlyList<string> report, IReadOnlyList<string> logFiles)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);

        var reportEntry = archive.CreateEntry(ReportEntryName, CompressionLevel.Optimal);
        using (var writer = new StreamWriter(reportEntry.Open(), Utf8))
        {
            WriteLines(writer, report);
        }

        foreach (var file in logFiles)
        {
            var entry = archive.CreateEntry(LogFolderName + "/" + Path.GetFileName(file), CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), Utf8);
            WriteSanitizedLog(file, writer);
        }
    }

    private static void WriteText(string path, IReadOnlyList<string> report, IReadOnlyList<string> logFiles)
    {
        using var writer = new StreamWriter(path, append: false, Utf8);
        WriteLines(writer, report);
        foreach (var file in logFiles)
        {
            writer.WriteLine();
            writer.WriteLine("== " + LogFolderName + "/" + Path.GetFileName(file) + " ==");
            WriteSanitizedLog(file, writer);
        }
    }

    private static void WriteLines(TextWriter writer, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            writer.WriteLine(line);
        }
    }

    /// <summary>
    /// Copies a log file line by line with redaction. Opens it for shared reading so a
    /// running app can keep appending. An unreadable file becomes one marker line.
    /// </summary>
    private static void WriteSanitizedLog(string path, TextWriter writer)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                writer.WriteLine(FileLog.SanitizeLine(line));
            }
        }
        catch (IOException ex)
        {
            writer.WriteLine("<unreadable: " + FileLog.SanitizeLine(ex.Message) + ">");
        }
        catch (UnauthorizedAccessException ex)
        {
            writer.WriteLine("<unreadable: " + FileLog.SanitizeLine(ex.Message) + ">");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // The temporary file is harmless and hidden; leave it rather than mask the cause.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }
}
