using Hisingen.Persistence.CLI;

namespace Hisingen.App;

/// <summary>Preserves a CLI launch's verified exit code while sharing the WinUI generated host.</summary>
internal static class AppEntryPoint
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (CliInvocation.IsCliInvocation(args))
        {
            Platform.ConsoleAttachment.AttachToParentForCli();
        }

        XamlGeneratedProgram.XamlGeneratedMain();
        return App.ProcessExitCode;
    }
}
