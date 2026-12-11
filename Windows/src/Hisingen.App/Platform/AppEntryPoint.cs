using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Diagnostics;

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
                var logDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Hisingen", "Logs");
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
