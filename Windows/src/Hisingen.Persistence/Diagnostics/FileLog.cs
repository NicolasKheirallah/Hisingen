using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hisingen.Domain;

namespace Hisingen.Persistence.Diagnostics;

/// <summary>Severity of one diagnostic line.</summary>
public enum FileLogLevel
{
    Info = 0,
    Warning = 1,
    Error = 2
}

/// <summary>
/// Append-only, size-capped, rotating text log. Every line passes through
/// <see cref="DiagnosticRedactor"/> before it reaches disk. Writes never throw: a failing
/// disk drops the line and the caller carries on.
/// </summary>
/// <remarks>
/// Files are <c>hisingen.log</c>, then <c>hisingen.log.1</c> (newest rotated) up to
/// <c>hisingen.log.N</c>. Each write opens the file briefly, so several processes can
/// append. Rotation is only safe within one process; a rotation that races another process
/// may drop a line but never throws.
/// </remarks>
public sealed class FileLog
{
    public const string BaseFileName = "hisingen.log";
    public const long DefaultMaxFileBytes = 1024 * 1024;
    public const int DefaultRotatedFileCount = 4;

    /// <summary>Longest single entry written; anything beyond is cut and marked.</summary>
    private const int MaxEntryCharacters = 8_192;
    private const string Truncated = "...[truncated]";

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly Regex ControlCharacters = new(
        @"[\x00-\x08\x0B\x0C\x0E-\x1F]",
        RegexOptions.CultureInvariant);

    private static readonly Regex BearerSecret = new(
        @"(?i)(\bbearer\s+)[A-Za-z0-9._~+/=-]{8,}",
        RegexOptions.CultureInvariant);

    private static readonly Regex AbsolutePath = new(
        @"(?<![A-Za-z0-9./])(?:[A-Za-z]:[\\/]|\\\\[^\\/\s]+\\[^\\/\s]+\\|/(?!/))(?:[^\\/\s:]+[\\/])*[^\\/\s:]*",
        RegexOptions.CultureInvariant);

    private static readonly Regex StackSourceLocation = new(
        @"(?<prefix>\bin\s+)(?<path>(?:[A-Za-z]:[\\/]|\\\\|/(?!/)).*?)(?<line>:line\s+\d+)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex OAuthCodeQuery = new(
        @"(?i)([?&]code=)[^&\s,;]+",
        RegexOptions.CultureInvariant);

    private static readonly Regex KeyedSecret = new(
        // Consume a backslash unless it starts an escaped newline marker, so a secret containing
        // one is still masked while the "\\n" marker itself stays visible in the saved line.
        @"(?i)((?:access_|refresh_|id_)?token|password|client_secret|api[_-]?key|(?:oauth|authorization|device)[_-]?code|code[_-]?verifier)([""']?\s*[:=]\s*[""']?)(?:\\(?![rn])|[^\s""',;}\\])+",
        RegexOptions.CultureInvariant);

    private readonly object gate = new();
    private readonly long maxFileBytes;
    private readonly int rotatedFileCount;

    /// <param name="directory">Folder that holds the log files. Created on first write.</param>
    /// <param name="maxFileBytes">Size at which the current file rotates. At least 1024.</param>
    /// <param name="rotatedFileCount">How many rotated files to keep beside the current one.</param>
    public FileLog(string directory,
                   long maxFileBytes = DefaultMaxFileBytes,
                   int rotatedFileCount = DefaultRotatedFileCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFileBytes, 1024L);
        ArgumentOutOfRangeException.ThrowIfNegative(rotatedFileCount);

