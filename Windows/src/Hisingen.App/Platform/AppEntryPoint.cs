using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Storage;

namespace Hisingen.App;

/// <summary>Preserves a CLI launch's verified exit code while sharing the WinUI generated host.</summary>
internal static class AppEntryPoint
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (CliInvocation.IsCliInvocation(args))
            {
                Platform.ConsoleAttachment.AttachToParentForCli();
            }

            // The offline coverage verb answers before the XAML application exists: it reads
            // the data directory (or its HISINGEN_DATA_DIR override) through read-only
            // connections, so it needs no selected vehicle, no single-instance registration
            // and no store construction, and it mutates nothing on a live directory either.
            if (Platform.CliEntryPoint.IsCoverageInvocation(args))
            {
                return Platform.CliEntryPoint.RunCoverage(
                    args, AppDataDirectory.Current, Console.Out, Console.Error);
            }

            XamlGeneratedProgram.XamlGeneratedMain();
            return App.ProcessExitCode;
        }
        catch (Exception exception)
        {
            // Failures before the App constructor installs its hooks (including a XAML load
            // failure) would otherwise leave no log line at all. Best-effort write to the same
            // folder the App uses, then rethrow so crash behavior is unchanged.
            try
            {
                var logDirectory = AppDataDirectory.Combine("Logs");
                var log = new FileLog(logDirectory);
                log.Error(
                    "prestart", "Unhandled exception before app hooks were installed", exception);
                // Same best-effort, once-per-process dump the hooks write; silent on failure.
                Platform.UnhandledExceptionHooks.TryWriteCrashDump(logDirectory);
            }
            catch (Exception)
            {
                // Logging must never replace the original failure.
            }

            throw;
        }
    }
}
