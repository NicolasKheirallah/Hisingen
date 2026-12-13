using System.Globalization;
using System.IO.Compression;
using Hisingen.Domain;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class DiagnosticsTests
{
    // A well-formed VIN in the ISO 3779 alphabet. It must never appear in logs or exports.
    private const string SampleVin = "YV1RS61R5N1234567";

    // A bare, unkeyed token-shaped value: letters and digits, no key naming it a secret.
    private const string BareToken = "Ab3dEf7hIjKlMnOpQrStUv";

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
    public void FileLogMasksBareUnkeyedTokensBeforeWriting()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root);

        log.Info("sync", "caller " + BareToken + " done");

        var line = File.ReadAllLines(log.FilePath).Single();
        Assert.IsFalse(line.Contains(BareToken, StringComparison.Ordinal));
        Assert.IsTrue(line.Contains("caller <redacted> done", StringComparison.Ordinal));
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
    public void ErasingTheLogAlsoRemovesCrashDumps()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 2);
        log.Info("sync", "before erase");

        var dumps = Path.Combine(temp.Root, FileLog.DumpsDirectoryName);
        Directory.CreateDirectory(dumps);
        var first = Path.Combine(dumps, "hisingen-20260101-000000000-1.dmp");
        var second = Path.Combine(dumps, "hisingen-20260102-000000000-1.dmp");
        File.WriteAllText(first, "dump one");
        File.WriteAllText(second, "dump two");

        // The current log file plus the two dumps; no rotated files were written.
        Assert.AreEqual(3, log.EraseAll());
        Assert.IsFalse(File.Exists(log.FilePath));
        Assert.IsFalse(File.Exists(first));
        Assert.IsFalse(File.Exists(second));
        Assert.IsTrue(Directory.Exists(dumps),
            "Erase removes the dump contents; the folder stays for the next crash.");

        log.Info("sync", "after erase");
        Assert.IsTrue(File.Exists(log.FilePath));
    }

    [TestMethod]
    public void ErasingCrashDumpsRemovesOnlyTheDumpFiles()
    {
        using var temp = new TempDirectory();
        var log = new FileLog(temp.Root);
        log.Info("sync", "kept");

        var dumps = Path.Combine(temp.Root, FileLog.DumpsDirectoryName);
        Directory.CreateDirectory(dumps);
        var first = Path.Combine(dumps, "hisingen-20260101-000000000-1.dmp");
        var second = Path.Combine(dumps, "hisingen-20260102-000000000-1.dmp");
        File.WriteAllText(first, "dump one");
        File.WriteAllText(second, "dump two");

        Assert.AreEqual(2, log.EraseCrashDumps());
        Assert.IsFalse(File.Exists(first));
        Assert.IsFalse(File.Exists(second));
        Assert.IsTrue(File.Exists(log.FilePath), "The log files themselves stay.");
        Assert.IsTrue(Directory.Exists(dumps), "Only the contents go; the folder stays.");
        Assert.AreEqual(0, log.EraseCrashDumps(), "A second erase finds nothing left.");
    }

    [TestMethod]
    public void SettingsOnlyEraseRemovesDumpsAndPreservesKeptSettings()
    {
        using var temp = new TempDirectory();
        var preferences = new PreferencesStore(Path.Combine(temp.Root, "preferences.sqlite3"));
        preferences.Set(PreferenceKeys.TimeFormat, "12h");
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);

        var log = new FileLog(Path.Combine(temp.Root, "logs"));
        log.Info("sync", "kept");
        var dumps = Path.Combine(temp.Root, "logs", FileLog.DumpsDirectoryName);
        Directory.CreateDirectory(dumps);
        var dump = Path.Combine(dumps, "hisingen-20260101-000000000-1.dmp");
        File.WriteAllText(dump, "dump one");

        // The settings-reset composition the Settings page runs: transferable settings
        // back to their defaults, kept settings untouched, dumps gone, logs kept.
        Assert.AreEqual(1, preferences.ResetTransferable());
        Assert.AreEqual(1, log.EraseCrashDumps());

        Assert.AreEqual("24h", preferences.Get(PreferenceKeys.TimeFormat));
        Assert.IsTrue(preferences.Get(PreferenceKeys.PersistLocationHistory),
            "Location consent is not transferable and must survive a settings reset.");
        Assert.IsFalse(File.Exists(dump));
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
    public void TwoFileLogsSharingADirectoryRotateSequentiallyWithoutLossOrDuplication()
    {
        using var temp = new TempDirectory();
        // Two instances, one folder, small cap: rotation fires repeatedly while both write.
        // The retained span (17 files of 2 KB) still covers every line written here.
        var first = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 16);
        var second = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 16);

        for (var sequence = 0; sequence < 300; sequence++)
        {
            var writer = sequence % 2 == 0 ? first : second;
            writer.Info("multi", "entry seq-" + sequence.ToString("D6", CultureInfo.InvariantCulture));
        }

        Assert.IsTrue(Directory.GetFiles(temp.Root).Length > 2, "Rotation should have produced rotated files.");

        var lines = ReadAllLogLines(first);
        Assert.AreEqual(300, lines.Length);
        var sequences = lines.Select(SequenceOf).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(0, 300).ToArray(), sequences);
        Assert.AreEqual(300, sequences.Distinct().Count());
        foreach (var file in Directory.GetFiles(temp.Root))
        {
            Assert.IsTrue(new FileInfo(file).Length <= 2048, "A log file exceeded its size cap: " + file);
        }
    }

    [TestMethod]
    public void TwoFileLogsSharingADirectoryRotateInParallelWithoutLossOrDuplication()
    {
        using var temp = new TempDirectory();
        var first = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 16);
        var second = new FileLog(temp.Root, maxFileBytes: 2048, rotatedFileCount: 16);

        Parallel.For(0, 400, index =>
        {
            var writer = index % 2 == 0 ? first : second;
            writer.Info("multi", "entry seq-" + index.ToString("D6", CultureInfo.InvariantCulture));
        });

        var lines = ReadAllLogLines(first);
        Assert.AreEqual(400, lines.Length);
        var sequences = lines.Select(SequenceOf).ToHashSet();
        Assert.AreEqual(400, sequences.Count);
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 400).ToArray(), sequences.ToArray());
    }

    private static string[] ReadAllLogLines(FileLog log) =>
        log.LogFiles().SelectMany(File.ReadAllLines).ToArray();

    private static int SequenceOf(string line)
    {
        Assert.IsTrue(line.Contains("[multi] entry seq-", StringComparison.Ordinal), "Malformed log line: " + line);
        var marker = line.LastIndexOf("seq-", StringComparison.Ordinal);
        Assert.IsTrue(marker >= 0, "Log line without a sequence marker: " + line);
        return int.Parse(line.AsSpan(marker + 4), CultureInfo.InvariantCulture);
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
    public void TextExportMasksBareTokensInLogFilesAndMetadata()
    {
        using var temp = new TempDirectory();
        var log = SeedLogWithBareToken(temp);
        var destination = Path.Combine(temp.Root, "bundle.txt");
        var metadata = new Dictionary<string, string>
        {
            ["appVersion"] = "1.2.3",
            ["session"] = BareToken,
        };

        DiagnosticExporter.Export(destination, DiagnosticExportFormat.Text, log, metadata);

        var text = File.ReadAllText(destination);
        Assert.IsFalse(text.Contains(BareToken, StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("caller <redacted> done", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("session: <redacted>", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("appVersion: 1.2.3", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ZipExportMasksBareTokensInLogFiles()
    {
        using var temp = new TempDirectory();
        var log = SeedLogWithBareToken(temp);
        var destination = Path.Combine(temp.Root, "bundle.zip");
        var metadata = new Dictionary<string, string>
        {
            ["appVersion"] = "1.2.3",
            ["session"] = BareToken,
        };

        DiagnosticExporter.Export(destination, DiagnosticExportFormat.Zip, log, metadata);

        using var archive = ZipFile.OpenRead(destination);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var content = reader.ReadToEnd();
            Assert.IsFalse(content.Contains(BareToken, StringComparison.Ordinal),
                "Bare token leaked into " + entry.FullName);
        }

        var logEntry = archive.GetEntry("logs/hisingen.log");
        Assert.IsNotNull(logEntry);
        using var logReader = new StreamReader(logEntry!.Open());
        Assert.IsTrue(logReader.ReadToEnd()
            .Contains("caller <redacted> done", StringComparison.Ordinal));
    }

    // A log file holding a bare token as written before masking reached disk: the exporter
    // re-sanitizes every line, so the token must not survive into the bundle either way.
    private static FileLog SeedLogWithBareToken(TempDirectory temp)
    {
        var log = new FileLog(Path.Combine(temp.Root, "logs"));
        Directory.CreateDirectory(log.LogDirectory);
        File.WriteAllText(log.FilePath,
            "2026-01-01T00:00:00.0000000+00:00 INFO [sync] caller " + BareToken + " done"
            + Environment.NewLine);
        return log;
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