        LogDirectory = Path.GetFullPath(directory);
        this.maxFileBytes = maxFileBytes;
        this.rotatedFileCount = rotatedFileCount;
    }

    /// <summary>Folder that holds the log files.</summary>
    public string LogDirectory { get; }

    /// <summary>Path of the file currently being written.</summary>
    public string FilePath => Path.Combine(LogDirectory, BaseFileName);

    /// <summary>
    /// Deletes the current file and every rotated sibling. Returns how many files were removed.
    /// Deleting is part of a reader-requested local-data erase, so an I/O failure is reported
    /// rather than swallowed the way a failed append is.
    /// </summary>
    public int EraseAll()
    {
        lock (gate)
        {
            var removed = 0;
            for (var index = rotatedFileCount; index >= 1; index--)
            {
                removed += DeleteIfPresent(RotatedPath(index));
            }

            return removed + DeleteIfPresent(FilePath);
        }
    }

    private static int DeleteIfPresent(string path)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        File.Delete(path);
        return 1;
    }

    public void Info(string category, string message) =>
        Write(FileLogLevel.Info, category, message, null);

    public void Warning(string category, string message, Exception? exception = null) =>
        Write(FileLogLevel.Warning, category, message, exception);

    public void Error(string category, string message, Exception? exception = null) =>
        Write(FileLogLevel.Error, category, message, exception);

    /// <summary>
    /// Appends one entry. Never throws. The exception, when given, is written with its
    /// stack trace on the same line, so one entry stays one line.
    /// </summary>
    public void Write(FileLogLevel level, string category, string message, Exception? exception = null)
    {
        try
        {
            var text = new StringBuilder()
                .Append(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture))
                .Append(' ')
                .Append(LevelName(level))
                .Append(" [")
                .Append(category ?? string.Empty)
                .Append("] ")
                .Append(message ?? string.Empty);
            if (exception is not null)
            {
                text.Append(" | ").Append(exception.ToString());
            }

            var line = SanitizeLine(text.ToString());
            if (line.Length > MaxEntryCharacters)
            {
                line = line.Substring(0, MaxEntryCharacters - Truncated.Length) + Truncated;
            }
            var bytes = Utf8.GetBytes(line + Environment.NewLine);

            lock (gate)
            {
                Directory.CreateDirectory(LogDirectory);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length + bytes.Length > maxFileBytes)
                {
                    Rotate();
                }

                using var stream = new FileStream(
                    FilePath,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        catch (Exception)
        {
            // Logging must never take the app down. The line is dropped.
        }
    }

    /// <summary>
    /// Existing log files, oldest first, so a reader sees entries in time order. Empty when
    /// nothing has been written yet.
    /// </summary>
    public IReadOnlyList<string> LogFiles()
    {
        var files = new List<string>();
        for (var index = rotatedFileCount; index >= 1; index--)
        {
            var rotated = RotatedPath(index);
            if (File.Exists(rotated))
            {
                files.Add(rotated);
            }
        }
        if (File.Exists(FilePath))
        {
            files.Add(FilePath);
        }
        return files;
    }

    /// <summary>
    /// Scrubs one line for disk or export: escapes line breaks, removes control characters,
    /// masks VIN-shaped tokens and masks bearer tokens and keyed secrets. Idempotent.
    /// </summary>
    internal static string SanitizeLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var escaped = text
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
        var cleaned = ControlCharacters.Replace(escaped, "?");
        var masked = DiagnosticRedactor.RedactVins(cleaned);
        masked = StackSourceLocation.Replace(masked, "${prefix}[path]${line}");
        masked = AbsolutePath.Replace(masked, "[path]");
        masked = OAuthCodeQuery.Replace(masked, "$1<redacted>");
        masked = BearerSecret.Replace(masked, "$1<redacted>");
        // The structured parser consumes complete quoted, escaped and JSON values. Keeping the
        // established regex after it preserves compatibility for older unquoted spellings if the
        // parser cannot classify a value.
        masked = DiagnosticRedaction.RedactCredentialValues(masked, "<redacted>");
        return KeyedSecret.Replace(masked, "$1$2<redacted>");
    }

    /// <summary>Shifts files by one slot. Must be called while holding <see cref="gate"/>.</summary>
    private void Rotate()
    {
        if (rotatedFileCount == 0)
        {
            File.Delete(FilePath);
            return;
        }

        var oldest = RotatedPath(rotatedFileCount);
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }
        for (var index = rotatedFileCount - 1; index >= 1; index--)
        {
            var from = RotatedPath(index);
            if (File.Exists(from))
            {
                File.Move(from, RotatedPath(index + 1), overwrite: true);
            }
        }
        File.Move(FilePath, RotatedPath(1), overwrite: true);
    }

    private string RotatedPath(int index) => Path.Combine(LogDirectory, BaseFileName + "." + index.ToString(CultureInfo.InvariantCulture));

    private static string LevelName(FileLogLevel level) => level switch
    {
        FileLogLevel.Warning => "WARN",
        FileLogLevel.Error => "ERROR",
        _ => "INFO",
    };
}
