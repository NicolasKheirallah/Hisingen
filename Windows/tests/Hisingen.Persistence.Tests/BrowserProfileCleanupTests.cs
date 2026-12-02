using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class BrowserProfileCleanupTests
{
    [TestMethod]
    public void ClearRemovesProfileAndPendingMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), "hisingen-profile-test-" + Guid.NewGuid());
        try
        {
            var profile = Path.Combine(root, "WebView2");
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "cookie"), "session");
            var cleanup = new BrowserProfileCleanup(profile);

            Assert.IsTrue(cleanup.Clear());
            Assert.IsFalse(Directory.Exists(profile));
            Assert.IsFalse(File.Exists(profile + ".erase-pending"));
            Assert.IsTrue(cleanup.Prepare());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void PrepareFinishesAnInterruptedEraseBeforeReusingProfile()
    {
        var root = Path.Combine(Path.GetTempPath(), "hisingen-profile-test-" + Guid.NewGuid());
        try
        {
            var profile = Path.Combine(root, "WebView2");
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "cookie"), "session");
            File.WriteAllText(profile + ".erase-pending", string.Empty);

            Assert.IsTrue(new BrowserProfileCleanup(profile).Prepare());
            Assert.IsFalse(Directory.Exists(profile));
            Assert.IsFalse(File.Exists(profile + ".erase-pending"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void LockedProfileLeavesAnEraseMarkerAndCannotBeReused()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "hisingen-profile-test-" + Guid.NewGuid());
        try
        {
            var profile = Path.Combine(root, "WebView2");
            Directory.CreateDirectory(profile);
            var file = Path.Combine(profile, "cookie");
            File.WriteAllText(file, "session");
            var cleanup = new BrowserProfileCleanup(profile);
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.IsFalse(cleanup.Clear());
                Assert.IsTrue(File.Exists(profile + ".erase-pending"));
                Assert.IsFalse(cleanup.Prepare());
            }

            Assert.IsTrue(cleanup.Prepare());
            Assert.IsFalse(Directory.Exists(profile));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
