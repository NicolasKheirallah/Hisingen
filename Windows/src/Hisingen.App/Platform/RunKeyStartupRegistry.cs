using Hisingen.Persistence.Lifecycle;
using Microsoft.Win32;

namespace Hisingen.App.Platform;

/// <summary>
/// Per-user Run key adapter for <see cref="LaunchAtLoginController"/>. It writes only under
/// HKEY_CURRENT_USER, so no elevation is needed and other users are not affected. Registry
/// exceptions (IOException, UnauthorizedAccessException) propagate to the controller, which reports them.
/// </summary>
public sealed class RunKeyStartupRegistry : IStartupRegistry
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? GetRunValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
        return key?.GetValue(name) as string;
    }

    public void SetRunValue(string name, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true)
            ?? throw new IOException("The per-user Run key could not be opened for writing.");
        key.SetValue(name, command, RegistryValueKind.String);
    }

    public void DeleteRunValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
        key?.DeleteValue(name, false);
    }
}
