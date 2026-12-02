using System.Globalization;
using System.Text;

namespace Hisingen.Persistence.Diagnostics;

/// <summary>A small, best-effort local log with a single bounded rotated file.</summary>
public static class DiagnosticFileLog
{
    public const long MaximumFileBytes = 256 * 1024;
    private const int MaximumLineCharacters = 1024;
    private static readonly object Gate = new();

    /// <summary>
    /// Appends one sanitized record and keeps the current and previous files within the size
    /// limit. Returns false for path, permission, or I/O failures and never throws.
    /// </summary>
    public static bool TryAppend(string path, string stage, Exception? exception)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var safeStage = DiagnosticRedaction.SingleLine(stage);
            var type = exception?.GetType().Name ?? "UnknownException";
            var message = DiagnosticRedaction.SingleLine(exception?.Message);
            var line = string.Create(CultureInfo.InvariantCulture,
                $"{DateTimeOffset.UtcNow:O} {safeStage}: {type}: {message}");
            if (line.Length > MaximumLineCharacters)
            {
                line = line[..MaximumLineCharacters];
            }

            var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
            if (bytes.LongLength >= MaximumFileBytes)
            {
                return false;
            }

            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(directory))
            {
                return false;
            }

            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                if (File.Exists(fullPath) && new FileInfo(fullPath).Length + bytes.LongLength > MaximumFileBytes)
                {
                    File.Move(fullPath, fullPath + ".1", overwrite: true);
                }

                using var stream = new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(bytes);
            }

            return true;
        }
        catch (Exception)
        {
            // Logging is a last resort and must never turn a recoverable failure into a crash.
            return false;
        }
    }
}
