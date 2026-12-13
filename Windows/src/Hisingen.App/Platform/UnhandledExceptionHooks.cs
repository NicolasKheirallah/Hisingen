using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Hisingen.Persistence.Diagnostics;
using Microsoft.UI.Xaml;

namespace Hisingen.App.Platform;

/// <summary>
/// Records unhandled exceptions in the file log. Each exception is logged and then left
/// unhandled, so the app behaves as it did before: WinUI still reports the crash and the
/// process still ends. The hooks never swallow an error.
/// </summary>
public static class UnhandledExceptionHooks
{
    private const string Category = "unhandled";

    // Crash-dump flags: thread info plus process-thread data only. The full-memory,
    // private-read/write-memory, indirectly-referenced-memory and token-information
    // flags are deliberately omitted: a heap dump would sweep in-memory OAuth tokens
    // and other credentials held in managed strings, while these two flags still give
    // thread ids, stacks and TEB/PEB data -- enough to locate a frozen or hung UI
    // thread. The trade-off is that a heap-corruption root cause may not be visible
    // in the dump; the timing logs are the evidence for that path.
    private const uint MiniDumpWithProcessThreadData = 0x00000100;
    private const uint MiniDumpWithThreadInfo = 0x00001000;
    private const uint CrashDumpFlags = MiniDumpWithProcessThreadData | MiniDumpWithThreadInfo;

    /// <summary>How many crash dumps are retained in the dumps folder; older ones are deleted.</summary>
    internal const int MaxCrashDumpsKept = 3;

    private static readonly object Gate = new();
    private static FileLog? installed;

    // 0 until a dump has been attempted, 1 afterwards. AppDomain and WinUI can both
    // report the same fatal exception; only the first attempt writes the dump.
    private static int crashDumpAttempted;

