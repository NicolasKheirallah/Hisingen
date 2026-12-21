using System.Buffers.Binary;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Tests;

[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class CredentialStorageTests
{
    private static readonly CredentialScope Scope = new("polestar", "account-1", CredentialGrant.Read);
    private string directory = null!;

    [TestInitialize]
    public void SetUp() =>
        directory = Path.Combine(Path.GetTempPath(), $"hisingen-credentials-{Guid.NewGuid():N}");

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void BlobsAreBoundToTheWindowsUserNotTheMachine()
    {
        new DpapiCredentialStore(directory).Write(Scope, "secret");

        var blob = File.ReadAllBytes(Directory.GetFiles(directory).Single());
        // The flags field follows the version and two key identifiers. CRYPTPROTECT_LOCAL_MACHINE
        // (0x4) is recorded there.
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(40, 4));

        Assert.AreEqual(0u, flags & 0x4u);
    }

    [TestMethod]
    public void AnUnreadableBlobReadsAsAbsentAndIsKept()
    {
        var store = new DpapiCredentialStore(directory);
        store.Write(Scope, "secret");

        // A different entropy makes the same blob fail to decrypt.
        var other = new DpapiCredentialStore(directory, "other-entropy"u8.ToArray());

        Assert.IsNull(other.Read(Scope));
        Assert.AreEqual("secret", store.Read(Scope));
    }

    [TestMethod]
    public async Task AReaderNeverSeesAHalfWrittenCredential()
    {
        var store = new DpapiCredentialStore(directory);
        var first = new string('a', 4096);
        var second = new string('b', 4096);
        store.Write(Scope, first);
        using var done = new CancellationTokenSource();

        var reader = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                var value = new DpapiCredentialStore(directory).Read(Scope);
                Assert.IsTrue(value == first || value == second, "The credential was lost or torn.");
            }
        });
        try
        {
            for (var index = 0; index < 300 && !reader.IsCompleted; index++)
            {
                store.Write(Scope, index % 2 == 0 ? second : first);
            }
        }
        finally
        {
            done.Cancel();
        }

        await reader;
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public void AFailedWriteKeepsThePreviousCredentialAndLeavesNoTemporaryFile()
    {
        var store = new DpapiCredentialStore(directory);
        store.Write(Scope, "previous");
        var path = Directory.GetFiles(directory).Single();

        // Another process holding the file without delete sharing blocks the replacement.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var failed = false;
            try
            {
                store.Write(Scope, "next");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed = true;
            }

            Assert.IsTrue(failed);
        }

        Assert.AreEqual("previous", store.Read(Scope));
        Assert.HasCount(1, Directory.GetFiles(directory));
    }
}
