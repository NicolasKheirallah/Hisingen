using Hisingen.Persistence.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The HISINGEN_DATA_DIR override: a trimmed non-empty value is the data directory itself,
/// and anything else keeps the historical %LOCALAPPDATA%\Hisingen location byte-identical.
/// </summary>
[TestClass]
public sealed class AppDataDirectoryTests
{
    private const string LocalAppData = @"C:\Users\example\AppData\Local";

    [TestMethod]
    public void UnsetEmptyAndWhitespaceOverridesKeepTheDefaultLocation()
    {
        var expected = Path.Combine(LocalAppData, "Hisingen");

        Assert.AreEqual(expected, AppDataDirectory.Resolve(null, LocalAppData));
        Assert.AreEqual(expected, AppDataDirectory.Resolve(string.Empty, LocalAppData));
        Assert.AreEqual(expected, AppDataDirectory.Resolve("   ", LocalAppData));
        Assert.AreEqual(expected, AppDataDirectory.Resolve("\t\r\n", LocalAppData));
    }

    [TestMethod]
    public void NonEmptyOverrideIsTrimmedAndUsedAsTheDataDirectoryItself()
    {
        var overrideDirectory = @"D:\offline-copy\Hisingen-data";

        Assert.AreEqual(overrideDirectory,
            AppDataDirectory.Resolve(overrideDirectory, LocalAppData));
        Assert.AreEqual(overrideDirectory,
            AppDataDirectory.Resolve("  " + overrideDirectory + "  ", LocalAppData),
            "The override names the data directory, so no Hisingen segment is appended.");
    }

    [TestMethod]
    public void OverrideVariableNameIsTheDocumentedDeveloperKnob()
    {
        Assert.AreEqual("HISINGEN_DATA_DIR", AppDataDirectory.OverrideVariable);
    }

    [TestMethod]
    public void CombineResolvesAgainstTheCurrentDataDirectory()
    {
        Assert.AreEqual(Path.Combine(AppDataDirectory.Current, "Logs"),
            AppDataDirectory.Combine("Logs"));
        Assert.AreEqual(AppDataDirectory.Current, AppDataDirectory.Combine());
    }
}
