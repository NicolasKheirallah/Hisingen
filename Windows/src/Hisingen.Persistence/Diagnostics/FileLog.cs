using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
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
/// append. Append and rotation are serialized across processes sharing the directory by a
/// named mutex scoped to that directory, always taken gate-first (the in-process gate,
/// then the mutex) around check+rotate+append, so a rotation cannot race another process.
/// If the mutex is not taken within two seconds the line is dropped rather than stalling
/// the caller; if named mutexes are unavailable, the in-process gate alone applies.
/// </remarks>
public sealed class FileLog
{
    public const string BaseFileName = "hisingen.log";
    public const long DefaultMaxFileBytes = 1024 * 1024;
    public const int DefaultRotatedFileCount = 4;

    /// <summary>
    /// Name of the crash-dump subfolder beside the log files. The app's
    /// unhandled-exception hooks write thread-only minidumps there and keep only the
    /// newest few, and <see cref="EraseAll"/> removes the folder's contents along with
    /// the log files so no dump survives a reader-requested erase.
    /// </summary>
    public const string DumpsDirectoryName = "dumps";

    /// <summary>Longest single entry written; anything beyond is cut and marked.</summary>
    private const int MaxEntryCharacters = 8_192;
    private const string Truncated = "...[truncated]";

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>How long a write waits for another process to finish its log critical section.</summary>
    private static readonly TimeSpan CrossProcessLockTimeout = TimeSpan.FromSeconds(2);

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

    // Same charset and floor as DiagnosticRedaction's bare-token mask. A run only counts as a
    // token when it carries both letters and digits, so long words, dotted type names and pure
    // numbers in a log line stay readable.
    private static readonly Regex BareToken = new(
        @"[A-Za-z0-9_+./=-]{20,}",
        RegexOptions.CultureInvariant);