    /// <summary>
    /// Creates the log in <paramref name="logDirectory"/> and attaches the hooks for the
    /// AppDomain, unobserved tasks, and the WinUI application. Call once, as early as
    /// possible in the App constructor. A second call returns the first log.
    /// </summary>
    public static FileLog Install(Application application, string logDirectory)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);

        lock (Gate)
        {
            if (installed is not null)
            {
                return installed;
            }

            var log = new FileLog(logDirectory);
            installed = log;

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Record(log, "appdomain", args.ExceptionObject);
                // Best-effort and never-throwing; the exception still propagates as before.
                TryWriteCrashDump(log.LogDirectory);
            };

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                // Marking observed stops the runtime escalating (and re-reporting at finalization)
                // an exception that was already recorded. Only a successful write earns that.
                // No crash dump here: the process survives an unobserved task exception.
                if (Record(log, "task", args.Exception))
                {
                    args.SetObserved();
                }
            };

            application.UnhandledException += (_, args) =>
            {
                Record(log, "winui", args.Exception);
                TryWriteCrashDump(log.LogDirectory);
            };

            var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
            log.Info("startup", "Hisingen for Windows " + version + " started");
            return log;
        }
    }

    /// <returns>True when the entry reached the log without throwing.</returns>
    private static bool Record(FileLog log, string source, object? value)
    {
        try
        {
            if (value is Exception exception)
            {
                log.Error(Category, "Unhandled exception from " + source, exception);
            }
            else
            {
                log.Error(Category, "Unhandled non-exception from " + source + ": " + value);
            }

            return true;
        }
        catch (Exception)
        {
            // A failing log must not change how the original error propagates.
            return false;
        }
    }

    /// <summary>
    /// Best-effort minidump of this process under <paramref name="logDirectory"/>/<c>dumps</c>.
    /// Runs at most once per process successfully, never throws, and a failed, partial dump
    /// is removed. Called from the fatal-exception hooks and from the pre-start catch, where
    /// no hook is installed yet; the unobserved-task hook deliberately does not call it.
    /// A native FailFast (WinRT dispatcher/layout escapes surface as 0xc000027b in
    /// CoreMessagingXP) terminates the process without invoking either managed hook, so no
    /// minidump can be written for that path from here; keeping exceptions out of the
    /// drain/layout callbacks, plus the timing logs, is the mitigation there. Failures here
    /// are reported through <see cref="StartupLog"/> (never throwing) instead of silently.
    /// </summary>
    internal static bool TryWriteCrashDump(string? logDirectory)
    {
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            return false;
        }

        if (Interlocked.Exchange(ref crashDumpAttempted, 1) != 0)
        {
            return false;
        }

        var dumpPath = CrashDumpPath(logDirectory, DateTimeOffset.Now, Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(CrashDumpDirectory(logDirectory));
            using var stream = new FileStream(
                dumpPath, FileMode.Create, FileAccess.Write, FileShare.None);
            var written = Native.MiniDumpWriteDump(
                Native.GetCurrentProcess(),
                (uint)Environment.ProcessId,
                stream.SafeFileHandle.DangerousGetHandle(),
                CrashDumpFlags,
                nint.Zero,
                nint.Zero,
                nint.Zero);
            if (!written)
            {
                // Capture the native error before any other call can overwrite it.
                LogDumpFailure(new Win32Exception(Marshal.GetLastPInvokeError()));
                // Remove the partial file so a truncated dump is never mistaken for a usable one.
                try
                {
                    stream.Dispose();
                    File.Delete(dumpPath);
                }
                catch (Exception deleteException)
                {
                    // The primary dump failure was already reported above; a failed cleanup
                    // leaves that partial file behind, so it earns its own line.
                    LogDumpFailure(deleteException);
                }

                // A failed write must not burn the single attempt: the second fatal hook
                // (AppDomain after WinUI, or vice versa) may still succeed.
                Interlocked.Exchange(ref crashDumpAttempted, 0);
                return false;
            }

            stream.Dispose();
            PruneCrashDumps(CrashDumpDirectory(logDirectory));
            LogDumpWritten(Path.GetFileName(dumpPath));
            return true;
        }
        catch (Exception exception)
        {
            // Reported, but never allowed to replace or delay the original crash.
            LogDumpFailure(exception);
            Interlocked.Exchange(ref crashDumpAttempted, 0);
            return false;
        }
    }

    /// <summary>Reports a failed dump attempt without ever throwing from crash handling.</summary>
    private static void LogDumpFailure(Exception error)
    {
        try
        {
            StartupLog.Write("crash-dump", error);
        }
        catch (Exception)
        {
            // Crash reporting must never add a second failure.
        }
    }

    /// <summary>Notes a written dump without ever throwing from crash handling.</summary>
    private static void LogDumpWritten(string fileName)
    {
        try
        {
            StartupLog.Info("crash-dump", "Wrote " + fileName);
        }
        catch (Exception)
        {
            // Crash reporting must never add a second failure.
        }
    }

    /// <summary>Folder holding crash dumps, beside the log files in <paramref name="logDirectory"/>.</summary>
    internal static string CrashDumpDirectory(string logDirectory) =>
        Path.Combine(logDirectory, FileLog.DumpsDirectoryName);

    /// <summary>
    /// Dump file name for a crash. The fixed-width timestamp comes first, so file-name order is
    /// crash order (newest last), which the retention helper below relies on.
    /// </summary>
    internal static string CrashDumpFileName(DateTimeOffset timestamp, int processId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"hisingen-{timestamp:yyyyMMdd-HHmmssfff}-{processId}.dmp");

    /// <summary>Full dump path for a crash under the log folder's <c>dumps</c> subfolder.</summary>
    internal static string CrashDumpPath(string logDirectory, DateTimeOffset timestamp, int processId) =>
        Path.Combine(CrashDumpDirectory(logDirectory), CrashDumpFileName(timestamp, processId));

    /// <summary>
    /// The dumps to delete so only the <paramref name="keepNewest"/> newest remain, newest by
    /// file name (the timestamped names above sort in crash order). Pure: no I/O.
    /// </summary>
    internal static IReadOnlyList<string> SelectCrashDumpsToDelete(
        IEnumerable<string> dumpPaths, int keepNewest = MaxCrashDumpsKept)
    {
        var keep = Math.Max(keepNewest, 0);
        return dumpPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
            .Skip(keep)
            .ToArray();
    }

    /// <summary>Deletes every dump in <paramref name="dumpDirectory"/> beyond the newest few. Never throws.</summary>
    private static void PruneCrashDumps(string dumpDirectory)
    {
        try
        {
            foreach (var stale in SelectCrashDumpsToDelete(
                         Directory.GetFiles(dumpDirectory, "hisingen-*.dmp")))
            {
                try
                {
                    File.Delete(stale);
                }
                catch (Exception exception)
                {
                    // One undeletable dump must not stop pruning the rest, or become a crash.
                    LogPruneFailure(exception);
                }
            }
        }
        catch (Exception exception)
        {
            // Retention is housekeeping; failing it must never affect crash handling.
            LogPruneFailure(exception);
        }
    }

    /// <summary>
    /// Reports a retention failure without ever throwing from crash handling. The exception
    /// goes through the StartupLog redactor like every other line; a failure of that report
    /// falls back to a type-only Debug note so crash handling gains no second fault.
    /// </summary>
    private static void LogPruneFailure(Exception error)
    {
        try
        {
            StartupLog.Write("crash-dump-prune", error);
        }
        catch (Exception)
        {
            System.Diagnostics.Debug.WriteLine(
                "UnhandledExceptionHooks: prune failure report failed (" + error.GetType().Name + ")");
        }
    }

    private static class Native
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern nint GetCurrentProcess();

        [DllImport("dbghelp.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern bool MiniDumpWriteDump(
            nint processHandle,
            uint processId,
            nint fileHandle,
            uint dumpType,
            nint exceptionInformation,
            nint userStreamInformation,
            nint callbackInformation);
    }
}
