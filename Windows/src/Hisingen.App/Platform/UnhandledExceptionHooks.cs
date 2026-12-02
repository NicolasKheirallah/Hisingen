using System.Reflection;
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

    private static FileLog? installed;

    /// <summary>
    /// Creates the log in <paramref name="logDirectory"/> and attaches the hooks for the
    /// AppDomain, unobserved tasks, and the WinUI application. Call once, as early as
    /// possible in the App constructor. A second call returns the first log.
    /// </summary>
    public static FileLog Install(Application application, string logDirectory)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);

        if (installed is not null)
        {
            return installed;
        }

        var log = new FileLog(logDirectory);
        installed = log;

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Record(log, "appdomain", args.ExceptionObject);

        TaskScheduler.UnobservedTaskException += (_, args) =>
            Record(log, "task", args.Exception);

        application.UnhandledException += (_, args) =>
            Record(log, "winui", args.Exception);

        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
        log.Info("startup", "Hisingen for Windows " + version + " started");
        return log;
    }

    private static void Record(FileLog log, string source, object? value)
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
        }
        catch (Exception)
        {
            // A failing log must not change how the original error propagates.
        }
    }
}