    private readonly object gate = new();
    private readonly long maxFileBytes;
    private readonly int rotatedFileCount;
    private readonly string crossProcessMutexName;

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
        crossProcessMutexName = "Hisingen.FileLog." + LockKeyFor(LogDirectory);
    }

    /// <summary>Folder that holds the log files.</summary>
    public string LogDirectory { get; }

    /// <summary>Path of the file currently being written.</summary>
    public string FilePath => Path.Combine(LogDirectory, BaseFileName);

    /// <summary>
    /// Deletes the current file, every rotated sibling and every file in the crash-dump
    /// subfolder. Returns how many files were removed.
    /// Deleting is part of a reader-requested local-data erase, so an I/O failure is reported
    /// rather than swallowed the way a failed append is.
    /// </summary>
    public int EraseAll()
    {
        lock (gate)
        {
            // Same gate-then-mutex order as Write: an erase must not race a rotation.
            if (TryAcquireCrossProcessLock(out var crossLock) == CrossProcessLockStatus.TimedOut)
            {
                throw new TimeoutException("Timed out waiting for the log lock; the log files were not erased.");
            }

            using (crossLock)
            {
                var removed = 0;
                for (var index = rotatedFileCount; index >= 1; index--)
                {
                    removed += DeleteIfPresent(RotatedPath(index));
                }

                return removed + DeleteIfPresent(FilePath) + DeleteDumpFiles();
            }
        }
    }

    /// <summary>
    /// Deletes every file in the crash-dump subfolder and returns how many were removed,
    /// leaving the log files themselves untouched. For reader-requested erases that clear
    /// settings without erasing the logs: a dump can carry process memory, so it must not
    /// survive one. The folder itself stays.
    /// </summary>
    public int EraseCrashDumps()
    {
        lock (gate)
        {
            // Same gate-then-mutex order as Write and EraseAll.
            if (TryAcquireCrossProcessLock(out var crossLock) == CrossProcessLockStatus.TimedOut)
            {
                throw new TimeoutException("Timed out waiting for the log lock; the crash dumps were not erased.");
            }

            using (crossLock)
            {
                return DeleteDumpFiles();
            }
        }
    }

    /// <summary>
    /// Deletes every file in the crash-dump subfolder and returns how many were removed.
    /// The folder itself stays; the dump hook recreates it when it is missing anyway.
    /// Must be called while holding <see cref="gate"/> and the cross-process lock.
    /// </summary>
    private int DeleteDumpFiles()
    {
        var dumps = Path.Combine(LogDirectory, DumpsDirectoryName);
        if (!Directory.Exists(dumps))
        {
            return 0;
        }

        var removed = 0;
        foreach (var dump in Directory.GetFiles(dumps))
        {
            removed += DeleteIfPresent(dump);
        }

        return removed;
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
                // Gate first, then the cross-process mutex: one ordering everywhere, so
                // same-process threads serialize on the gate and never contend on the
                // thread-affine mutex, while other processes wait on the mutex.
                if (TryAcquireCrossProcessLock(out var crossLock) == CrossProcessLockStatus.TimedOut)
                {
                    // The line is dropped rather than stalling the caller for another process;
                    // the type-only Debug note keeps that drop visible in a debug build without
                    // writing to the very log that is contended.
                    Debug.WriteLine("FileLog: write dropped (cross-process lock timeout)");
                    return;
                }

                using (crossLock)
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
        }
        catch (Exception writeError)
        {
            // Logging must never take the app down. The line is dropped; the type-only
            // Debug note (no message, which could carry the dropped payload) keeps a
            // persistently failing disk visible to a developer without recursing into
            // the log that just failed.
            Debug.WriteLine("FileLog: write dropped (" + writeError.GetType().Name + ")");
        }
    }

    /// <summary>
    /// Existing log files, oldest first, so a reader sees entries in time order. Empty when
    /// nothing has been written yet.
    /// </summary>
    public IReadOnlyList<string> LogFiles()
    {
        lock (gate)
        {
            // Same gate-then-mutex order as Write, so the listing is not taken mid-rotation.
            // On timeout the lock is the shared no-op and an unlocked snapshot is returned:
            // the exporter already tolerates a file rotating away while it reads.
            _ = TryAcquireCrossProcessLock(out var crossLock);
            using (crossLock)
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
        }
    }

    /// <summary>
    /// Scrubs one line for disk or export: escapes line breaks, removes control characters,
    /// masks VIN-shaped tokens, bearer tokens, keyed secrets and long unkeyed token-shaped
    /// values. Idempotent.
    /// </summary>
    internal static string SanitizeLine(string? text) => SanitizeLine(text, maskBareTokens: true);

    /// <param name="maskBareTokens">
    /// Whether the bare-token pass runs. The export audit's fixed-point check passes
    /// <see langword="false"/>: producer documents legitimately carry schema names and URLs
    /// that the bare pass would flag, and the audit's own opaque-token rule is its bare-token
    /// authority for producer content.
    /// </param>
    internal static string SanitizeLine(string? text, bool maskBareTokens)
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
        masked = KeyedSecret.Replace(masked, "$1$2<redacted>");
        return maskBareTokens
            ? BareToken.Replace(masked, match => IsBareToken(match) ? "<redacted>" : match.Value)
            : masked;
    }

    private static bool IsBareToken(Match match)
    {
        var hasLetter = false;
        var hasDigit = false;
        foreach (var character in match.Value)
        {
            if (character is >= '0' and <= '9')
            {
                hasDigit = true;
            }
            else if (character is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                hasLetter = true;
            }
        }

        return hasLetter && hasDigit;
    }

    private enum CrossProcessLockStatus
    {
        Acquired,
        Unavailable,
        TimedOut
    }

    /// <summary>Releases the cross-process mutex once; the shared no-op releases nothing.</summary>
    private sealed class CrossProcessLock : IDisposable
    {
        public static readonly CrossProcessLock None = new(null);

        private Mutex? mutex;

        internal CrossProcessLock(Mutex? mutex) => this.mutex = mutex;

        public void Dispose()
        {
            var owned = mutex;
            mutex = null;
            if (owned is null)
            {
                return;
            }

            try
            {
                owned.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by this thread (already released); disposing the handle is enough.
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                owned.Dispose();
            }
        }
    }

    /// <summary>
    /// Takes the named mutex for this log directory. An abandoned mutex (its holder crashed)
    /// counts as acquired. <see cref="CrossProcessLockStatus.Unavailable"/> means named
    /// mutexes cannot be used here and the caller proceeds under the gate alone.
    /// Must be called while holding <see cref="gate"/>.
    /// </summary>
    private CrossProcessLockStatus TryAcquireCrossProcessLock(out CrossProcessLock crossLock)
    {
        crossLock = CrossProcessLock.None;
        Mutex mutex;
        try
        {
            mutex = OpenCrossProcessMutex();
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException
            or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            return CrossProcessLockStatus.Unavailable;
        }

        try
        {
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(CrossProcessLockTimeout);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                mutex.Dispose();
                return CrossProcessLockStatus.TimedOut;
            }

            crossLock = new CrossProcessLock(mutex);
            return CrossProcessLockStatus.Acquired;
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException
            or UnauthorizedAccessException or IOException or ObjectDisposedException)
        {
            mutex.Dispose();
            return CrossProcessLockStatus.Unavailable;
        }
    }

    private Mutex OpenCrossProcessMutex()
    {
        try
        {
            return new Mutex(false, "Global\\" + crossProcessMutexName);
        }
        catch (UnauthorizedAccessException)
        {
            // No global-namespace privilege in this process; the session-local name still
            // excludes the other processes of the same sign-in.
            return new Mutex(false, "Local\\" + crossProcessMutexName);
        }
    }

    private static string LockKeyFor(string directory)
    {
        var normalized = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows())
        {
            normalized = normalized.ToUpperInvariant();
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash)[..16];
    }

    /// <summary>Shifts files by one slot. Must be called while holding <see cref="gate"/> and the cross-process lock.</summary>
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
