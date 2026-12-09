using System.Globalization;
using System.IO.Compression;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class DiagnosticsTests
{
    // A well-formed VIN in the ISO 3779 alphabet. It must never appear in logs or exports.
    private const string SampleVin = "YV1RS61R5N1234567";

    [TestMethod]
    public void FileLogRedactsVinsAndSecretsAndWritesOneLinePerEntry()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root);

        log.Info("sync", "vehicle " + SampleVin + " token=abc123secret password: hunter2\nsecond line");

        var lines = File.ReadAllLines(log.FilePath);
        Assert.AreEqual(1, lines.Length);
        Assert.IsTrue(lines[0].Contains("[vin]", StringComparison.Ordinal));
        Assert.IsFalse(lines[0].Contains(SampleVin, StringComparison.Ordinal));
        Assert.IsFalse(lines[0].Contains("abc123secret", StringComparison.Ordinal));
        Assert.IsFalse(lines[0].Contains("hunter2", StringComparison.Ordinal));
        Assert.IsTrue(lines[0].Contains("\\nsecond line", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FileLogMasksSecretsContainingBackslashes()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root);

        log.Info("sync", @"token=ab\cd password: p\ssword");

        var line = File.ReadAllLines(log.FilePath).Single();
        Assert.IsFalse(line.Contains(@"ab\cd", StringComparison.Ordinal));
        Assert.IsFalse(line.Contains(@"p\ssword", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("token=<redacted>", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("password: <redacted>", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FileLogRedactsOAuthCodesAndUserPathsFromExceptionStacks()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root);
        var exception = new InvalidOperationException(
            "Authorization failed authorizationCode=auth-secret-42 codeVerifier=verifier-secret-19 "
            + "callback https://login.example/callback?state=public&code=query-secret-73&scope=read&code=second-secret-84 "
            + "at Provider.Load() in C:\\Users\\Fixture Person\\Project Folder\\Source File.cs:line 123 "
            + "at Provider.Read() in \\\\build host\\Users\\Fixture Person\\Source File.cs:line 124 "
            + "at Provider.Parse() in /Users/Fixture Person/Project Folder/Source File.cs:line 125");

        log.Error("signin", "Unable to complete sign-in; status=403", exception);

        var line = File.ReadAllText(log.FilePath);
        Assert.IsFalse(line.Contains("auth-secret-42", StringComparison.Ordinal));
        Assert.IsFalse(line.Contains("verifier-secret-19", StringComparison.Ordinal));
        Assert.IsFalse(line.Contains("query-secret-73", StringComparison.Ordinal));
        Assert.IsFalse(line.Contains("second-secret-84", StringComparison.Ordinal));
        Assert.IsFalse(line.Contains("Fixture Person", StringComparison.Ordinal));
        Assert.IsFalse(line.Contains("Source File.cs", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("authorizationCode=<redacted>", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("codeVerifier=<redacted>", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("?state=public&code=<redacted>&scope=read&code=<redacted>", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("[path]:line 123", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("[path]:line 124", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("[path]:line 125", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("Provider.Load()", StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("status=403", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ErasingTheLogRemovesTheCurrentAndRotatedFiles()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 2);
        for (var index = 0; index < 200; index++)
        {
            log.Info("sync", new string('x', 100));
        }

        Assert.IsTrue(File.Exists(log.FilePath));
        Assert.IsTrue(File.Exists(log.FilePath + ".1"));

        Assert.AreEqual(3, log.EraseAll());
        Assert.IsFalse(File.Exists(log.FilePath));
        Assert.IsFalse(File.Exists(log.FilePath + ".1"));
        Assert.IsFalse(File.Exists(log.FilePath + ".2"));

        log.Info("sync", "after erase");
        Assert.IsTrue(File.Exists(log.FilePath));
    }

    [TestMethod]
    public void FileLogRotatesAndKeepsDiskUseBounded()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 2);

        for (var index = 0; index < 200; index++)
        {
            log.Info("bulk", "entry number " + index.ToString(CultureInfo.InvariantCulture) + " padding padding padding");
        }

        var names = Directory.GetFiles(temp.Root)
            .Select(file => Path.GetFileName(file))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(new[] { "hisingen.log", "hisingen.log.1", "hisingen.log.2" }, names);
        foreach (var file in Directory.GetFiles(temp.Root))
        {
            Assert.IsTrue(new FileInfo(file).Length <= 2048, "A log file exceeded its size cap: " + file);
        }
    }

    [TestMethod]
    public void FileLogNeverThrowsWhenItCannotWrite()
    {
        using var temp = new TempDirectory();
        // A regular file where the log folder should be makes every write fail.
        var blocker = Path.Combine(temp.Root, "not-a-folder");
        File.WriteAllText(blocker, "x");
        var log = new FileLog(blocker);

        log.Error("disk", "cannot write", new IOException("boom"));

        Assert.AreEqual(0, log.LogFiles().Count);
    }

    [TestMethod]
    public void FileLogKeepsWholeLinesUnderConcurrentWriters()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root, maxFileBytes: 64 * 1024 * 1024, rotatedFileCount: 1);

        Parallel.For(0, 800, index => log.Info("parallel", "entry " + index.ToString(CultureInfo.InvariantCulture)));

        var lines = File.ReadAllLines(log.FilePath);
        Assert.AreEqual(800, lines.Length);
        Assert.IsTrue(lines.All(line => line.Contains("[parallel] entry ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void TextExportIsRedactedAndCarriesMetadata()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(Path.Combine(temp.Root, "logs"));
        log.Warning("auth", "refresh for " + SampleVin + " failed, access_token=eyJsecretvalue");
        var destination = Path.Combine(temp.Root, "out", "bundle.txt");
        var metadata = new Dictionary<string, string>
        {
            ["appVersion"] = "1.2.3",
            ["platform"] = "Windows 11",
        };

        var path = DiagnosticExporter.Export(destination, DiagnosticExportFormat.Text, log, metadata);

        Assert.AreEqual(Path.GetFullPath(destination), path);
        var text = File.ReadAllText(path);
        Assert.IsTrue(text.Contains("appVersion: 1.2.3", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("== logs/hisingen.log ==", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("[vin]", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(SampleVin, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains("eyJsecretvalue", StringComparison.Ordinal));
        // Only the bundle remains: the temporary file was moved into place.
        Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
    }

    [TestMethod]
    public void ZipExportContainsReportAndRedactedLogs()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(Path.Combine(temp.Root, "logs"), maxFileBytes: 1024, rotatedFileCount: 1);
        for (var index = 0; index < 50; index++)
        {
            log.Info("bulk", "entry " + index.ToString(CultureInfo.InvariantCulture) + " for " + SampleVin);
        }
        var destination = Path.Combine(temp.Root, "bundle.zip");

        DiagnosticExporter.Export(destination, DiagnosticExportFormat.Zip, log);

        using var archive = ZipFile.OpenRead(destination);
        var names = archive.Entries.Select(entry => entry.FullName).ToArray();
        CollectionAssert.Contains(names, "diagnostics.txt");
        CollectionAssert.Contains(names, "logs/hisingen.log");
        Assert.IsTrue(names.Length >= 3, "Rotated logs should be exported beside the current file.");
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var content = reader.ReadToEnd();
            Assert.IsFalse(content.Contains(SampleVin, StringComparison.Ordinal), "VIN leaked into " + entry.FullName);
        }
    }

    [TestMethod]
    public void DemoVehicleIsMarkedAndMayNotBePersisted()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var demo = DemoVehicle.Create(now);

        Assert.IsTrue(demo.IsDemo);
        Assert.IsTrue(demo.Title.Contains("demo", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(DemoVehicle.Vin, demo.Vin);
        Assert.IsTrue(DemoVehicle.IsDemoVin(demo.Vin));
        Assert.IsFalse(DemoVehicle.MayPersist(demo.Vin));
        Assert.IsTrue(DemoVehicle.MayPersist(SampleVin));
        Assert.IsFalse(DemoVehicle.IsDemoVin(null));
        // The demo VIN is VIN-shaped, so the shared redactor masks it like a real one.
        Assert.AreEqual("[vin]", DiagnosticRedactor.RedactVins(DemoVehicle.Vin));
    }

    /// <summary>A throwaway folder under the system temp path, removed after the test.</summary>
    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "hisingen-diagnostics-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // A file still open by the test run is left behind; the temp folder is harmless.
            }
            catch (UnauthorizedAccessException)
            {
                // As above.
            }
        }
    }
}
