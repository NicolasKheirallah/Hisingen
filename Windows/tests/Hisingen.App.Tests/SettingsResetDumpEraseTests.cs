using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The two settings-erasing paths that are not the full erase clear crash dumps beside the
/// logs along with the settings, while the log files themselves stay. A dump can carry
/// process memory, so neither path may leave one behind; only Everything erases the logs.
/// The WinUI handlers have no seam reachable from a test, so the wiring is pinned by source
/// assertion like the other app-layer sites, and the erase behaviour itself is covered by
/// the Persistence diagnostics tests.
/// </summary>
[TestClass]
public sealed class SettingsResetDumpEraseTests
{
    [TestMethod]
    public void SettingsResetErasesCrashDumpsWithTheTransferableSettings()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "SettingsPage.xaml.cs");
        var reset = Slice(
            source,
            "private async void OnResetClick(object sender, RoutedEventArgs e)",
            "// Politely announce the outcome to screen readers once the notice is on screen.");

        StringAssert.Contains(reset, "preferences.ResetTransferable()");
        StringAssert.Contains(reset, "EraseCrashDumps()");
        StringAssert.Contains(reset, "AppDataDirectory.Combine(\"Logs\")");
    }

    [TestMethod]
    public void VehicleEraseErasesCrashDumpsWithTheVehicleSettings()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.SettingsData.cs");
        var vehicle = Slice(
            source,
            "case SettingsDataWipeScope.Vehicle:",
            "case SettingsDataWipeScope.Account");

        StringAssert.Contains(vehicle, "store.EraseVehicle(target.Vin);");
        StringAssert.Contains(vehicle, "fileLog?.EraseCrashDumps();");
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing source marker: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker: {endMarker}");
        return source[start..end];
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var roots = new System.Collections.Generic.List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
