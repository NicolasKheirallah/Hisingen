using System.Text;
using Hisingen.Persistence.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class DatabaseGuardTests
{
    private const string Db = @"C:\data\hisingen.sqlite3";
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 29, 10, 20, 30, TimeSpan.Zero);
    private const string Stamp = "2026-11-29T10-20-30.000-DEADBEEF";
    private string root = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
    }

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void AHealthyDatabaseAtTheSupportedVersionIsUntouched()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, true, true, 2, false);

        var result = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.None, result.Action);
        Assert.IsTrue(result.CanOpen);
        Assert.IsNull(result.ArtifactPath);
        Assert.IsEmpty(fs.Moves);
        Assert.IsEmpty(fs.Copies);
        Assert.IsEmpty(fs.Deletes);
    }

    [TestMethod]
    public void AFailedQuickCheckQuarantinesTheDatabaseAndItsJournalSiblings()
    {
        var fs = new FakeFileSystem();
        fs.Files.UnionWith([Db, Db + "-wal", Db + "-shm"]);
        fs.Probes[Db] = new DatabaseProbe(true, true, false, 1, false);

        var result = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.Quarantined, result.Action);
        Assert.IsTrue(result.CanOpen);
        Assert.AreEqual(Db + ".corrupt-" + Stamp, result.ArtifactPath);
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp + "-wal"));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp + "-shm"));
        Assert.IsFalse(fs.Exists(Db));
        Assert.IsEmpty(fs.Copies);
    }

    [TestMethod]
    [DataRow("-wal")]
    [DataRow("-shm")]
    public void AJournalMoveFailureRollsBackEveryMovedSibling(string suffix)
    {
        var fs = new FakeFileSystem();
        fs.Files.UnionWith([Db, Db + "-wal", Db + "-shm"]);
        fs.Probes[Db] = new DatabaseProbe(true, true, false, 1, false);
        fs.MoveFailures.Add(Db + suffix);

        var result = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.QuarantineFailed, result.Action);
        Assert.IsFalse(result.CanOpen);
        Assert.IsTrue(fs.Exists(Db));
        Assert.IsTrue(fs.Exists(Db + "-wal"));
        Assert.IsTrue(fs.Exists(Db + "-shm"));
        Assert.IsFalse(fs.Exists(Db + ".corrupt-" + Stamp));
        Assert.IsFalse(fs.Exists(Db + ".corrupt-" + Stamp + "-wal"));
        Assert.IsFalse(fs.Exists(Db + ".corrupt-" + Stamp + "-shm"));
        Assert.IsFalse(fs.Exists(DatabaseGuard.QuarantineIntentPath(Db)));
    }

    [TestMethod]
    [DataRow("-wal")]
    [DataRow("-shm")]
    public void ACrashBetweenSiblingMovesResumesTheDurableQuarantine(string suffix)
    {
        var fs = new FakeFileSystem();
        fs.Files.UnionWith([Db, Db + "-wal", Db + "-shm"]);
        fs.Probes[Db] = new DatabaseProbe(true, true, false, 1, false);
        fs.CrashOnMoveSource = Db + suffix;

        Assert.ThrowsExactly<SimulatedCrashException>(
            () => Prepare(fs, supportedVersion: 2, preexisting: true));
        Assert.IsTrue(fs.Exists(DatabaseGuard.QuarantineIntentPath(Db)));

        fs.CrashOnMoveSource = null;
        var result = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.Quarantined, result.Action);
        Assert.IsTrue(result.CanOpen);
        Assert.AreEqual(Db + ".corrupt-" + Stamp, result.ArtifactPath);
        Assert.IsFalse(fs.Exists(Db));
        Assert.IsFalse(fs.Exists(Db + "-wal"));
        Assert.IsFalse(fs.Exists(Db + "-shm"));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp + "-wal"));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp + "-shm"));
        Assert.IsFalse(fs.Exists(DatabaseGuard.QuarantineIntentPath(Db)));
    }

    [TestMethod]
    public void ACrashDuringRollbackResumesTheRestoreBeforeQuarantiningAgain()
    {
        var fs = new FakeFileSystem();
        fs.Files.UnionWith([Db, Db + "-wal", Db + "-shm"]);
        fs.Probes[Db] = new DatabaseProbe(true, true, false, 1, false);
        fs.MoveFailures.Add(Db + "-shm");
        fs.CrashOnMoveSource = Db + ".corrupt-" + Stamp + "-wal";

        Assert.ThrowsExactly<SimulatedCrashException>(
            () => Prepare(fs, supportedVersion: 2, preexisting: true));
        Assert.IsTrue(fs.Exists(DatabaseGuard.QuarantineIntentPath(Db)));

        fs.MoveFailures.Clear();
        fs.CrashOnMoveSource = null;
        var result = Prepare(fs, supportedVersion: 2, preexisting: false);

        Assert.AreEqual(DatabaseGuardAction.Quarantined, result.Action);
        Assert.IsFalse(fs.Exists(Db));
        Assert.IsFalse(fs.Exists(Db + "-wal"));
        Assert.IsFalse(fs.Exists(Db + "-shm"));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp + "-wal"));
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp + "-shm"));
        Assert.IsFalse(fs.Exists(DatabaseGuard.QuarantineIntentPath(Db)));
    }

    [TestMethod]
    public void AnUnopenableMalformedFileIsQuarantined()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, false, false, 0, true);

        var result = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.Quarantined, result.Action);
        Assert.IsTrue(fs.Exists(Db + ".corrupt-" + Stamp));
    }

    [TestMethod]
    public void ATransientOpenFailureLeavesTheFileAlone()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, false, false, 0, false);

        var result = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.Unavailable, result.Action);
        Assert.IsFalse(result.CanOpen);
        Assert.IsEmpty(fs.Moves);
        Assert.IsEmpty(fs.Copies);
        Assert.IsEmpty(fs.Deletes);
    }

    [TestMethod]
    public void AFutureVersionIsRefusedWithoutQuarantineOrBackup()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, true, true, 11, false);

        var result = Prepare(fs, supportedVersion: 10, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.RefusedFutureVersion, result.Action);
        Assert.IsFalse(result.CanOpen);
        Assert.IsEmpty(fs.Moves);
        Assert.IsEmpty(fs.Copies);
        Assert.IsEmpty(fs.Deletes);
        Assert.IsTrue(fs.Exists(Db));
    }

    [TestMethod]
    public void AFailedQuickCheckOnAFutureVersionIsStillNotQuarantined()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, true, false, 11, false);

        var result = Prepare(fs, supportedVersion: 10, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.RefusedFutureVersion, result.Action);
        Assert.IsEmpty(fs.Moves);
        Assert.IsTrue(fs.Exists(Db));
    }

    [TestMethod]
    public void AMigrationBackupRotatesAndKeepsThreeCopies()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, true, true, 1, false);

        var first = Prepare(fs, supportedVersion: 2, preexisting: true);
        var second = Prepare(fs, supportedVersion: 2, preexisting: true);
        var third = Prepare(fs, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.BackedUp, first.Action);
        Assert.AreEqual(Db + ".bak", first.ArtifactPath);
        Assert.AreEqual(DatabaseGuardAction.BackedUp, second.Action);
        Assert.AreEqual(DatabaseGuardAction.BackedUp, third.Action);
        Assert.IsTrue(fs.Exists(Db + ".bak"));
        Assert.IsTrue(fs.Exists(Db + ".bak.1"));
        Assert.IsTrue(fs.Exists(Db + ".bak.2"));
        Assert.IsFalse(fs.Exists(Db + ".bak.3"));
        Assert.AreEqual(3, fs.Copies.Count);
        Assert.IsEmpty(fs.Moves.Where(move => move.Contains(".corrupt-", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void AFreshDatabaseGetsNoQuarantineOrBackup()
    {
        var fs = new FakeFileSystem();
        fs.Files.Add(Db);
        fs.Probes[Db] = new DatabaseProbe(true, true, false, 1, false);

        var result = Prepare(fs, supportedVersion: 2, preexisting: false);

        Assert.AreEqual(DatabaseGuardAction.None, result.Action);
        Assert.IsTrue(result.CanOpen);
        Assert.IsEmpty(fs.Moves);
        Assert.IsEmpty(fs.Copies);
    }

    [TestMethod]
    public void ARealGarbageFileIsQuarantinedByThePhysicalFileSystem()
    {
        var path = Path.Combine(root, "garbage.sqlite3");
        var garbage = Encoding.UTF8.GetBytes("this is not a sqlite database");
        File.WriteAllBytes(path, garbage);

        var result = DatabaseGuard.Prepare(path, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.Quarantined, result.Action);
        Assert.IsFalse(File.Exists(path));
        var quarantined = Directory.GetFiles(root, "garbage.sqlite3.corrupt-*");
        Assert.AreEqual(1, quarantined.Length);
        CollectionAssert.AreEqual(garbage, File.ReadAllBytes(quarantined[0]));
    }

    [TestMethod]
    public void ARealV1DatabaseIsBackedUpBeforeMigration()
    {
        var path = Path.Combine(root, "v1.sqlite3");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE marker (id INTEGER PRIMARY KEY); PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }

        var result = DatabaseGuard.Prepare(path, supportedVersion: 2, preexisting: true);

        Assert.AreEqual(DatabaseGuardAction.BackedUp, result.Action);
        Assert.AreEqual(path + ".bak", result.ArtifactPath);
        Assert.IsTrue(File.Exists(path + ".bak"));
        using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path + ".bak",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        backup.Open();
        using var check = backup.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'marker'";
        Assert.AreEqual(1L, (long)check.ExecuteScalar()!);
    }

    private static DatabaseGuardResult Prepare(
        FakeFileSystem fs, int supportedVersion, bool preexisting) =>
        DatabaseGuard.Prepare(Db,
            supportedVersion: supportedVersion,
            preexisting: preexisting,
            fileSystem: fs,
            now: () => FixedNow,
            stampFactory: () => Stamp);

    private sealed class FakeFileSystem : IDatabaseGuardFileSystem
    {
        public HashSet<string> Files { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DatabaseProbe> Probes { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> TextFiles { get; } = new(StringComparer.Ordinal);
        public HashSet<string> MoveFailures { get; } = new(StringComparer.Ordinal);
        public List<string> Moves { get; } = [];
        public List<string> Copies { get; } = [];
        public List<string> Deletes { get; } = [];
        public string? CrashOnMoveSource { get; set; }

        public DatabaseProbe Probe(string path) => Probes.TryGetValue(path, out var probe)
            ? probe
            : new DatabaseProbe(Files.Contains(path), Files.Contains(path), Files.Contains(path), 0, false);

        public bool Exists(string path) => Files.Contains(path);

        public void Move(string source, string destination)
        {
            if (string.Equals(source, CrashOnMoveSource, StringComparison.Ordinal))
            {
                throw new SimulatedCrashException();
            }

            if (MoveFailures.Contains(source))
            {
                throw new IOException("Injected move failure.");
            }

            if (!Files.Remove(source))
            {
                throw new FileNotFoundException(source);
            }

            Files.Add(destination);
            Moves.Add(source + " -> " + destination);
        }

        public void Copy(string source, string destination)
        {
            if (!Files.Contains(source))
            {
                throw new FileNotFoundException(source);
            }

            Files.Add(destination);
            Copies.Add(source + " -> " + destination);
        }

        public void Delete(string path)
        {
            Files.Remove(path);
            TextFiles.Remove(path);
            Deletes.Add(path);
        }

        public string? ReadAllText(string path) =>
            TextFiles.TryGetValue(path, out var contents) ? contents : null;

        public void WriteAllText(string path, string contents)
        {
            Files.Add(path);
            TextFiles[path] = contents;
        }
    }

    private sealed class SimulatedCrashException : Exception;
}
