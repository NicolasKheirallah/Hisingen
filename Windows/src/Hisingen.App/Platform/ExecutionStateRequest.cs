using System.Runtime.InteropServices;

namespace Hisingen.App.Platform;

internal static class ExecutionStateRequest
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint flags);

    internal static bool SetState(uint flags) => SetThreadExecutionState(flags) != 0;
}
